using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Core.Query;

/// <summary>The keyset of <c>ToPageAfter</c> (card P1.F18.4): the keys of a query's order, and the condition "the row is after this one".</summary>
/// <remarks>
/// <para>
/// The order is the query's <c>ORDER BY</c>: ascending puts NULL first, descending last (D-61), and every comparison uses the operand
/// <c>ORDER BY</c> uses (the same collation), so the condition and the order cannot disagree, whatever the database thinks of trailing
/// spaces, case or accents. The primary key is the last key and ends the list: it is unique, so no key behind it can matter.
/// </para>
/// <para>
/// The row-value form <c>(a, b) &gt; (@1, @2)</c> is used only where it means the same: a dialect that has it, at least two keys, none
/// of them nullable, all in one direction, all sorted by the bare column. Everything else is the expanded form with an explicit NULL
/// bucket, built by <see cref="After"/>.
/// </para>
/// </remarks>
internal static class Keyset
{
    /// <summary>The keys of the query's order, up to and including the primary key; a later key of the same column and collation is left out.</summary>
    internal static IReadOnlyList<KeysetKey> KeysOf(SpoQuery query, ISqlDialect? dialect)
    {
        var keys = new List<KeysetKey>();
        var seen = new HashSet<(string, string?)>();
        var table = ReadTable(query);
        var primary = table.PrimaryKey[0];
        foreach (var order in query.OrderBy)
        {
            if (order.Expression is not null)
                throw SpoQueryNotSupportedException.ForOperator("ToPageAfter");
            if (!seen.Add((order.Column, order.Collation)))
                continue;
            var index = IndexOf(table, order.Column);
            var schema = index >= 0 ? table.Columns[index] : SqlRenderer.PathColumnOf(query.References, order.Column)
                ?? throw new ArgumentException(nameof(order), nameof(query));
            var optionalLevel = index >= 0 && table.Shape is { } shape && !shape.Levels[shape.LevelOfColumn[index]].Required;
            // D-135: a legacy column sorts by an expression over it, and its value is never null, whatever the column or the way to it.
            var sorted = SqlRenderer.SortedAs(schema);
            var legacy = !ReferenceEquals(sorted, schema);
            var bare = !legacy && (dialect is null ? order.Collation is null : dialect.OrderingOperand("x", schema, order.Collation) == "x");
            keys.Add(new KeysetKey(order.Column, sorted, order.Descending, order.Collation, !legacy && (schema.IsNullable || optionalLevel), bare));
            if (index >= 0 && string.Equals(order.Column, primary, StringComparison.Ordinal))
                break;
        }
        return keys;
    }

    /// <summary>
    /// What a cursor holds for <paramref name="key"/> when the row read <paramref name="read"/>: the value in the CLR type of the key's
    /// storage type, which is the type the cursor is read back as (card P1.F18.4d).
    /// </summary>
    /// <remarks>
    /// A read value is not always of that type: a legacy delete marker reads as a bool over its integer, and a reader may hand a
    /// <see cref="long"/> back for an enum of an <see cref="SpoStorageType.Int32"/> column stored as text.
    /// </remarks>
    internal static object? CursorValue(KeysetKey key, object? read) => (key.Schema.StorageType, read) switch
    {
        (SpoStorageType.Int32, long number) => checked((int)number),
        (SpoStorageType.Int32, bool flag) => flag ? 1 : 0,
        (SpoStorageType.Int64, int number) => (long)number,
        _ => read,
    };

    /// <summary>The table whose columns a read of the query returns, in order: a class of a hierarchy reads its root's table joined with its own tables.</summary>
    internal static SchemaTable ReadTable(SpoQuery query) => query.Table.ReadAs ?? query.Table;

    /// <summary>The index of a column of the table (the first of that name, as the renderer reads it), or -1: a column of a reference path.</summary>
    internal static int IndexOf(SchemaTable table, string name)
    {
        for (var i = 0; i < table.Columns.Count; i++)
            if (string.Equals(table.Columns[i].Name, name, StringComparison.Ordinal))
                return i;
        return -1;
    }

    /// <summary>The condition that holds for the rows after the row whose key values are <paramref name="values"/>.</summary>
    /// <param name="keys">The keys of the order.</param>
    /// <param name="values">One stored value per key; null only for a nullable key.</param>
    /// <param name="dialect">The dialect, or null for the expanded form with the bare operand.</param>
    internal static SpoPredicate After(IReadOnlyList<KeysetKey> keys, IReadOnlyList<object?> values, ISqlDialect? dialect)
    {
        if (keys.Count == 0 || keys.Count != values.Count)
            throw new ArgumentException(nameof(values), nameof(keys));
        if (dialect is { SupportsRowValueComparison: true } && keys.Count > 1 && keys.All(k => !k.Nullable && k.BareOperand && k.Descending == keys[0].Descending))
            return new SpoRowComparisonPredicate([.. keys.Select(static k => k.Column)], keys[0].Descending ? SpoComparisonOperator.LessThan : SpoComparisonOperator.GreaterThan,
                [.. values.Select(static v => v ?? throw new ArgumentException(nameof(values)))]);
        return From(keys, values, 0);
    }

    private static SpoPredicate From(IReadOnlyList<KeysetKey> keys, IReadOnlyList<object?> values, int at)
    {
        var key = keys[at];
        var rest = at == keys.Count - 1 ? null : From(keys, values, at + 1);
        if (values[at] is not { } value)
        {
            // Safe by the decoder: a null is accepted only for a nullable key.
            if (!key.Nullable)
                throw new ArgumentException(nameof(values), nameof(keys));
            // Inside the NULL bucket the next key decides; NULL sorts first ascending, so every non-NULL row is after it, and last descending, so none is.
            SpoPredicate inBucket = rest is null ? new SpoNullCheckPredicate(key.Column, true) : new SpoAndPredicate(new SpoNullCheckPredicate(key.Column, true), rest);
            return key.Descending ? inBucket : new SpoOrPredicate(inBucket, new SpoNullCheckPredicate(key.Column, false));
        }
        SpoPredicate beyond = Compare(key, key.Descending ? SpoComparisonOperator.LessThan : SpoComparisonOperator.GreaterThan, value);
        // Descending puts the NULL rows last, so they all come after a value.
        if (key.Descending && key.Nullable)
            beyond = new SpoOrPredicate(beyond, new SpoNullCheckPredicate(key.Column, true));
        return rest is null ? beyond : new SpoOrPredicate(beyond, new SpoAndPredicate(Compare(key, SpoComparisonOperator.Equal, value), rest));
    }

    private static SpoPredicate Compare(KeysetKey key, SpoComparisonOperator op, object value)
    {
        SpoPredicate comparison = new SpoKeysetComparisonPredicate(key.Column, op, value, key.Collation);
        return key.Nullable ? new SpoAndPredicate(new SpoNullCheckPredicate(key.Column, false), comparison) : comparison;
    }
}
