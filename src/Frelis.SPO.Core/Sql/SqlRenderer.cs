using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Schema;
using System.Globalization;
using System.Text;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Core.Sql;

/// <summary>One column of a view's SELECT (card P1.F19.2): its name and the indexes of the query's select list it reads; more than one is a combined key.</summary>
/// <param name="Name">The column's name, validated by the dialect.</param>
/// <param name="Sources">The indexes in the select list of the translated query.</param>
internal sealed record ViewSelectColumn(string Name, IReadOnlyList<int> Sources);

/// <summary>Converts a CLR value to the form the provider stores for <paramref name="column"/> of <paramref name="table"/>.</summary>
internal delegate object SqlValueConverter(SchemaColumn column, object? value, string table);

/// <summary>Renders provider-neutral queries and row statements as parameterized SQL through an <see cref="ISqlDialect"/>.</summary>
/// <remarks>
/// The statement shapes are shared; everything that differs between databases comes from the dialect. Identifiers come from the query's
/// table, are matched against it and quoted by the dialect; every value is a parameter. Every predicate renders two-valued (D-46): equality
/// is null-safe, ordering comparisons on nullable columns are wrapped in <c>COALESCE</c>. It never executes anything.
/// </remarks>
internal sealed class SqlRenderer(ISqlDialect dialect, SqlValueConverter toStored, ExistingColumnMap? existingColumns = null)
{
    // .NET's current whitespace characters are all in the BMP. Bind them like any other text value.
    private static readonly string TrimCharacters = new(Enumerable.Range(0, char.MaxValue + 1)
        .Select(value => (char)value).Where(char.IsWhiteSpace).ToArray());

    /// <summary>
    /// The keys of a one-column list as one array parameter: a typed array of their stored values (Guid[], string[], int[], long[]), which the
    /// driver sends as an array of the column's type, or for a column mapped to an existing storage type the dialect's own array parameter
    /// (<see cref="ISqlDialect.KeyArrayOfExisting"/>). Every key of a column of the model is stored the same way, so the first one gives the element type.
    /// </summary>
    internal static object KeyListParameter(ISqlDialect dialect, SqlValueConverter toStored, SchemaColumn column, IReadOnlyList<IReadOnlyList<object>> keys, string table)
    {
        if (column.ExistingStorage is not null)
        {
            var values = new List<object>(keys.Count);
            foreach (var key in keys)
                values.Add(key is [{ } value] ? QueryValue(toStored, column, value, table) : throw new ArgumentException(nameof(keys), nameof(keys)));
            return dialect.KeyArrayOfExisting(column, values);
        }
        Array? array = null;
        for (var i = 0; i < keys.Count; i++)
        {
            var key = keys[i];
            if (key.Count != 1 || key[0] is null)
                throw new ArgumentException(nameof(keys), nameof(keys));
            var stored = toStored(column, key[0], table);
            array ??= NewKeyArray(stored.GetType(), keys.Count);
            if (stored.GetType() != array.GetType().GetElementType())
                throw new ArgumentException(nameof(keys), nameof(keys));
            array.SetValue(stored, i);
        }
        return array!; // Safe: the caller has checked that there is at least one key.
    }

    /// <summary>
    /// The stored form of a constant a query compares with <paramref name="column"/>. A write is checked against the physical range of a mapped integer
    /// column; a comparison is not a write: <c>Quantity &lt; 40000</c> on a smallint column is true for every row, so the constant goes as the next wider
    /// integer type that holds it instead of failing the query.
    /// </summary>
    internal static object QueryValue(SqlValueConverter toStored, SchemaColumn column, object? value, string table)
    {
        for (; ; )
        {
            try
            {
                return toStored(column, value, table);
            }
            // In a condition NaN is the query's mistake (SPO1013), not a value that was to be stored.
            catch (SpoValueException) when (value is double.NaN)
            {
                throw Query.SpoQueryNotSupportedException.ForNaN();
            }
            // A text longer than a bounded mapped column matches no row: it goes as an unbounded text, which the driver neither cuts nor refuses.
            catch (SpoValueException ex) when (ex.Code == SpoValueException.TextTooLongCode && column.ExistingStorage is { } text
                && text.Kind is ExistingColumnKind.BoundedText or ExistingColumnKind.FixedText)
            {
                // A fixed-length column compares padding-insensitively, so text with trailing spaces would match a row it is not equal to.
                if (text.Kind == ExistingColumnKind.FixedText && value is string { Length: > 0 } fixedText && fixedText[^1] == ' ')
                    throw SpoValueException.TextTrailingSpace(table, column.Name);
                column = column with { ExistingStorage = new ExistingColumnStorage(ExistingColumnKind.BoundedText) };
            }
            catch (SpoValueException ex) when (ex.Code == SpoValueException.ValueOutsideColumnRangeCode && column.ExistingStorage is { } storage
                && storage.Kind is ExistingColumnKind.Byte or ExistingColumnKind.Int16 or ExistingColumnKind.Int32)
            {
                column = column with
                {
                    ExistingStorage = storage with { Kind = storage.Kind == ExistingColumnKind.Int32 ? ExistingColumnKind.Int64 : ExistingColumnKind.Int32 },
                };
            }
        }
    }

    public SqlRenderer WithExistingColumns(ExistingColumnMap columns) => new(dialect, toStored, columns);

    public IReadOnlyList<SchemaColumn> BoundSelectedColumns(SpoQuery query) => SelectedColumns(query, existingColumns);

    public SchemaColumn?[] BoundProjectionColumns(SpoQuery query, SchemaColumn?[] columns, int[] ordinals)
    {
        if (existingColumns is null)
            return columns;
        var selected = BoundSelectedColumns(query);
        var bound = (SchemaColumn?[])columns.Clone();
        for (var i = 0; i < bound.Length; i++)
            if (bound[i] is { } column && ordinals[i] is var ordinal and >= 0 && selected[ordinal].ExistingStorage is { } storage)
                bound[i] = column with { ExistingStorage = storage };
        return bound;
    }


    /// <summary>The columns a query returns, in order; names are matched against the table, never trusted.</summary>
    /// <remarks>For a joined query: the outer columns, then the columns of the joined query.</remarks>
    public static IReadOnlyList<SchemaColumn> SelectedColumns(SpoQuery query, ExistingColumnMap? existingColumns = null)
    {
        if (query.Grouping is not null)
            return GroupSchema.Columns(query, existingColumns);
        IReadOnlyList<SchemaColumn> own;
        if (query.Columns is null)
        {
            own = existingColumns is null ? query.Table.Columns
                : [.. query.Table.Columns.Select((column, ordinal) => existingColumns.Bind(query.Table, column, ordinal))];
        }
        else if (query.SelectExpressions is { } exprs)
        {
            var list = new SchemaColumn[query.Columns.Count];
            for (var i = 0; i < query.Columns.Count; i++)
            {
                if (i < exprs.Count && exprs[i] is SpoColumnValueExpression field)
                    list[i] = SelectColumn(query, field.Column, existingColumns) with { Name = query.Columns[i] };
                else if (i < exprs.Count && exprs[i] is { } expr)
                    list[i] = SchemaOfExpression(query.Table, expr, existingColumns) with { Name = query.Columns[i] };
                else
                    list[i] = SelectColumn(query, query.Columns[i], existingColumns);
            }
            own = list;
        }
        else
        {
            own = [.. query.Columns.Select(name => SelectColumn(query, name, existingColumns))];
        }
        return query.Join is null ? own : [.. own, .. Joins(query).SelectMany(join => SelectedColumns(join.Inner, existingColumns))];
    }

    private static SchemaColumn SelectColumn(SpoQuery query, string name, ExistingColumnMap? existingColumns)
    {
        if (query.Table.Columns.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.Ordinal)) is { } own)
            return existingColumns?.Bind(query.Table, own) ?? own;
        return PathColumnOf(query.References, name, existingColumns) ?? throw new ArgumentException(name, nameof(query));
    }

    /// <summary>The joins of <paramref name="query"/> in order: <see cref="SpoQuery.Join"/>, then <see cref="SpoQuery.MoreJoins"/> (card P1.F18.29).</summary>
    internal static IEnumerable<SpoJoin> Joins(SpoQuery query)
    {
        if (query.Join is null)
            yield break;
        yield return query.Join;
        foreach (var more in query.MoreJoins ?? [])
            yield return more;
    }

    // D-135: a legacy lock counter as a value: never null, and a long, so that a compared number beyond the column's range matches nothing.
    private static SchemaColumn CounterValue(string name) => new(name, SpoStorageType.Int64, false) { IsLockCounter = true };

    // D-135: a legacy delete marker as a value: the 0 or 1 of "it has a value", never null.
    private static SchemaColumn MarkerValue(string name) => new(name, SpoStorageType.Int32, false);

    /// <summary>
    /// The column <paramref name="column"/> sorts and compares as: its own, or for a legacy column (D-135) the never-null value its operand
    /// renders, which is not what the table stores (card P1.F18.4d).
    /// </summary>
    internal static SchemaColumn SortedAs(SchemaColumn column) => column switch
    {
        { IsDeleteMarker: true } => ParameterField.Copy(MarkerValue(column.Name), column),
        { IsLockCounter: true } => ParameterField.Copy(CounterValue(column.Name), column),
        _ => column,
    };

    /// <summary>The synthesized schema column describing the result of <paramref name="expr"/> (card P1.F5e.2b), preserving SQLite scaled-integer scale.</summary>
    internal static SchemaColumn SchemaOfExpression(SchemaTable table, SpoValueExpression expr, ExistingColumnMap? existingColumns = null)
    {
        // D-135: as a value, a legacy delete marker is the 0 or 1 its operand renders.
        if (expr is SpoColumnValueExpression marker && table.Columns.FirstOrDefault(c => string.Equals(c.Name, marker.Column, StringComparison.Ordinal)) is { IsDeleteMarker: true } markerColumn)
            return ParameterField.Copy(MarkerValue(marker.Column), markerColumn);
        // D-135: and a legacy lock counter is the long its NULL-as-0 operand renders.
        if (expr is SpoColumnValueExpression counter && table.Columns.FirstOrDefault(c => string.Equals(c.Name, counter.Column, StringComparison.Ordinal)) is { IsLockCounter: true } counterColumn)
            return ParameterField.Copy(CounterValue(counter.Column), counterColumn);
        switch (expr)
        {
            case SpoColumnValueExpression col:
            {
                var field = table.Columns.FirstOrDefault(c => string.Equals(c.Name, col.Column, StringComparison.Ordinal))
                    ?? throw new ArgumentException(col.Column, nameof(expr));
                return existingColumns?.Bind(table, field) ?? field;
            }
            case SpoConstantValueExpression c:
                if (c.StorageType == SpoStorageType.Decimal && c.Value is decimal d)
                    return new SchemaColumn("__c", SpoStorageType.Decimal, IsNullable: false) { Precision = 18, Scale = d.Scale };
                return new SchemaColumn("__c", c.StorageType, IsNullable: c.Value is null);
            case RegisteredQueryFunctionExpression registered:
                var resultType = registered.Function.Registration.ResultType;
                return new SchemaColumn("__v", registered.StorageType,
                    IsNullable: !resultType.IsValueType || Nullable.GetUnderlyingType(resultType) is not null);
            case SpoFunctionValueExpression f:
            {
                var operand = SchemaOfExpression(table, f.Operand, existingColumns);
                return ParameterField.Copy(new SchemaColumn("__v", f.StorageType, operand.IsNullable, DateTimeFormat: operand.DateTimeFormat)
                {
                    ExistingStorage = f.Function == SpoScalarFunction.Date && operand.ExistingStorage?.Kind == ExistingColumnKind.SqliteUtcText
                        ? operand.ExistingStorage : null,
                }, operand);
            }
            case SpoCollectionValueExpression total:
                return total.Result ?? throw SpoQueryNotSupportedException.ForOperator(total.Collection);
            case SpoNegateValueExpression n:
            {
                // The result is the logical number, not the narrow physical column: it is widened when rendered, so its reader must not use the column's type.
                var operand = SchemaOfExpression(table, n.Operand, existingColumns);
                return ParameterField.Copy(operand with { Name = "__v", ExistingStorage = null }, operand);
            }
            case SpoArithmeticValueExpression { Operator: SpoArithmeticOperator.Add, StorageType: SpoStorageType.String }:
                return new SchemaColumn("__v", SpoStorageType.String, IsNullable: false);
            case SpoArithmeticValueExpression a:
            {
                var ls = SchemaOfExpression(table, a.Left, existingColumns);
                var rs = SchemaOfExpression(table, a.Right, existingColumns);
                var mayDivideByZero = a.Operator is SpoArithmeticOperator.Divide or SpoArithmeticOperator.Remainder
                    && a.Right is not SpoConstantValueExpression { Value: int and not 0 or long and not 0L or double and not 0d or decimal and not 0m };
                var nullable = ls.IsNullable || rs.IsNullable || mayDivideByZero;
                if (a.StorageType == SpoStorageType.Decimal && (ls.IsScaledInteger || rs.IsScaledInteger))
                {
                    var s1 = ls.StorageType == SpoStorageType.Decimal ? (ls.Scale ?? 0) : 0;
                    var s2 = rs.StorageType == SpoStorageType.Decimal ? (rs.Scale ?? 0) : 0;
                    var scale = a.Operator == SpoArithmeticOperator.Multiply ? s1 + s2 : Math.Max(s1, s2);
                    return new SchemaColumn("__v", SpoStorageType.Decimal, IsNullable: nullable) { Precision = 18, Scale = scale, DecimalFormat = SpoDecimalFormat.ScaledInteger };
                }
                return new SchemaColumn("__v", a.StorageType, IsNullable: nullable);
            }
            case SpoConditionalValueExpression cond:
            {
                var ts = SchemaOfExpression(table, cond.WhenTrue, existingColumns);
                var fs = SchemaOfExpression(table, cond.WhenFalse, existingColumns);
                var nullable = ts.IsNullable || fs.IsNullable;
                if (cond.StorageType == SpoStorageType.Decimal && (ts.IsScaledInteger || fs.IsScaledInteger))
                {
                    var scale = Math.Max(ts.Scale ?? 0, fs.Scale ?? 0);
                    return new SchemaColumn("__v", SpoStorageType.Decimal, IsNullable: nullable) { Precision = 18, Scale = scale, DecimalFormat = SpoDecimalFormat.ScaledInteger };
                }
                var nonNull = cond.WhenTrue is SpoConstantValueExpression { Value: null } ? fs : ts;
                return nonNull with { Name = "__v", StorageType = cond.StorageType, IsNullable = nullable };
            }
            case SpoCoalesceValueExpression coal:
            {
                var ls = SchemaOfExpression(table, coal.Left, existingColumns);
                var rs = SchemaOfExpression(table, coal.Right, existingColumns);
                var nullable = ls.IsNullable && rs.IsNullable;
                if (coal.StorageType == SpoStorageType.Decimal && (ls.IsScaledInteger || rs.IsScaledInteger))
                {
                    var scale = Math.Max(ls.Scale ?? 0, rs.Scale ?? 0);
                    return new SchemaColumn("__v", SpoStorageType.Decimal, IsNullable: nullable) { Precision = 18, Scale = scale, DecimalFormat = SpoDecimalFormat.ScaledInteger };
                }
                return ls with { Name = "__v", StorageType = coal.StorageType, IsNullable = nullable };
            }
            default:
                throw new ArgumentException(expr.GetType().Name, nameof(expr));
        }
    }

    // A column of a reference path (card P1.F18.2): Path.Column, read from the path's joined table, always nullable (a LEFT JOIN).
    internal static SchemaColumn? PathColumnOf(IReadOnlyList<SpoReferenceJoin>? references, string name, ExistingColumnMap? existingColumns = null)
    {
        var dot = name.LastIndexOf('.');
        if (references is null || dot <= 0)
            return null;
        var join = references.FirstOrDefault(r => string.Equals(r.Path, name[..dot], StringComparison.Ordinal))
            ?? throw new ArgumentException(name, nameof(name));
        var table = join.HierarchyTarget ?? join.Table;
        var column = table.Columns.FirstOrDefault(c => string.Equals(c.Name, name[(dot + 1)..], StringComparison.Ordinal))
            ?? throw new ArgumentException(name, nameof(name));
        return ParameterField.Copy((existingColumns?.Bind(table, column) ?? column) with { IsNullable = true }, column);
    }

    // A key is a Guid, string, int or long (D-110); an IN list over a local list (card P1.F5e.10) takes any stored scalar. The array is made
    // directly, not through Array.CreateInstance, which native AOT cannot follow.
    internal static Array NewKeyArray(Type element, int length) =>
        element == typeof(Guid) ? new Guid[length]
        : element == typeof(string) ? new string[length]
        : element == typeof(int) ? new int[length]
        : element == typeof(long) ? new long[length]
        : element == typeof(short) ? new short[length]
        : element == typeof(byte) ? new byte[length]
        : element == typeof(bool) ? new bool[length]
        : element == typeof(double) ? new double[length]
        : element == typeof(float) ? new float[length]
        : element == typeof(decimal) ? new decimal[length]
        : element == typeof(DateTime) ? new DateTime[length]
        : element == typeof(DateTimeOffset) ? new DateTimeOffset[length]
        : element == typeof(DateOnly) ? new DateOnly[length]
        : element == typeof(TimeOnly) ? new TimeOnly[length]
        : element == typeof(TimeSpan) ? new TimeSpan[length]
        : element == typeof(byte[]) ? new byte[length][]
        : throw new ArgumentException(element.Name, nameof(element));

    /// <summary>
    /// Renders the query, or binds it to the SQL template of its cached plan (card P1.F6.15): the plan's first rendering makes the template, and a
    /// later query that fits it takes the text and fills the parameters from its own values, with no rendering. A query that does not fit is rendered.
    /// </summary>
    public SqlStatement Select(SpoQuery query) => SelectWithTemplate(query, count: false);

    private SqlStatement SelectWithTemplate(SpoQuery query, bool count)
    {
        if (existingColumns is { NeedsCustomStatements: true } || query.Render is not { } slot)
            return count ? CountCold(query) : SelectCold(query);
        foreach (var known in slot.Templates)
        {
            if (known is SelectTemplate template && template.TryBind(this, query, toStored, count, out var bound))
            {
                if (slot.Verify && !SelectTemplate.Same(bound, count ? CountCold(query) : SelectCold(query)))
                    throw new StatementCacheMismatchException();
                slot.Note(true);
                return bound;
            }
        }
        var rendered = count ? CountCold(query) : SelectCold(query);
        slot.Note(false);
        if (slot.CanLearn)
        {
            // Another ObjectSpace's scope of the same plan gives another template, up to a few; a shape that cannot be made one counts as a failure.
            if (SelectTemplate.TryLearn(this, dialect, toStored, query, rendered, count) is { } learned)
                slot.Add(learned);
            else
                slot.NoteFailed();
        }
        return rendered;
    }

    private SqlStatement SelectCold(SpoQuery query) => Fitted(fit =>
    {
        var statement = new Statement(dialect, toStored, existingColumns, query.Table, query.Alias, query.Grouping, query.References) { PadKeyLists = fit.Pad, JsonLists = fit.Lists };
        var columns = string.Join(", ", statement.SelectList(query));
        return statement.Finish(statement.Select(columns, query, true));
    });

    /// <summary>
    /// Renders the one SELECT of a view definition (card P1.F19.2): every constant is a literal the dialect writes from its typed value, never a
    /// parameter, since a view has none. The select list is one column per entry of <paramref name="columns"/>, in that order.
    /// </summary>
    /// <param name="query">The translated definition after the row scope; no ordering, paging or join.</param>
    /// <param name="columns">The view's columns: each one's name and the indexes in the query's select list it reads (several for a combined key).</param>
    /// <returns>The text of the SELECT; it has no parameters.</returns>
    public string SelectView(SpoQuery query, IReadOnlyList<ViewSelectColumn> columns) => SelectView(query, columns, null);

    internal string SelectView(SpoQuery query, IReadOnlyList<ViewSelectColumn> columns, Func<string, string>? renderBareTableName)
    {
        if (query.OrderBy.Count > 0 || query.Skip is not null || query.Take is not null || query.Join is not null)
            throw new ArgumentException(nameof(query), nameof(query));
        var statement = new Statement(dialect, toStored, existingColumns, query.Table, query.Alias, query.Grouping, query.References)
        {
            Literals = true,
            RenderBareTableName = renderBareTableName,
        };
        var list = statement.SelectList(query).ToArray();
        var schemas = SelectedColumns(query);
        var select = string.Join(", ", columns.Select(column => (column.Sources.Count == 1
            ? list[column.Sources[0]]
            : dialect.ViewKey([.. column.Sources.Select(source => (list[source], schemas[source]))])) + " AS " + dialect.QuoteIdentifier(column.Name)));
        var text = statement.Select(select, query, ordered: false);
        // The statement was rendered with literals only: a parameter here would be a value that escaped the dialect.
        return statement.Finish(text).Parameters.Count == 0 ? text : throw new InvalidOperationException(nameof(SelectView));
    }

    // How one attempt renders its key lists: padded (card P1.F6.7), and every longer list as one JSON parameter (card P1.F5e.10b).
    private readonly record struct Fit(bool Pad, bool Lists);

    // Renders with padded key lists where the dialect pads them; a statement that does not fit the parameter limit only because of the padding
    // is rendered again with the lists as they are, and one that still does not fit again with its longer lists as one JSON parameter each, so
    // that several lists, or a list beside other parameters, never turn into an error while a list can be carried that way.
    private SqlStatement Fitted(Func<Fit, SqlStatement> render)
    {
        if (dialect.PadsKeyLists && !dialect.KeyListsAreArrays)
        {
            try
            {
                return render(new Fit(true, false));
            }
            catch (Exception ex) when (ex is PaddingOverflowException or ListOverflowException)
            {
                // Rendered again below.
            }
        }
        try
        {
            return render(default);
        }
        catch (ListOverflowException)
        {
            return render(new Fit(false, true));
        }
    }


    private sealed class PaddingOverflowException : Exception;

    private sealed class ListOverflowException : Exception;

    /// <summary>
    /// Renders <see cref="Select"/> as one statement per batch of keys when the query holds a <see cref="SpoKeyInPredicate"/> that is not
    /// reachable through OR or NOT and is too long for <c>MaxParameters</c>; the keys of every batch fit together with the other parameters.
    /// </summary>
    /// <remarks>
    /// Each batch is ordered on its own, so the caller merges the results. Skip and Take cannot span batches and are rejected when more than
    /// one is needed. With several key lists in the AND chain (a set condition of a query filter beside the keys, card P1.F10.7) the
    /// longest is split and the others go whole into every batch: splitting one conjunct of an AND does not change the result.
    /// </remarks>
    public IReadOnlyList<SqlStatement> SelectBatches(SpoQuery query)
    {
        var keyIn = FindKeyIn(query.Where);
        // One array parameter takes any number of keys (D-83).
        if (keyIn is null || (dialect.KeyListsAreArrays && keyIn.Columns.Count == 1))
            return [Select(query)];

        var fixedParameters = Select(query with { Where = Replace(query.Where!, keyIn, new SpoKeyInPredicate(keyIn.Columns, [])) }).Parameters.Count;
        var perBatch = (dialect.MaxParameters - fixedParameters) / Math.Max(keyIn.Columns.Count, 1);
        var fits = perBatch;
        // A full batch is a bucket, so it is not padded (card P1.F6.7); the last, smaller one pads to at most that size.
        perBatch = KeyListBuckets.Fit(dialect, perBatch);
        if (perBatch < 1)
            throw new ArgumentException(nameof(SpoKeyInPredicate), nameof(query));
        if (keyIn.Keys.Count <= fits)
            return [Select(query)];
        if (query.Skip is not null || query.Take is not null)
            throw new ArgumentException(nameof(SpoQuery.Take), nameof(query));

        var statements = new List<SqlStatement>();
        for (var start = 0; start < keyIn.Keys.Count; start += perBatch)
        {
            var batch = new SpoKeyInPredicate(keyIn.Columns, [.. keyIn.Keys.Skip(start).Take(perBatch)]);
            statements.Add(Select(query with { Where = Replace(query.Where!, keyIn, batch) }));
        }
        return statements;
    }

    // Only the AND chain at the top is searched: under OR or NOT the keys cannot be split without changing the result.
    // The longest key list wins; on a tie, the first.
    private static SpoKeyInPredicate? FindKeyIn(SpoPredicate? predicate)
    {
        switch (predicate)
        {
            case SpoKeyInPredicate k:
                return k;
            case SpoAndPredicate a:
                var left = FindKeyIn(a.Left);
                var right = FindKeyIn(a.Right);
                return left is null || (right is not null && right.Keys.Count * right.Columns.Count > left.Keys.Count * left.Columns.Count) ? right : left;
            default:
                return null;
        }
    }

    private static SpoPredicate Replace(SpoPredicate predicate, SpoKeyInPredicate target, SpoKeyInPredicate replacement) =>
        ReferenceEquals(predicate, target) ? replacement
        : predicate is SpoAndPredicate a ? new SpoAndPredicate(Replace(a.Left, target, replacement), Replace(a.Right, target, replacement))
        : predicate;

    /// <summary>Renders <c>COUNT(*)</c> over the rows the query selects, after Skip and Take.</summary>
    public SqlStatement Count(SpoQuery query) => SelectWithTemplate(query, count: true);

    private SqlStatement CountCold(SpoQuery query)
    {
        return Fitted(fit =>
        {
            var statement = new Statement(dialect, toStored, existingColumns, query.Table, query.Alias, query.Grouping, query.References) { PadKeyLists = fit.Pad, JsonLists = fit.Lists };
            // Distinct rows are counted over the selected columns themselves (card P1.F18.11), not over a constant.
            var counted = query.Distinct && query.Columns is not null ? string.Join(", ", statement.SelectList(query)) : dialect.CountedColumn;
            return statement.Finish($"SELECT COUNT(*) FROM {dialect.DerivedTable(statement.Select(counted, query, Paged(query)))}");
        });
    }

    /// <summary>Renders one aggregate of a column over the rows the query selects, after Skip and Take (S-05b1).</summary>
    /// <param name="schema">The schema column that was aggregated, which gives the CLR type of a <c>Min</c> or <c>Max</c> result.</param>
    public SqlStatement Aggregate(SpoQuery query, SpoAggregate aggregate, string column, out SchemaColumn schema)
    {
        SchemaColumn? aggregated = null;
        var rendered = Fitted(fit => RenderAggregate(query, aggregate, column, fit, out aggregated));
        schema = aggregated!; // Safe: the rendering that returned has set it.
        return rendered;
    }

    private SqlStatement RenderAggregate(SpoQuery query, SpoAggregate aggregate, string column, Fit fit, out SchemaColumn schema)
    {
        // Aggregates are not padded, as before; only the form of a long list can change.
        var statement = new Statement(dialect, toStored, existingColumns, query.Table, query.Alias, query.Grouping, query.References) { JsonLists = fit.Lists };
        string innerSelect;
        if (query.AggregateExpression is { } expr)
        {
            schema = SchemaOfExpression(query.Table, expr, existingColumns) with { Name = "__v" };
            innerSelect = $"{statement.RenderValue(expr)} AS {dialect.QuoteIdentifier(schema.Name)}";
        }
        else
        {
            schema = statement.Column(column);
            innerSelect = statement.Reference(schema);
            if (schema.ExistingStorage is not null)
            {
                var comparable = dialect.ComparableColumn(innerSelect, schema);
                if (comparable != innerSelect)
                    innerSelect = $"{comparable} AS {dialect.QuoteIdentifier(schema.Name)}";
            }
            // D-135, card P1.F20.4: a minimum or maximum over no row stays NULL, as over any other column.
            if (schema.IsLegacyAuditTime)
                schema = schema with { IsLegacyAuditTime = false };
            if (schema.IsLockCounter)
            {
                // D-135: NULL counts as 0 in a sum, a minimum and an average too.
                innerSelect = $"COALESCE({innerSelect}, 0) AS {dialect.QuoteIdentifier(schema.Name)}";
                schema = CounterValue(schema.Name);
            }
        }
        var name = dialect.QuoteIdentifier(schema.Name);
        var function = aggregate switch
        {
            SpoAggregate.Sum => "SUM",
            SpoAggregate.Min => "MIN",
            SpoAggregate.Max => "MAX",
            SpoAggregate.Average => "AVG",
            _ => throw new ArgumentOutOfRangeException(nameof(aggregate)),
        };
        var from = dialect.DerivedTable(statement.Select(innerSelect, query, Paged(query)));
        // A decimal average is SUM and COUNT, divided as decimal by the caller: AVG would go through floating point or a database-chosen scale (D-67).
        if (aggregate == SpoAggregate.Average && schema.StorageType == SpoStorageType.Decimal)
            return statement.Finish($"SELECT SUM({name}), {dialect.CountExpression(name)} FROM {from}");
        // The count of the values tells a sum or average that is not a number from one over nothing.
        if (dialect.NaNIsNull && schema.StorageType == SpoStorageType.Double && aggregate is SpoAggregate.Sum or SpoAggregate.Average)
            return statement.Finish($"SELECT {function}({name}), {dialect.CountExpression(name)} FROM {from}");
        // An int sum is checked against int at the end, so it is added up in 64 bits where the database would add ints.
        if (aggregate == SpoAggregate.Sum && schema.StorageType == SpoStorageType.Int32)
            return statement.Finish($"SELECT {dialect.SumExpression(name, schema)} FROM {from}");
        var argument = aggregate == SpoAggregate.Average ? dialect.AverageArgument(name, schema) : name;
        return statement.Finish($"SELECT {function}({argument}) FROM {from}");
    }

    /// <summary>Renders <c>EXISTS</c> over the rows the query selects, after Skip and Take.</summary>
    public SqlStatement Exists(SpoQuery query)
    {
        return Fitted(fit =>
        {
            var statement = new Statement(dialect, toStored, existingColumns, query.Table, query.Alias, query.Grouping, query.References) { PadKeyLists = fit.Pad, JsonLists = fit.Lists };
            return statement.Finish(dialect.ExistsStatement(statement.Select("1", query, Paged(query))));
        });
    }

    /// <summary>
    /// Renders one statement that tells for each probe whether its table holds a matching row (P1.F5c.7): one integer, one bit per
    /// probe, the first probe in the lowest bit. <c>CASE WHEN EXISTS</c> reads the same in every dialect.
    /// </summary>
    public SqlStatement Probe(IReadOnlyList<(SchemaTable Table, SpoPredicate Where)> probes)
    {
        if (probes.Count is 0 or > Data.IReferrerProbeConnection.MaxProbes)
            throw new ArgumentOutOfRangeException(nameof(probes));
        var statement = new Statement(dialect, toStored, existingColumns, probes[0].Table);
        var parts = new List<string>(probes.Count);
        for (var i = 0; i < probes.Count; i++)
            parts.Add($"(CASE WHEN EXISTS({statement.Matching(probes[i].Table, probes[i].Where)}) THEN {1 << i} ELSE 0 END)");
        return statement.Finish("SELECT " + string.Join(" + ", parts));
    }

    /// <summary>
    /// The parameter values of the company condition of a keyed statement on <paramref name="keyed"/> (card P1.F6.3), in marker order: what
    /// <c>CompanyCondition</c> binds behind the key, made by the same code. Empty for a table without active companies, and for an empty set
    /// (rendered as false). A typed statement cached per number of companies binds these behind its key values.
    /// </summary>
    public object[] CompanyParameters(SchemaTable keyed)
    {
        if (keyed is not { CompanyScope.Count: > 0 } || (keyed.CompanyColumn is null && keyed.JoinedCompanyColumns is null))
            return [];
        var statement = new Statement(dialect, toStored, existingColumns, keyed);
        _ = statement.CompanyCondition();
        return statement.Values();
    }

    /// <summary>Renders the read of one row by key; <paramref name="key"/> holds the stored key values in key-column order.</summary>
    public SqlStatement ReadRow(SchemaTable table, IReadOnlyList<(SchemaColumn Column, object Value)> key) =>
        ReadRow(table, key, Frelis.SPO.Abstractions.ObjectSpace.SpoLockMode.None, noWait: false);

    /// <summary>
    /// Renders the read of one row by its key with the dialect's row lock (D-86): a table hint behind the table name or a clause at
    /// the end, whichever the dialect has; with <see cref="Frelis.SPO.Abstractions.ObjectSpace.SpoLockMode.None"/> the plain read.
    /// The key values are parameters, as in every read.
    /// </summary>
    public SqlStatement ReadRow(SchemaTable table, IReadOnlyList<(SchemaColumn Column, object Value)> key, Frelis.SPO.Abstractions.ObjectSpace.SpoLockMode mode, bool noWait)
    {
        Scoped(table, key);
        var statement = new Statement(dialect, toStored, existingColumns, table);
        // A column not granted to the context keeps its place as NULL (card P1.F10.9).
        var columns = string.Join(", ", table.Columns.Select(c => Withheld(table.Withheld, c) ? "NULL" : statement.Reference(c)));
        // A read joined across a hierarchy's tables (card P1.F2b.6) locks the root row: every write of such an object writes it first.
        var (hint, clause) = mode == Frelis.SPO.Abstractions.ObjectSpace.SpoLockMode.None
            ? (string.Empty, string.Empty)
            : table.Shape is null
                ? (dialect.LockHint(mode, noWait), dialect.LockClause(mode, noWait))
                : (dialect.LockHint(mode, noWait), dialect.LockClauseOf(mode, noWait, Statement.LevelAlias(null, 0)));
        var where = $"{statement.KeyCondition(key)}{statement.CompanyCondition()}{statement.FilterCondition()}";
        return statement.Finish($"SELECT {columns} FROM {statement.Source(hint)} WHERE {where}{clause}");
    }

    private static bool Withheld(IReadOnlyList<string>? withheld, SchemaColumn column) =>
        withheld is not null && withheld.Contains(column.Name, StringComparer.Ordinal);

    /// <summary>
    /// Renders the statements of a bulk command (D-137, card P1.F22.1): the delete of link rows first, then the set-based <c>UPDATE</c> or
    /// <c>DELETE</c>. Every statement needs its table's row scope in its filter, as any statement does (SPO1153).
    /// </summary>
    public IReadOnlyList<SqlStatement> Bulk(BulkCommand command)
    {
        var statements = new List<SqlStatement>(command.Before.Count + command.Leading.Count + 1);
        foreach (var (table, where) in command.Before)
            statements.Add(Whole(table, link => link.BulkDelete(where)));
        foreach (var leading in command.Leading)
            statements.Add(Whole(leading.Table, level => leading.Sets is null ? level.BulkDelete(leading.Where) : level.BulkUpdate(leading.Sets, leading.Where)));
        statements.Add(Whole(command.Table, main => command.Sets is null ? main.BulkDelete(command.Where, command.Returning) : main.BulkUpdate(command.Sets, command.Where, command.Returning)));
        return statements;
    }

    // One statement of a bulk command: not padded, and rendered again with its long lists as JSON when it does not fit.
    private SqlStatement Whole(SchemaTable table, Func<Statement, string> text)
    {
        try
        {
            return Render(false);
        }
        catch (ListOverflowException)
        {
            return Render(true);
        }

        SqlStatement Render(bool lists)
        {
            var statement = new Statement(dialect, toStored, existingColumns, table) { JsonLists = lists };
            return statement.Finish(text(statement));
        }
    }

    /// <summary>
    /// Renders a raw statement (D-136, card P1.F21.1): the application's text as it is, every value a parameter of its own, a list one parameter
    /// per item, an identifier quoted by the dialect. Nothing but <see cref="RawText"/> becomes text.
    /// </summary>
    public SqlStatement Raw(IReadOnlyList<RawPart> parts)
    {
        var statement = new Statement(dialect, toStored, existingColumns, RawTable);
        var text = new StringBuilder();
        foreach (var part in parts)
        {
            switch (part)
            {
                case RawText t:
                    text.Append(t.Text);
                    break;
                case RawValue v:
                    text.Append(statement.AddRawParameter(toStored(v.Column, v.Value, RawTable.Name), v.Loggable));
                    break;
                case RawList l:
                    text.Append(l.Values.Count == 0 ? "NULL" : string.Join(", ", l.Values.Select(item => statement.AddRawParameter(toStored(l.Column, item, RawTable.Name), l.Loggable))));
                    break;
                case RawIdentifier i:
                    text.Append(i.IsTable ? dialect.QuoteTable(i.Name) : dialect.QuoteIdentifier(i.Name));
                    break;
                default:
                    throw new ArgumentException(part.GetType().Name, nameof(parts));
            }
        }
        return statement.Finish(text.ToString());
    }

    // The name providers use in value errors of a raw statement: it names no real table.
    private static readonly SchemaTable RawTable = new("raw", [], []);

    /// <summary>Renders the insert of one row; <paramref name="stored"/> holds one stored value per column, in schema order.</summary>
    public SqlStatement Insert(SchemaTable table, IReadOnlyList<object> stored)
    {
        Scoped(table, null);
        var statement = new Statement(dialect, toStored, existingColumns, table);
        if (table.Columns.Any(static c => c.IsGenerated || c.IsDatabaseFilled))
            return InsertWithDatabaseColumns(statement, table, stored);
        var columns = string.Join(", ", table.Columns.Select(c => dialect.QuoteIdentifier(c.Name)));
        var markers = string.Join(", ", stored.Select((value, index) => statement.AddParameter(value, table.Columns[index])));
        return statement.Finish($"INSERT INTO {dialect.QuoteTable(table.Name)} ({columns}) VALUES ({markers})");
    }

    // D-135, card P1.F20.2a: a column the database generates is left out of the insert and read back by the same statement, so nothing can
    // change it between.
    private SqlStatement InsertWithDatabaseColumns(Statement statement, SchemaTable table, IReadOnlyList<object> stored)
    {
        var written = new List<string>(table.Columns.Count);
        var markers = new List<string>(table.Columns.Count);
        for (var i = 0; i < table.Columns.Count; i++)
        {
            if (table.Columns[i].IsGenerated || table.Columns[i].IsDatabaseFilled)
                continue;
            written.Add(dialect.QuoteIdentifier(table.Columns[i].Name));
            markers.Add(statement.AddParameter(stored[i], table.Columns[i]));
        }
        var values = written.Count == 0 ? "DEFAULT VALUES" : $"({string.Join(", ", written)}) VALUES ({string.Join(", ", markers)})";
        var returned = table.Columns.Where(static c => c.IsGenerated).ToArray();
        var returning = returned.Length == 0 ? string.Empty : dialect.InsertReturning(returned);
        return statement.Finish($"INSERT INTO {dialect.QuoteTable(table.Name)} {values}{returning}");
    }

    /// <summary>
    /// Renders the insert of <paramref name="rowCount"/> rows of one table in one statement (card P1.F6.9): <c>INSERT INTO t (columns) VALUES (…), (…)</c>.
    /// Row <c>r</c> takes the parameters <c>r * columns</c> to <c>r * columns + columns - 1</c>, column by column in schema order; the text holds no value.
    /// </summary>
    /// <remarks>The caller keeps <paramref name="rowCount"/> times the column count within the provider's parameter limit.</remarks>
    public string InsertMany(SchemaTable table, int rowCount)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(rowCount, 1);
        Scoped(table, null);
        var columnCount = table.Columns.Count;
        var columns = string.Join(", ", table.Columns.Select(c => dialect.QuoteIdentifier(c.Name)));
        var text = new System.Text.StringBuilder().Append("INSERT INTO ").Append(dialect.QuoteTable(table.Name)).Append(" (").Append(columns).Append(") VALUES ");
        for (var r = 0; r < rowCount; r++)
        {
            text.Append(r == 0 ? "(" : ", (");
            for (var c = 0; c < columnCount; c++)
                text.Append(c == 0 ? "" : ", ").Append(dialect.ParameterMarker((r * columnCount) + c));
            text.Append(')');
        }
        return text.ToString();
    }

    /// <summary>Renders the update of one row by key; with a <paramref name="version"/> the row is also matched by its expected stored version.</summary>
    public SqlStatement Update(SchemaTable table, IReadOnlyList<(SchemaColumn Column, object Value)> changes,
        IReadOnlyList<(SchemaColumn Column, object Value)> key, (SchemaColumn Column, object Value)? version, int parameterBase = 0)
    {
        Scoped(table, key);
        var statement = new Statement(dialect, toStored, existingColumns, table) { ParameterBase = parameterBase };
        var assignments = string.Join(", ", changes.Select(c => $"{dialect.QuoteIdentifier(c.Column.Name)} = {statement.AddParameter(c.Value, c.Column)}"));
        var where = statement.KeyCondition(key) + statement.CompanyCondition() + statement.FilterCondition() + statement.VersionCondition(version);
        return statement.Finish($"UPDATE {dialect.QuoteTable(table.Name)} SET {assignments} WHERE {where}");
    }

    /// <summary>
    /// Renders <paramref name="count"/> single-row updates of one shape (card P1.F6.10), one text per statement. Statement <c>s</c> takes the parameters
    /// from <c>s * stride</c> on: its changes first, then its key columns, then its version, as one statement of its own would.
    /// </summary>
    public string[] UpdateMany(SchemaTable table, IReadOnlyList<SchemaColumn> changes, IReadOnlyList<SchemaColumn> key, SchemaColumn? version, int count)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        var stride = changes.Count + key.Count + (version is null ? 0 : 1);
        var texts = new string[count];
        for (var s = 0; s < count; s++)
            texts[s] = Update(table, [.. changes.Select(c => (c, (object)DBNull.Value))], [.. key.Select(c => (c, (object)DBNull.Value))],
                version is { } v ? (v, (object)DBNull.Value) : null, s * stride).Text;
        return texts;
    }

    /// <summary>Renders <paramref name="count"/> single-row deletes of one shape (card P1.F6.10), one text per statement; statement <c>s</c> takes its key columns and its version from <c>s * stride</c> on.</summary>
    public string[] DeleteMany(SchemaTable table, IReadOnlyList<SchemaColumn> key, SchemaColumn? version, int count)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        var stride = key.Count + (version is null ? 0 : 1);
        var texts = new string[count];
        for (var s = 0; s < count; s++)
            texts[s] = Delete(table, [.. key.Select(c => (c, (object)DBNull.Value))], version is { } v ? (v, (object)DBNull.Value) : null, s * stride).Text;
        return texts;
    }

    /// <summary>Renders the delete of one row by key; with a <paramref name="version"/> a row whose version moved on is not deleted (D-52).</summary>
    public SqlStatement Delete(SchemaTable table, IReadOnlyList<(SchemaColumn Column, object Value)> key, (SchemaColumn Column, object Value)? version, int parameterBase = 0)
    {
        Scoped(table, key);
        var statement = new Statement(dialect, toStored, existingColumns, table) { ParameterBase = parameterBase };
        var where = statement.KeyCondition(key) + statement.CompanyCondition() + statement.FilterCondition() + statement.VersionCondition(version);
        return statement.Finish($"DELETE FROM {dialect.QuoteTable(table.Name)} WHERE {where}");
    }

    /// <summary>
    /// Renders the statement that takes numbers from one counter of a sequential property (D-87). <paramref name="counterKey"/>
    /// holds the stored entity id, field number and series key with their columns; <paramref name="series"/> the series columns
    /// of the entity's table with their stored values; <paramref name="count"/> how many numbers are taken. All are parameters.
    /// </summary>
    /// <param name="tenant">In tenant mode (D-88, card P1.F10.4b) the tenant of the ObjectSpace: it leads the counter's key and is the
    /// first condition of the <c>MAX</c> over the entity's rows, a parameter of its own in both places. A counter table or an entity
    /// table in tenant mode without it, or the ObjectSpace's view of the entity table, is refused (SPO1153).</param>
    /// <param name="company">In company mode (D-157, card P1.F10.5a-3) the company of the series: it follows the tenant in the counter's key
    /// and, for a company-owned entity table, is the next condition of the <c>MAX</c>, a parameter of its own in both places. A class that is
    /// not company-owned has the empty company in the counter's key. A counter table or a company-owned entity table without it is refused (SPO1153).</param>
    public SqlStatement TakeNumbers(SchemaTable counters, IReadOnlyList<(SchemaColumn Column, object Value)> counterKey, SchemaColumn nextValue, object count,
        SchemaTable table, SchemaColumn number, IReadOnlyList<(SchemaColumn Column, object Value)> series, object? floor = null, bool exact = false, Guid? tenant = null,
        Guid? company = null)
    {
        const string alias = "t";
        if ((counters.CompanyColumn is not null || table.CompanyColumn is not null) && (company is null || counters.CompanyColumn is null || table.StoredTable is not null))
            throw new ObjectSpace.SpoObjectSpaceException(ObjectSpace.SpoObjectSpaceException.UnscopedStatement,
                Resources.CoreMessages.UnscopedStatement(counters.CompanyColumn is null ? counters.Name : table.Name));
        if ((counters.TenantColumn is not null || table.TenantColumn is not null) && (tenant is null || table.StoredTable is not null))
            throw new ObjectSpace.SpoObjectSpaceException(ObjectSpace.SpoObjectSpaceException.UnscopedStatement,
                Resources.CoreMessages.UnscopedStatement(counters.TenantColumn is not null ? counters.Name : table.Name));
        var statement = new Statement(dialect, toStored, existingColumns, table, alias);
        var counterTenant = counters.TenantColumn is { } c ? counters.Columns.First(x => string.Equals(x.Name, c, StringComparison.Ordinal)) : null;
        var tenantMarker = counterTenant is null ? null : statement.AddParameter(toStored(counterTenant, tenant, counters.Name), counterTenant);
        var counterCompany = counters.CompanyColumn is { } cc ? counters.Columns.First(x => string.Equals(x.Name, cc, StringComparison.Ordinal)) : null;
        var companyMarker = counterCompany is null ? null : statement.AddParameter(toStored(counterCompany, company, counters.Name), counterCompany);
        var markers = counterKey.Select(k => statement.AddParameter(k.Value, k.Column)).ToArray();
        // Setting the counter takes no count; the number it is set to is the floor.
        var taken = exact ? string.Empty : statement.AddParameter(count, source: null);
        var numberColumn = dialect.QualifiedColumn(alias, number.Name);
        var conditions = new List<string>(series.Count + 2);
        // The tenant's rows only, as the first condition: the counter of one tenant never sees the numbers of another.
        if (table.TenantColumn is { } t && table.Columns.First(x => string.Equals(x.Name, t, StringComparison.Ordinal)) is var tableTenant)
            conditions.Add(dialect.KeyEquals(dialect.QualifiedColumn(alias, tableTenant.Name), statement.AddParameter(toStored(tableTenant, tenant, table.Name), tableTenant), tableTenant));
        // A company-owned entity: the company's rows only, behind the tenant's.
        if (table.CompanyColumn is { } k && table.Columns.First(x => string.Equals(x.Name, k, StringComparison.Ordinal)) is var tableCompany)
            conditions.Add(dialect.KeyEquals(dialect.QualifiedColumn(alias, tableCompany.Name), statement.AddParameter(toStored(tableCompany, company, table.Name), tableCompany), tableCompany));
        conditions.AddRange(series.Select(s => dialect.KeyEquals(dialect.QualifiedColumn(alias, s.Column.Name), statement.AddParameter(s.Value, s.Column), s.Column)));
        // The condition of the number's unique index, so the index serves the MAX; a nullable number is asked for a value first.
        conditions.Add($"{numberColumn} IS NOT NULL AND {numberColumn} <> 0");
        var parts = new SqlNumberParts(
            dialect.QuoteTable(counters.Name),
            dialect.QuoteIdentifier(counterKey[0].Column.Name), dialect.QuoteIdentifier(counterKey[1].Column.Name), dialect.QuoteIdentifier(counterKey[2].Column.Name),
            dialect.QuoteIdentifier(nextValue.Name), markers[0], markers[1], markers[2], taken,
            dialect.QuoteTable(table.Name), alias, numberColumn, string.Join(" AND ", conditions),
            floor is null ? null : statement.AddParameter(floor, number),
            counterTenant is null ? null : dialect.QuoteIdentifier(counterTenant.Name), tenantMarker,
            counterCompany is null ? null : dialect.QuoteIdentifier(counterCompany.Name), companyMarker);
        return statement.Finish(exact ? dialect.SetNextNumber(parts) : dialect.TakeNumbers(parts));
    }

    // D-88, card P1.F10.4: a keyed statement or an insert on a tenant table must carry the tenant column, which only Core's RowScope
    // fills in; the ObjectSpace's view of the table (without it) or a key without it never reaches the database.
    // Card P1.F10.5a-2: a keyed statement on a company-owned table carries the company in its key (a link row) or the active companies
    // as a condition (an entity row, whose key is its Id alone, D-156); an insert carries the company column. Only RowScope fills them in.
    private static void Scoped(SchemaTable table, IReadOnlyList<(SchemaColumn Column, object Value)>? key)
    {
        if (table.CompanyColumn is { } company)
        {
            var companyCarried = table.StoredTable is null && (key is null
                ? table.Columns.Any(c => string.Equals(c.Name, company, StringComparison.Ordinal))
                : table.CompanyScope is not null || table.AllCompanies || key.Any(k => string.Equals(k.Column.Name, company, StringComparison.Ordinal)));
            if (!companyCarried)
                throw new ObjectSpace.SpoObjectSpaceException(ObjectSpace.SpoObjectSpaceException.UnscopedStatement, Resources.CoreMessages.UnscopedStatement(table.Name));
        }
        if (table.JoinedCompanyColumns is { Count: > 0 } joinedCompanies)
        {
            var joinedCarried = table.StoredTable is null && (key is null
                ? joinedCompanies.All(jc => table.Columns.Any(c => string.Equals(c.Name, jc, StringComparison.Ordinal)))
                : table.CompanyScope is not null || table.AllCompanies);
            if (!joinedCarried)
                throw new ObjectSpace.SpoObjectSpaceException(ObjectSpace.SpoObjectSpaceException.UnscopedStatement, Resources.CoreMessages.UnscopedStatement(table.Name));
        }
        if (table.TenantColumn is not { } tenant)
            return;
        var carries = table.StoredTable is null && (key is null
            ? table.Columns.Any(c => string.Equals(c.Name, tenant, StringComparison.Ordinal))
            : key.Any(k => string.Equals(k.Column.Name, tenant, StringComparison.Ordinal)));
        if (!carries)
            throw new ObjectSpace.SpoObjectSpaceException(ObjectSpace.SpoObjectSpaceException.UnscopedStatement, Resources.CoreMessages.UnscopedStatement(table.Name));
    }

    private static bool Paged(SpoQuery query) => query.Skip is not null || query.Take is not null;

    /// <summary>
    /// Whether a rendered statement adds numbers up. A server reports an overflow of SUM (or AVG) and of an operation inside the query with
    /// the same error, so this decides which of the two a failed read is.
    /// </summary>
    internal static bool AddsUp(string statement) =>
        statement.Contains("SUM(", StringComparison.OrdinalIgnoreCase) || statement.Contains("AVG(", StringComparison.OrdinalIgnoreCase);

    /// <summary>The parameters and predicates of one statement under construction.</summary>
    /// <summary>The table a predicate or column belongs to and the alias that qualifies its columns, if any.</summary>
    /// <param name="Used">For a read shape in a sub-select (card P1.F2b.10): the levels its parts named, which its FROM joins.</param>
    private sealed record Scope(SchemaTable Table, string? Alias, SpoGrouping? Grouping = null, bool[]? Used = null);

    private sealed class Statement(ISqlDialect dialect, SqlValueConverter toStored, ExistingColumnMap? existingColumns, SchemaTable table, string? alias = null, SpoGrouping? grouping = null,
        IReadOnlyList<SpoReferenceJoin>? references = null)
    {
        private readonly List<object> parameters = [];
        private readonly List<ParameterField?>? parameterFields = Diagnostics.ValueMarks.Enabled ? [] : null;
        private readonly Scope primary = new(table, alias, grouping);

        public Func<string, string>? RenderBareTableName { get; init; }

        private string QuoteTable(string name)
        {
            var quoted = dialect.QuoteTable(name);
            if (RenderBareTableName is null)
                return quoted;
            var bare = QualifiedName.Bare(name);
            var rendered = RenderBareTableName(name);
            if (bare == rendered)
                return quoted;

            // Keep the dialect's quoting and default/explicit schema; only the bare name gets the token.
            var start = quoted.Length - dialect.QuoteIdentifier(bare).Length + 1;
            return quoted[..start] + rendered + quoted[(start + bare.Length)..];
        }

        private string AliasedTable(string name, string tableAlias) => RenderBareTableName is null
            ? dialect.AliasedTable(name, tableAlias)
            : QuoteTable(name) + " AS " + dialect.QuoteIdentifier(tableAlias);

        // Card P1.F18.2: the columns of reference paths handed out so far, each with the alias of its join; found by reference.
        private readonly Dictionary<SchemaColumn, string> pathAliases = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<string, SchemaColumn> pathColumns = new(StringComparer.Ordinal);

        // A grouped query with a value expression as a key or an aggregate input is rendered over a derived table that computes each
        // expression once: the select list, GROUP BY, HAVING and ORDER BY then name its columns, so the server never has to match two
        // renderings of the same expression (each one carries parameters of its own, and PostgreSQL and SQL Server compare by text).
        private readonly DerivedGroup? derived = grouping is not null
            && (grouping.KeyExpressions?.Any(static e => e is not null) == true || grouping.Outputs.Any(static o => o.Expression is not null))
            ? new DerivedGroup() : null;

        private sealed class DerivedGroup
        {
            public List<(string Name, string Sql)> Items { get; } = [];
            public Dictionary<string, string> Keys { get; } = new(StringComparer.Ordinal);
            public Dictionary<string, string> Values { get; } = new(StringComparer.Ordinal);
        }

        // The column of the derived table that holds group key keyName; its expression is rendered the first time it is asked for.
        private string DerivedKey(string keyName)
        {
            var group = derived!; // Safe: only called when the grouped statement is derived.
            if (!group.Keys.TryGetValue(keyName, out var alias))
            {
                var index = 0;
                while (index < grouping!.Keys.Count && !string.Equals(grouping.Keys[index], keyName, StringComparison.Ordinal))
                    index++;
                if (index == grouping.Keys.Count)
                    throw new ArgumentException(keyName, nameof(keyName));
                var rows = primary with { Grouping = null };
                var sql = grouping.KeyExpressions is { } exprs && index < exprs.Count && exprs[index] is { } expr ? RenderValue(expr, rows) : Distinguished(Column(keyName, rows), rows);
                alias = "__k" + group.Keys.Count;
                group.Keys[keyName] = alias;
                group.Items.Add((alias, sql));
            }
            return dialect.QuoteIdentifier(alias);
        }

        // The column of the derived table that holds the input of an aggregate (its column, or its value expression), shared by the aggregates of one input.
        private string DerivedValue(SpoGroupOutput output)
        {
            var group = derived!; // Safe: only called when the grouped statement is derived.
            var id = output.Column ?? throw new ArgumentException(output.Name, nameof(output));
            if (!group.Values.TryGetValue(id, out var alias))
            {
                var rows = primary with { Grouping = null };
                var sql = output.Expression is { } expr ? RenderValue(expr, rows)
                    : Distinguished(GroupSchema.Source(primary.Table, output.Column, output.Function, existingColumns: existingColumns), rows);
                alias = "__v" + group.Values.Count;
                group.Values[id] = alias;
                group.Items.Add((alias, sql));
            }
            return dialect.QuoteIdentifier(alias);
        }

        // The name a grouped scope knows a key by: a column of a reference path is named by its dotted path, its own name is only the leaf.
        private string KeyName(SchemaColumn column)
        {
            if (pathAliases.ContainsKey(column))
                foreach (var (name, known) in pathColumns)
                    if (ReferenceEquals(known, column))
                        return name;
            return column.Name;
        }

        // The alias of the join of the path at index in the references: the query's alias with r and the number behind it.
        private string PathAlias(int index) => $"{primary.Alias}_r{index + 1}";

        private SchemaColumn? PathColumn(string name, Scope scope)
        {
            if (references is null || !ReferenceEquals(scope.Table, primary.Table) || scope.Alias != primary.Alias || name.LastIndexOf('.') <= 0)
                return null;
            if (pathColumns.TryGetValue(name, out var known))
                return known;
            ValidateReferences();
            var path = name[..name.LastIndexOf('.')];
            var index = IndexOfPath(path);
            var column = PathColumnOf(references, name, existingColumns)!; // Safe: a dotted name and references; an unknown path or column throws there.
            pathColumns[name] = column;
            pathAliases[column] = PathAlias(index);
            return column;
        }

        private int IndexOfPath(string path)
        {
            for (var i = 0; i < references!.Count; i++) // Safe: only called with references.
                if (string.Equals(references[i].Path, path, StringComparison.Ordinal))
                    return i;
            throw new ArgumentException(path, nameof(path));
        }

        private bool referencesValid;

        // The joins of reference paths need the query's alias, distinct paths, each parent listed before its child, and plain tables.
        private void ValidateReferences()
        {
            if (referencesValid || references is null)
                return;
            if (primary.Alias is null)
                throw new ArgumentException(nameof(SpoQuery.Alias), nameof(references));
            for (var i = 0; i < references.Count; i++)
            {
                var join = references[i];
                if (join.HierarchyTarget is null)
                    _ = Plain(join.Table);
                if (join.Parent is { } parent && IndexOfPath(parent) >= i)
                    throw new ArgumentException(join.Path, nameof(references));
                for (var j = 0; j < i; j++)
                    if (string.Equals(references[j].Path, join.Path, StringComparison.Ordinal))
                        throw new ArgumentException(join.Path, nameof(references));
                if (!join.Table.Columns.Any(c => string.Equals(c.Name, join.Column, StringComparison.Ordinal)))
                    throw new ArgumentException(join.Column, nameof(references));
            }
            referencesValid = true;
        }

        // Every join of the query's reference paths: LEFT JOIN, on the parent's column, with the joined side's own conditions in ON.
        private string ReferenceJoins()
        {
            if (references is null || references.Count == 0)
                return string.Empty;
            ValidateReferences();
            var sql = new StringBuilder();
            for (var i = 0; i < references.Count; i++)
            {
                var join = references[i];
                // Card P1.F18.10: a join the row scope did not build carries no tenant, company or read filter: never rendered.
                if (!join.Scoped)
                    throw new ObjectSpace.SpoObjectSpaceException(ObjectSpace.SpoObjectSpaceException.UnscopedStatement, Resources.CoreMessages.UnscopedStatement(join.Table.Name));
                var alias = PathAlias(i);
                // The join columns are row columns, also in a grouped query (whose scope knows only keys and aggregates).
                var rows = primary with { Grouping = null };
                var left = join.Parent is null
                    ? Reference(Column(join.ParentColumn, rows), rows)
                    : Reference(Column(join.Parent + "." + join.ParentColumn, rows), rows);
                var on = new List<string> { left + " = " + dialect.QualifiedColumn(alias, join.Column) };
                // Card P1.F18.10: a join across tenants (the read-only system ObjectSpace) matches the target of the same tenant only, as the
                // hierarchy joins do: keys repeat across tenants, so the key alone could pick another tenant's row.
                if (join.On is SpoScopePredicate { AllTenants: true } or SpoAndPredicate { Left: SpoScopePredicate { AllTenants: true } })
                {
                    var parentTable = join.Parent is null ? rows.Table : references[IndexOfPath(join.Parent)].Table;
                    var parentAlias = join.Parent is null ? rows.Alias! : PathAlias(IndexOfPath(join.Parent));
                    if (join.Table.TenantColumn is { } own && parentTable.TenantColumn is { } theirs)
                        on.Add(dialect.QualifiedColumn(parentAlias, theirs) + " = " + dialect.QualifiedColumn(alias, own));
                }
                var source = join.Table.Shape is null
                    ? AliasedTable(join.Table.Name, alias)
                    : HierarchyReferenceSource(join, alias);
                if (join.Table.Shape is null)
                    on.AddRange(Filter(join.On, new Scope(join.Table, alias)));
                sql.Append(" LEFT JOIN ").Append(source).Append(" ON ").Append(string.Join(" AND ", on));
            }
            return sql.ToString();
        }

        // A joined hierarchy is one nullable source. Its required levels and restrictions must stay inside the outer LEFT JOIN.
        private string HierarchyReferenceSource(SpoReferenceJoin join, string alias)
        {
            var target = join.HierarchyTarget ?? throw new ArgumentException(join.Path, nameof(join));
            var shape = join.Table.Shape ?? throw new ArgumentException(join.Path, nameof(join));
            var scope = new Scope(join.Table, alias + "_h", Used: new bool[shape.Levels.Count]);
            var names = target.Columns.Select(c => c.Name);
            if (join.Table.TenantColumn is { } tenant)
                names = names.Append(tenant);
            var columns = string.Join(", ", names.Select(name =>
                Reference(Column(name, scope), scope) + " AS " + dialect.QuoteIdentifier(name)));
            var filters = Filter(join.On, scope);
            var where = filters.Count == 0 ? string.Empty : " WHERE " + string.Join(" AND ", filters);
            return $"(SELECT {columns} FROM {JoinedSource(scope)}{where}) AS {dialect.QuoteIdentifier(alias)}";
        }

        /// <summary>The values of the parameters added so far, in marker order.</summary>
        public object[] Values() => [.. parameters];

        // Card P1.F18.10: a statement with more parameters than the provider's command can carry (several path joins repeat the tenant, the active
        // companies and the filters' key lists) is refused here, typed, before it is sent: never a driver exception that may quote values.
        // A statement that only the padding made too long is not an error: the entry point renders it again without padding (card P1.F6.7).
        public SqlStatement Finish(string text) => parameters.Count > dialect.MaxParameters
            ? throw (padded ? new PaddingOverflowException()
                : longList && JsonLists == false ? new ListOverflowException()
                : Frelis.SPO.Core.Query.SpoQueryNotSupportedException.ForTooManyParameters(dialect.MaxParameters))
            : new(text, parameters, parameterFields);

        /// <summary>A sub-select on another table of the same statement: the rows of <paramref name="other"/> that fulfil <paramref name="where"/>.</summary>
        public string Matching(SchemaTable other, SpoPredicate where) =>
            $"SELECT 1 FROM {QuoteTable(Plain(other).Name)} WHERE {string.Join(" AND ", Filter(where, new Scope(other, null, null)))}";

        // A sub-select names one table; a read joined across a hierarchy's tables is not one (card P1.F2b.6), so it is refused, never rendered half.
        private static SchemaTable Plain(SchemaTable table) =>
            table.Shape is null ? table : throw new ArgumentException(nameof(SchemaTable.Shape), nameof(table));

        /// <summary>The column as a SELECT, WHERE or ORDER BY operand: qualified with the alias when the query has one.</summary>
        public string Reference(SchemaColumn column) => Reference(column, primary);

        private string Reference(SchemaColumn column, Scope scope) =>
            derived is not null && scope.Grouping is not null && grouping!.Keys.Contains(KeyName(column), StringComparer.Ordinal)
                ? DerivedKey(KeyName(column))
            : pathAliases.TryGetValue(column, out var pathAlias) ? dialect.QualifiedColumn(pathAlias, column.Name)
            : TryGroupKeyExpression(column.Name, scope) is { } keyExpr ? RenderValue(keyExpr, scope with { Grouping = null })
            : scope.Grouping is not null && GroupSchema.IsAggregate(column.Name) ? Aggregate(GroupSchema.Parse(scope.Table, column.Name), 0, scope)
            : scope.Table.Shape is { } shape ? dialect.QualifiedColumn(LevelAlias(scope.Alias, Use(scope, shape, column)), column.Name)
            : scope.Alias is null ? dialect.QuoteIdentifier(column.Name) : dialect.QualifiedColumn(scope.Alias, column.Name);

        private static SpoValueExpression? TryGroupKeyExpression(string name, Scope scope)
        {
            if (scope.Grouping?.KeyExpressions is not { } exprs)
                return null;
            for (var i = 0; i < scope.Grouping.Keys.Count && i < exprs.Count; i++)
                if (string.Equals(scope.Grouping.Keys[i], name, StringComparison.Ordinal))
                    return exprs[i];
            return null;
        }

        // Card P1.F2b.6: the levels of the primary table's read shape that a part of the statement named so far; Source joins only these.
        private bool[]? usedLevels;

        // The level of a column of a read shape, noted as used. A column object of the shape's own list is found by reference (names may
        // repeat across descendants' tables); any other, such as a key column of the class's view, by its name, root first.
        private int Use(Scope scope, SchemaReadShape shape, SchemaColumn column)
        {
            var columns = scope.Table.Columns;
            var at = -1;
            for (var i = 0; i < columns.Count && at < 0; i++)
                if (ReferenceEquals(columns[i], column))
                    at = i;
            for (var i = 0; i < columns.Count && at < 0; i++)
                if (string.Equals(columns[i].Name, column.Name, StringComparison.Ordinal))
                    at = i;
            if (at < 0)
                throw new ArgumentException(column.Name, nameof(column));
            var level = shape.LevelOfColumn[at];
            if (scope.Used is { } used)
                used[level] = true;
            else if (ReferenceEquals(scope.Table, primary.Table))
                (usedLevels ??= new bool[shape.Levels.Count])[level] = true;
            return level;
        }

        /// <summary>The alias of one table of a read shape: the query's alias (or <c>h</c>) for the root, with the level's number behind it for the others.</summary>
        public static string LevelAlias(string? alias, int level) => level == 0 ? alias ?? "h" : $"{alias ?? "h"}_{level}";

        /// <summary>
        /// The FROM source of the primary table: the table itself, or for a read shape (card P1.F2b.6) the root joined with each level the
        /// statement named, on the key; the levels of the class's chain by INNER JOIN, those of its descendants by LEFT JOIN. Call it after
        /// every other part of the statement is rendered, so the used levels are known. <paramref name="hint"/> follows the root table.
        /// </summary>
        public string Source(string hint = "")
        {
            var table = primary.Table;
            // The joins of reference paths go first: their ON names columns of the primary table, which marks the levels it needs.
            var joins = ReferenceJoins();
            if (table.Shape is null)
                return (primary.Alias is null ? QuoteTable(table.Name) : AliasedTable(table.Name, primary.Alias)) + hint + joins;
            return JoinedSource(primary with { Used = usedLevels }, hint) + joins;
        }

        // The root of a read shape joined with the levels the scope's parts named, on the key.
        private string JoinedSource(Scope scope, string hint = "")
        {
            var (table, used) = (scope.Table, scope.Used);
            var shape = table.Shape!; // Safe: only called for a scope over a read shape.
            var root = LevelAlias(scope.Alias, 0);
            // The key of a hierarchy's tables is the Id (D-84), led by the tenant column in tenant mode (card P1.F2b.10); every table has the same key.
            var key = table.PrimaryKey;
            var sql = new StringBuilder(AliasedTable(shape.Levels[0].Table.Name, root)).Append(hint);
            for (var level = 1; level < shape.Levels.Count; level++)
            {
                if (used is null || !used[level])
                    continue;
                var (other, alias) = (shape.Levels[level].Table, LevelAlias(scope.Alias, level));
                if (other.PrimaryKey.Count != key.Count)
                    throw new ArgumentException(other.Name, nameof(scope));
                sql.Append(shape.Levels[level].Required ? " INNER JOIN " : " LEFT JOIN ").Append(AliasedTable(other.Name, alias)).Append(" ON ");
                for (var k = 0; k < key.Count; k++)
                    sql.Append(k == 0 ? string.Empty : " AND ").Append(dialect.QualifiedColumn(alias, other.PrimaryKey[k])).Append(" = ").Append(dialect.QualifiedColumn(root, key[k]));
            }
            return sql.ToString();
        }

        // The SQL of one part of a group output; an aggregate's column was matched against the table by GroupSchema.
        private string Aggregate(SpoGroupOutput output, int part, Scope scope, bool selected = false)
        {
            if (output.Function == SpoGroupFunction.Count)
                return dialect.CountExpression("*");
            SchemaColumn source;
            string reference;
            if (output.Expression is { } expr)
            {
                source = SchemaOfExpression(scope.Table, expr, existingColumns);
                reference = derived is not null ? DerivedValue(output) : RenderValue(expr, scope with { Grouping = null });
            }
            else
            {
                source = GroupSchema.Source(scope.Table, output.Column, output.Function, existingColumns: existingColumns);
                reference = derived is not null ? DerivedValue(output) : Distinguished(source, scope with { Grouping = null });
                if (source.IsLockCounter)
                {
                    reference = $"COALESCE({reference}, 0)";
                    source = CounterValue(source.Name);
                }
            }
            return output.Function switch
            {
                SpoGroupFunction.Sum => GroupSum(reference, source),
                SpoGroupFunction.Min => $"MIN({reference})",
                SpoGroupFunction.Max => $"MAX({reference})",
                // A decimal average is its SUM and its COUNT, divided as decimal by the caller (D-67).
                _ when source.StorageType == SpoStorageType.Decimal => part == 0 ? dialect.SumExpression(reference, source) : dialect.CountExpression(reference),
                // Where NaN reads as NULL, the selected average of values that have none is marked; HAVING and ORDER BY keep the NULL (#557).
                _ when selected && dialect.NaNIsNull && source.StorageType == SpoStorageType.Double =>
                    $"COALESCE(AVG({reference}), CASE WHEN COUNT({reference}) > 0 THEN 'NaN' END)",
                _ => $"AVG({dialect.AverageArgument(reference, source)})",
            };
        }

        // A sum of nothing is zero, as in LINQ, in HAVING and ORDER BY as in the selected value (#557). Where NaN reads as NULL, only a
        // sum without values becomes zero.
        private string GroupSum(string reference, SchemaColumn source) =>
            dialect.NaNIsNull && source.StorageType == SpoStorageType.Double
                ? $"COALESCE({dialect.SumExpression(reference, source)}, CASE WHEN COUNT({reference}) = 0 THEN 0.0 END)"
                : $"COALESCE({dialect.SumExpression(reference, source)}, 0)";

        /// <summary>The select list of a grouped query: each output's parts, in the order <see cref="GroupSchema.Columns"/> reads them.</summary>
        public IEnumerable<string> GroupSelectList(SpoQuery query)
        {
            _ = GroupSchema.Columns(query); // validates keys and outputs against the table
            foreach (var output in query.Grouping!.Outputs)
            {
                if (output.Function == SpoGroupFunction.Key)
                {
                    if (derived is not null)
                        yield return DerivedKey(output.Column!);
                    else if (output.Expression is { } expr)
                        yield return RenderValue(expr, primary with { Grouping = null });
                    else
                        yield return Distinguished(Column(output.Column!, primary), primary);
                }
                else
                    for (var part = 0; part < GroupSchema.Parts(query.Table, output).Count; part++)
                        yield return Aggregate(output, part, primary, selected: true);
            }
        }

        /// <summary>The select list of a query: its columns, then those of its joined query, each qualified by its own alias.</summary>
        public IEnumerable<string> SelectList(SpoQuery query)
        {
            if (query.Grouping is not null)
                return GroupSelectList(query);
            IEnumerable<string> own;
            if (query.Columns is not null && query.SelectExpressions is { } exprs)
            {
                var list = new string[query.Columns.Count];
                for (var i = 0; i < query.Columns.Count; i++)
                {
                    if (i < exprs.Count && exprs[i] is { } expr)
                    {
                        list[i] = expr is SpoColumnValueExpression field && Column(field.Column, primary) is { ExistingStorage: not null } bound
                            ? Selected(query, bound) : RenderValue(expr, primary);
                    }
                    else
                    {
                        var col = Column(query.Columns[i], primary);
                        list[i] = Withheld(query.Withheld, col) ? "NULL" : Selected(query, col);
                    }
                }
                own = list;
            }
            else
            {
                // Named columns go through Column, so a column of a reference path (card P1.F18.2) reads its join.
                var ownColumns = query.Columns is null ? SelectedColumns(query with { Join = null }) : [.. query.Columns.Select(name => Column(name, primary))];
                own = ownColumns.Select(c => Withheld(query.Withheld, c) ? "NULL" : Selected(query, c));
            }
            if (query.Join is null)
                return own;
            foreach (var join in Joins(query))
            {
                var inner = JoinScope(join);
                var innerWithheld = join.Inner.Withheld;
                own = own.Concat(SelectedColumns(join.Inner with { Join = null }).Select(c => Withheld(innerWithheld, c) ? "NULL" : Reference(c, inner)).ToList());
            }
            return own;
        }

        private static Scope JoinScope(SpoJoin join) => new(join.Inner.Table, join.Inner.Alias);

        // A join needs aliases that all differ, each side is a plain filtered table, and a join's outer column is on the query's table or an
        // earlier join's (card P1.F18.29).
        private static void ValidateJoin(SpoQuery query)
        {
            if (query.Alias is null || (query.MoreJoins is { Count: > 0 } && query.Join is null))
                throw new ArgumentException(nameof(SpoQuery.Join), nameof(query));
            var aliases = new List<string> { query.Alias };
            foreach (var join in Joins(query))
            {
                if (join.Inner.Alias is null || aliases.Contains(join.Inner.Alias, StringComparer.Ordinal)
                    || (join.OuterAlias is not null && !aliases.Contains(join.OuterAlias, StringComparer.Ordinal))
                    || join.Inner.Join is not null || join.Inner.MoreJoins is not null || join.Inner.Skip is not null || join.Inner.Take is not null)
                    throw new ArgumentException(nameof(SpoQuery.Join), nameof(query));
                aliases.Add(join.Inner.Alias);
            }
        }

        // The scope of the side a join's outer column belongs to: the query's table, or an earlier join's (card P1.F18.29).
        private Scope OuterScope(SpoQuery query, SpoJoin join)
        {
            if (join.OuterAlias is null || string.Equals(join.OuterAlias, primary.Alias, StringComparison.Ordinal))
                return primary with { Grouping = null };
            return JoinScope(Joins(query).First(j => string.Equals(j.Inner.Alias, join.OuterAlias, StringComparison.Ordinal)));
        }

        public string BulkDelete(SpoPredicate? where, IReadOnlyList<string>? returning = null)
        {
            var (before, after) = Returning(returning, deleted: true);
            return $"DELETE FROM {dialect.QuoteTable(primary.Table.Name)}{before}{WhereOf(where)}{after}";
        }

        // Card P1.F22.3: the columns of the rows a statement changes, named by the dialect before the WHERE (OUTPUT) or behind the statement (RETURNING).
        private (string Before, string After) Returning(IReadOnlyList<string>? columns, bool deleted)
        {
            if (columns is not { Count: > 0 })
                return (string.Empty, string.Empty);
            var clause = dialect.BulkReturning([.. columns.Select(c => dialect.QuoteIdentifier(Column(c).Name))], deleted);
            return dialect.BulkReturningBeforeWhere ? (clause, string.Empty) : (string.Empty, clause);
        }

        public string BulkUpdate(IReadOnlyList<BulkAssignment> sets, SpoPredicate? where, IReadOnlyList<string>? returning = null)
        {
            // The assignments come first: their parameters precede the filter's, as the text does.
            var assignments = string.Join(", ", sets.Select(a =>
            {
                var column = Column(a.Column);
                var steps = new List<string>();
                var value = BulkOperand(a.Value, column, steps);
                if (steps.Count > 0)
                    value = dialect.CheckedBulkValue(value, steps, column.StorageType);
                return $"{dialect.QuoteIdentifier(column.Name)} = {value}";
            }));
            var (before, after) = Returning(returning, deleted: false);
            return $"UPDATE {dialect.QuoteTable(primary.Table.Name)} SET {assignments}{before}{WhereOf(where)}{after}";
        }

        private string WhereOf(SpoPredicate? where)
        {
            var parts = Filter(where, primary);
            return parts.Count == 0 ? string.Empty : " WHERE " + string.Join(" AND ", parts);
        }

        // A constant is converted for the column that is set, also inside arithmetic: its type is the column's. The arithmetic of the
        // application is collected, innermost first, for the dialect's range check; a parameter named there again is the same one.
        private string BulkOperand(BulkValue value, SchemaColumn target, List<string> steps) => value switch
        {
            BulkConstant { Value: null } => "NULL",
            BulkConstant c => AddParameter(toStored(target, c.Value, primary.Table.Name), target),
            BulkColumn c => dialect.QuoteIdentifier(Column(c.Column).Name),
            BulkBinary b => BulkStep(b, target, steps),
            BulkCoalesce c => $"COALESCE({BulkOperand(c.Left, target, steps)}, {CheckedOperand(c.Right, target)})",
            _ => throw new ArgumentException(value.GetType().Name, nameof(value)),
        };

        // The right side of ?? counts only where the left one is NULL, so its arithmetic is checked inside it.
        private string CheckedOperand(BulkValue value, SchemaColumn target)
        {
            var steps = new List<string>();
            var text = BulkOperand(value, target, steps);
            return steps.Count > 0 ? dialect.CheckedBulkValue(text, steps, target.StorageType) : text;
        }

        private string BulkStep(BulkBinary step, SchemaColumn target, List<string> steps)
        {
            var text = $"({BulkOperand(step.Left, target, steps)} {step.Operator} {BulkOperand(step.Right, target, steps)})";
            if (step.RangeChecked)
                steps.Add(text);
            return text;
        }

        /// <summary>Renders a <see cref="SpoValueExpression"/> on the primary scope (card P1.F5e.2b).</summary>
        // D-135: a legacy delete marker is compared and ordered as what its property is, the bool "it has a value", written as the 0 or 1
        // its integer column type gives a constant. The plain null test the framework's own filters use is a null-check predicate and
        // does not come here. A legacy lock counter is the long its property is, with NULL as 0.
        private (string Sql, SchemaColumn Column) Operand(SchemaColumn column, Scope scope) => column switch
        {
            { IsDeleteMarker: true } => ($"(CASE WHEN {Reference(column, scope)} IS NULL THEN 0 ELSE 1 END)", ParameterField.Copy(MarkerValue(column.Name), column)),
            { IsLockCounter: true } => ($"COALESCE({Reference(column, scope)}, 0)", ParameterField.Copy(CounterValue(column.Name), column)),
            _ => (dialect.ComparableColumn(Reference(column, scope), column), column),
        };

        public string RenderValue(SpoValueExpression expr) => RenderValue(expr, primary, null);

        // The column where equal values must be one value (a group key, a distinct row, the smallest of a group): an existing column can hold
        // several spellings of the same value, such as a time with a space or with a T.
        private string Distinguished(SchemaColumn column, Scope scope) => dialect.ComparableColumn(Reference(column, scope), column);

        private string Selected(SpoQuery query, SchemaColumn column) => query.Distinct ? Distinguished(column, primary) : Reference(column, primary);

        // The overflow tests of the integer arithmetic being rendered (#557). Set only between an operation and its own operands: anything
        // else between two operations (a coalesce, a condition, a function, a sub-select) checks its own, where it is evaluated.
        private List<string>? overflowTests;

        // The operands of a calculation whose result alone is tested (RootLeaves); set only inside it.
        private List<string>? overflowLeaves;

        // Set only inside a double calculation whose result alone is tested for NaN (NeverNullDoubles).
        private bool nanRoot;

        // +, - and * and negation carry a NULL to their result, so where no operand can be NULL the result alone shows a NaN. A division
        // gives NULL for a zero divisor, so it is tested step by step.
        private bool NeverNullDoubles(SpoValueExpression expr, Scope scope) => expr switch
        {
            SpoArithmeticValueExpression { Operator: SpoArithmeticOperator.Add or SpoArithmeticOperator.Subtract or SpoArithmeticOperator.Multiply,
                StorageType: SpoStorageType.Double } a => NeverNullDoubles(a.Left, scope) && NeverNullDoubles(a.Right, scope),
            SpoNegateValueExpression { StorageType: SpoStorageType.Double } n => NeverNullDoubles(n.Operand, scope),
            SpoConstantValueExpression { Value: not null } => true,
            SpoColumnValueExpression c => NeverNull(Column(c.Column, scope), scope),
            _ => false,
        };

        private bool ChecksNaN(SpoValueExpression expr) => !Literals && dialect.NaNIsNull && expr.StorageType == SpoStorageType.Double;

        // A REAL stays REAL through +, - and * and negation, so where no operand can be NULL (REAL * NULL is NULL) the result alone shows
        // that a step left 64 bits. With more operands than this (each at most 10^19, times 10^18 where a decimal is rescaled) a product could
        // pass the largest double and become NULL again.
        private const int MaxRootLeaves = 8;

        // How many operands a calculation has if testing its result is enough, else more than MaxRootLeaves.
        private int RootLeaves(SpoValueExpression expr, Scope scope) => expr switch
        {
            SpoArithmeticValueExpression { Operator: SpoArithmeticOperator.Add or SpoArithmeticOperator.Subtract or SpoArithmeticOperator.Multiply } a
                when ChecksOverflow(a, scope) => Math.Min(MaxRootLeaves + 1, RootLeaves(a.Left, scope) + RootLeaves(a.Right, scope)),
            SpoNegateValueExpression n when ChecksOverflow(n, scope) => RootLeaves(n.Operand, scope),
            // A decimal beside a scaled column is converted to a scaled integer before the statement runs.
            SpoConstantValueExpression { Value: not null } c when ChecksOverflow(c.StorageType) || c.StorageType == SpoStorageType.Decimal => 1,
            SpoColumnValueExpression c when NeverNull(Column(c.Column, scope), scope) => 1,
            _ => MaxRootLeaves + 1,
        };

        // Judged by the column as it is rendered: of the query's own table, not through a reference path or an optional level of a hierarchy.
        private bool NeverNull(SchemaColumn column, Scope scope)
        {
            if (column is not { IsNullable: false, IsDeleteMarker: false, IsLockCounter: false, ExistingStorage: null } || !(ChecksOverflow(column.StorageType)
                    || column.StorageType == SpoStorageType.Double
                    || (column.StorageType == SpoStorageType.Decimal && column.IsScaledInteger))
                || scope.Grouping is not null || !ReferenceEquals(scope.Table, primary.Table) || scope.Alias != primary.Alias || pathAliases.ContainsKey(column))
                return false;
            if (scope.Table.Shape is not { } shape)
                return true;
            for (var i = 0; i < scope.Table.Columns.Count; i++)
                if (ReferenceEquals(scope.Table.Columns[i], column))
                    return shape.Levels[shape.LevelOfColumn[i]].Required;
            return false;
        }

        private string CheckedRoot(string result, List<string> leaves) =>
            dialect.OverflowTest(result, [.. leaves.Distinct(StringComparer.Ordinal)]) is { } test ? dialect.CheckedValue(result, [test]) : result;

        private bool ChecksOverflow(SpoStorageType type) => !Literals && type is SpoStorageType.Int32 or SpoStorageType.Int64;

        // Integers, and decimals computed as scaled integers, which SQLite computes in the same 64 bits.
        private bool ChecksOverflow(SpoValueExpression expr, Scope scope) =>
            ChecksOverflow(expr.StorageType)
            || (!Literals && expr.StorageType == SpoStorageType.Decimal
                && SchemaOfExpression(scope.Table, expr, existingColumns).IsScaledInteger);

        // A remainder is smaller than its divisor, and only the smallest number divided by -1 does not fit.
        private static bool CanLeaveRange(SpoArithmeticValueExpression a) => a.Operator switch
        {
            SpoArithmeticOperator.Remainder => false,
            SpoArithmeticOperator.Divide => a.Right is not SpoConstantValueExpression { Value: int and not -1 or long and not -1L },
            _ => true,
        };

        private string RenderOperand(SpoValueExpression expr, Scope scope, SchemaColumn? hint, List<string>? tests, List<string>? leaves)
        {
            overflowTests = tests;
            overflowLeaves = leaves;
            return RenderValue(expr, scope, hint);
        }

        // Adds the test of one operation; the outermost one wraps the whole calculation, so the text never nests a check in a check.
        private string Checked(string step, IReadOnlyList<string> operands, List<string> tests, bool outermost, bool canLeaveRange)
        {
            if (canLeaveRange && dialect.OverflowTest(step, operands) is { } test)
                tests.Add(test);
            return outermost && tests.Count > 0 ? dialect.CheckedValue(step, tests) : step;
        }

        private string RenderValue(SpoValueExpression expr, Scope scope, SchemaColumn? hint = null, SchemaColumn? source = null)
        {
            var collecting = overflowTests;
            var rooted = overflowLeaves;
            var inNanRoot = nanRoot;
            (overflowTests, overflowLeaves, nanRoot) = (null, null, false);
            switch (expr)
            {
                case SpoColumnValueExpression c:
                {
                    var reference = Operand(Column(c.Column, scope), scope).Sql;
                    rooted?.Add(reference);
                    return reference;
                }
                case SpoConstantValueExpression { Value: null }:
                    return "NULL";
                case SpoConstantValueExpression c:
                {
                    var target = hint is not null && hint.StorageType == c.StorageType
                        ? hint
                        : new SchemaColumn("__c", c.StorageType, IsNullable: false);
                    var constant = AddParameter(QueryValue(toStored, target, c.Value, scope.Table.Name), source);
                    rooted?.Add(constant);
                    return constant;
                }
                case RegisteredQueryFunctionExpression registered:
                    if (Literals)
                        throw SpoQueryNotSupportedException.ForOperator("registered scalar function in a view definition");
                    return "(" + registered.Function.Template.Render(slot => RenderRegisteredOperand(registered.Operands[slot], scope)) + ")";
                case SpoFunctionValueExpression f:
                {
                    var operand = RenderValue(f.Operand, scope);
                    var column = SchemaOfExpression(scope.Table, f.Operand, existingColumns);
                    if (column.ExistingStorage?.Kind == ExistingColumnKind.FixedText && column.StorageType == SpoStorageType.String)
                        operand = $"RTRIM({operand})";
                    var trimCharacters = f.Function == SpoScalarFunction.Trim ? AddParameter(TrimCharacters, source: null) : null;
                    return dialect.ScalarFunction(f.Function, operand, column, trimCharacters);
                }
                case SpoCollectionValueExpression total:
                {
                    var binding = total.Binding ?? throw SpoQueryNotSupportedException.ForOperator(total.Collection);
                    var result = Collection(binding, scope, asValue: true);
                    return total.StorageType == SpoStorageType.Int32 && total.Kind is SpoCollectionKind.Count or SpoCollectionKind.Sum
                        ? $"CAST({result} AS int)" : result;
                }
                case SpoNegateValueExpression n:
                {
                    var checks = ChecksOverflow(n, scope);
                    var leaves = rooted ?? (collecting is null && checks && RootLeaves(n, scope) <= MaxRootLeaves ? [] : null);
                    var tests = leaves is null && checks ? collecting ?? [] : null;
                    (overflowTests, overflowLeaves, nanRoot) = (ChecksNaN(n) ? collecting : tests, leaves, inNanRoot);
                    var negated = RenderValue(n.Operand, scope, hint, source);
                    // -(-32768) does not fit smallint: a narrow mapped integer column is widened before the minus.
                    if (SchemaOfExpression(scope.Table, n.Operand, existingColumns).ExistingStorage?.Kind is ExistingColumnKind.Int16 or ExistingColumnKind.Byte)
                        negated = $"CAST({negated} AS {(n.StorageType == SpoStorageType.Int64 ? "bigint" : "int")})";
                    var negation = dialect.Negate(negated);
                    if (leaves is not null)
                        return rooted is null ? CheckedRoot(negation, leaves) : negation;
                    return tests is null ? negation : Checked(negation, [negated], tests, collecting is null, canLeaveRange: true);
                }
                case SpoArithmeticValueExpression { Operator: SpoArithmeticOperator.Add, StorageType: SpoStorageType.String } concat:
                    return dialect.ConcatText(RenderValue(concat.Left, scope), RenderValue(concat.Right, scope));
                case SpoArithmeticValueExpression a:
                {
                    var ls = SchemaOfExpression(scope.Table, a.Left, existingColumns);
                    var rs = SchemaOfExpression(scope.Table, a.Right, existingColumns);
                    if (a.CheckStorage && !dialect.SupportsArithmetic(a.Operator, ls, rs))
                        throw SpoQueryNotSupportedException.ForOperator(a.Operator.ToString());
                    var checks = ChecksOverflow(a, scope);
                    var leaves = rooted ?? (collecting is null && checks && RootLeaves(a, scope) <= MaxRootLeaves ? [] : null);
                    var tests = leaves is null && checks ? collecting ?? [] : null;
                    if (ChecksNaN(a))
                        return RenderDoubleStep(a, scope, ls, rs, collecting, inNanRoot);
                    string left, right;
                    if (a.StorageType == SpoStorageType.Decimal && (ls.IsScaledInteger || rs.IsScaledInteger))
                    {
                        if (a.Operator is SpoArithmeticOperator.Add or SpoArithmeticOperator.Subtract)
                        {
                            var scale = Math.Max(ls.StorageType == SpoStorageType.Decimal ? (ls.Scale ?? 0) : 0,
                                rs.StorageType == SpoStorageType.Decimal ? (rs.Scale ?? 0) : 0);
                            var decHint = new SchemaColumn("__v", SpoStorageType.Decimal, IsNullable: false) { Precision = 18, Scale = scale, DecimalFormat = SpoDecimalFormat.ScaledInteger };
                            (overflowTests, overflowLeaves) = (tests, leaves);
                            left = RenderValueScaled(a.Left, ls, scope, decHint);
                            (overflowTests, overflowLeaves) = (tests, leaves);
                            right = RenderValueScaled(a.Right, rs, scope, decHint);
                        }
                        else
                        {
                            // Multiply: each decimal operand keeps its own scale; integer operands stay unscaled.
                            var lHint = ls.StorageType == SpoStorageType.Decimal ? ls with { DecimalFormat = SpoDecimalFormat.ScaledInteger, Precision = 18 } : ls;
                            var rHint = rs.StorageType == SpoStorageType.Decimal ? rs with { DecimalFormat = SpoDecimalFormat.ScaledInteger, Precision = 18 } : rs;
                            left = RenderOperand(a.Left, scope, lHint, tests, leaves);
                            right = RenderOperand(a.Right, scope, rHint, tests, leaves);
                        }
                    }
                    else
                    {
                        left = RenderOperand(a.Left, scope, ls, tests, leaves);
                        right = RenderOperand(a.Right, scope, rs, tests, leaves);
                    }
                    var step = dialect.Arithmetic(a.Operator, left, right);
                    if (leaves is not null)
                        return rooted is null ? CheckedRoot(step, leaves) : step;
                    return tests is null ? step : Checked(step, [left, right], tests, collecting is null, CanLeaveRange(a));
                }
                case SpoConditionalValueExpression cond:
                {
                    var testSql = Predicate(cond.Condition, scope);
                    var ts = SchemaOfExpression(scope.Table, cond.WhenTrue, existingColumns);
                    var fs = SchemaOfExpression(scope.Table, cond.WhenFalse, existingColumns);
                    var branchHint = hint ?? SharedHint(ts, fs);
                    var tSql = RenderValueScaled(cond.WhenTrue, ts, scope, branchHint);
                    var fSql = RenderValueScaled(cond.WhenFalse, fs, scope, branchHint);
                    return dialect.Conditional(testSql, tSql, fSql);
                }
                case SpoCoalesceValueExpression coal:
                {
                    var ls = SchemaOfExpression(scope.Table, coal.Left, existingColumns);
                    var rs = SchemaOfExpression(scope.Table, coal.Right, existingColumns);
                    var shared = hint ?? SharedHint(ls, rs);
                    var lSql = RenderValueScaled(coal.Left, ls, scope, shared);
                    var rSql = RenderValueScaled(coal.Right, rs, scope, shared);
                    return dialect.Coalesce(lSql, rSql);
                }
                default:
                    throw new ArgumentException(expr.GetType().Name, nameof(expr));
            }
        }

        // A double calculation that SQLite would answer with NULL for NaN fails the statement instead, through the overflow check (#557).
        private string RenderDoubleStep(SpoArithmeticValueExpression a, Scope scope, SchemaColumn ls, SchemaColumn rs, List<string>? collecting, bool inNanRoot)
        {
            var root = !inNanRoot && NeverNullDoubles(a, scope);
            var tests = inNanRoot || root ? collecting : collecting ?? [];
            nanRoot = inNanRoot || root;
            var left = RenderOperand(a.Left, scope, ls, tests, null);
            nanRoot = inNanRoot || root;
            var right = RenderOperand(a.Right, scope, rs, tests, null);
            var step = dialect.Arithmetic(a.Operator, left, right);
            if (inNanRoot)
                return step;
            if (root)
            {
                var test = dialect.NaNTest(step, [], divide: false)!;
                if (collecting is null)
                    return dialect.CheckedValue(step, [test]);
                collecting.Add(test);
                return step;
            }
            tests!.Add(dialect.NaNTest(step, [left, right], a.Operator == SpoArithmeticOperator.Divide)!);
            return collecting is null ? dialect.CheckedValue(step, tests) : step;
        }

        private string RenderValueScaled(SpoValueExpression expr, SchemaColumn exprSchema, Scope scope, SchemaColumn targetHint, SchemaColumn? source = null)
        {
            var currentScale = exprSchema.StorageType == SpoStorageType.Decimal ? (exprSchema.Scale ?? 0) : 0;
            var targetScale = targetHint.Scale ?? 0;
            // A constant is converted to the target's scale before the statement runs.
            if (expr is SpoConstantValueExpression || !(targetHint.StorageType == SpoStorageType.Decimal && targetHint.IsScaledInteger)
                || targetScale <= currentScale)
                return RenderValue(expr, scope, targetHint, source);

            // The rescaling is a multiplication like any other, so it is checked like one.
            var collecting = overflowTests;
            var rooted = overflowLeaves;
            var leaves = rooted ?? (!Literals && collecting is null && RootLeaves(expr, scope) <= MaxRootLeaves ? [] : null);
            var tests = leaves is null && !Literals ? collecting ?? [] : null;
            (overflowTests, overflowLeaves) = (tests, leaves);
            var sql = RenderValue(expr, scope, targetHint, source);
            var rescaled = dialect.Arithmetic(SpoArithmeticOperator.Multiply, sql, AddParameter(Pow10(targetScale - currentScale), source: null));
            if (leaves is not null)
                return rooted is null ? CheckedRoot(rescaled, leaves) : rescaled;
            return tests is null ? rescaled : Checked(rescaled, [sql], tests, collecting is null, canLeaveRange: true);
        }

        private static SchemaColumn SharedHint(SchemaColumn a, SchemaColumn b)
        {
            if (a.StorageType == SpoStorageType.Decimal && (a.IsScaledInteger || b.IsScaledInteger))
            {
                var scale = Math.Max(a.StorageType == SpoStorageType.Decimal ? (a.Scale ?? 0) : 0,
                    b.StorageType == SpoStorageType.Decimal ? (b.Scale ?? 0) : 0);
                return new SchemaColumn("__v", SpoStorageType.Decimal, IsNullable: a.IsNullable || b.IsNullable) { Precision = 18, Scale = scale, DecimalFormat = SpoDecimalFormat.ScaledInteger };
            }
            return a.Name != "__c" ? a : b;
        }

        private static long Pow10(int n)
        {
            long result = 1;
            for (var i = 0; i < n; i++)
                result *= 10;
            return result;
        }

        private string RenderRegisteredOperand(SpoValueExpression operand, Scope scope)
        {
            if (operand is not SpoConstantValueExpression { Value: null } constant)
                return RenderValue(operand, scope);
            var column = new SchemaColumn("__c", constant.StorageType, IsNullable: true);
            return AddParameter(toStored(column, null, scope.Table.Name), source: null);
        }

        public string AddParameter(object value, SchemaColumn? source) =>
            BindParameter(value, parameterFields is not null ? ParameterField.Of(source) : null);

        public string AddRawParameter(object value, bool loggable) =>
            BindParameter(value, loggable ? ParameterField.LoggableRaw : null);

        private string BindParameter(object value, ParameterField? field)
        {
            // A provider may hand the value over together with its column (SQL Server).
            if (value is double.NaN or IBoundValue { Value: double.NaN } && !dialect.StoresNaN)
                throw SpoQueryNotSupportedException.ForNaN();
            if (Literals)
                return dialect.Literal(Untyped, value);
            parameters.Add(value);
            parameterFields?.Add(field);
            return dialect.ParameterMarker(ParameterBase + parameters.Count - 1);
        }

        // A value of a known column: a parameter, or in a view definition the dialect's literal of the value for that column.
        private string Bind(SchemaColumn column, object value) => Literals ? dialect.Literal(column, value) : AddParameter(value, column);

        // Names a value that has no column of its own (a count, the text of a match) in an error; its type is the value's own.
        private static readonly SchemaColumn Untyped = new("$value", SpoStorageType.String, false);

        /// <summary>Whether constants are written as literals (a view definition has no parameters, card P1.F19.2) instead of parameters.</summary>
        public bool Literals { get; init; }

        /// <summary>The index of the first parameter's marker: the k-th statement of a batch (card P1.F6.10) starts behind the parameters of the ones before it.</summary>
        public int ParameterBase { get; init; }

        // The key values of the keyed statement being rendered, for a sub-select that checks the same row (card P1.F2b.13).
        private IReadOnlyList<(SchemaColumn Column, object Value)>? statementKey;

        public string KeyCondition(IReadOnlyList<(SchemaColumn Column, object Value)> key)
        {
            statementKey = key;
            return string.Join(" AND ", key.Select(k => dialect.KeyEquals(primary.Table.Shape is null ? dialect.QuoteIdentifier(k.Column.Name) : Reference(k.Column, primary),
                AddParameter(k.Value, k.Column), k.Column)));
        }

        /// <summary>The active companies of a keyed statement on a company-owned table (card P1.F10.5a-2), behind the key; empty for any other table.</summary>
        public string CompanyCondition()
        {
            if (primary.Table.CompanyScope is not { } companies)
                return string.Empty;
            var sql = new StringBuilder();
            if (primary.Table.CompanyColumn is { } company)
                sql.Append(" AND ").Append(Companies(company, companies, primary));
            if (primary.Table.JoinedCompanyColumns is { Count: > 0 } joined)
                for (var i = 0; i < joined.Count; i++)
                    sql.Append(" AND ").Append(Companies(joined[i], companies, primary, allowNull: true));
            return sql.ToString();
        }

        /// <summary>The query filter of a keyed statement (card P1.F10.7), behind the key and the companies, in its own parentheses; empty without one.</summary>
        public string FilterCondition() =>
            primary.Table.RowFilter is { } filter ? $" AND ({Predicate(filter, primary)})" : string.Empty;

        // company_id = ANY(@companies) where key lists are arrays, IN (@c1, …) elsewhere; an empty set is false, never IN () (D-88).
        // When allowNull is true (joined company-owned source of a view, card P1.F19.4), NULL from a LEFT JOIN that matched nothing keeps the row.
        private string Companies(string column, IReadOnlyList<Guid> companies, Scope scope, bool allowNull = false)
        {
            if (!allowNull)
                return KeyIn(new SpoKeyInPredicate([column], [.. companies.Select(static c => (IReadOnlyList<object>)[c])]), scope, mayCarry: false);
            var colRef = Reference(Column(column, scope), scope);
            if (companies.Count == 0)
                return $"({colRef} IS NULL)";
            return $"({colRef} IS NULL OR {KeyIn(new SpoKeyInPredicate([column], [.. companies.Select(static c => (IReadOnlyList<object>)[c])]), scope, mayCarry: false)})";
        }

        public string VersionCondition((SchemaColumn Column, object Value)? version)
        {
            if (version is not { } v)
                return string.Empty;
            var column = dialect.QuoteIdentifier(v.Column.Name);
            var parameter = AddParameter(v.Value, v.Column);
            var equals = dialect.KeyEquals(column, parameter, v.Column);
            // D-135: a row the other application inserted may hold NULL, which an expected 0 matches.
            return v.Column.IsLockCounter ? $" AND ({equals} OR ({column} IS NULL AND {parameter} = 0))" : " AND " + equals;
        }

        public string Select(string columns, SpoQuery query, bool ordered)
        {
            // The source is rendered last (card P1.F2b.6: a read shape joins only the levels the other parts named); it has no parameters.
            var sql = new StringBuilder();
            var conditions = new List<string>();
            // The filter on rows runs before the grouping, so it sees every column of the table, not only keys and aggregates.
            conditions.AddRange(Filter(query.Where, primary with { Grouping = null }));
            if (query.Join is not null)
            {
                ValidateJoin(query);
                foreach (var join in Joins(query))
                {
                    var outer = OuterScope(query, join);
                    var inner = JoinScope(join);
                    var left = Reference(Column(join.OuterColumn, outer), outer);
                    var right = Reference(Column(join.InnerColumn, inner), inner);
                    var on = new List<string> { left + " = " + right };
                    // Card P1.F18.29: a join across tenants (the read-only system ObjectSpace) matches a row of the same tenant only, as a
                    // reference path's join does: a key the application chose repeats across tenants.
                    if (join.Inner.Where is SpoScopePredicate { AllTenants: true } or SpoAndPredicate { Left: SpoScopePredicate { AllTenants: true } }
                        && inner.Table.TenantColumn is { } own && outer.Table.TenantColumn is { } theirs)
                        on.Add(Reference(Column(theirs, outer), outer) + " = " + Reference(Column(own, inner), inner));
                    // A left join keeps every outer row: the inner side's scope, soft delete and filters belong to its ON, so a row they hide
                    // reads as NULL and never removes an outer row. An inner join filters the joined rows in WHERE, as before.
                    if (join.Left)
                        on.AddRange(Filter(join.Inner.Where, inner));
                    else
                        conditions.AddRange(Filter(join.Inner.Where, inner));
                    sql.Append(join.Left ? " LEFT JOIN " : " INNER JOIN ").Append(AliasedTable(Plain(inner.Table).Name, inner.Alias!))
                        .Append(" ON ").Append(string.Join(" AND ", on));
                }
            }
            if (conditions.Count > 0)
                sql.Append(" WHERE ").Append(string.Join(" AND ", conditions));
            // The rows are read by the derived table; GROUP BY, HAVING, ORDER BY and paging belong to the statement around it.
            var rowsSql = derived is null ? null : sql.ToString();
            if (rowsSql is not null)
                sql.Clear();
            if (query.Grouping is { } group)
            {
                if (query.Join is not null || (group.Keys.Count == 0 && (group.Outputs.Count == 0 || group.Having is not null)))
                    throw new ArgumentException(nameof(SpoQuery.Grouping), nameof(query));
                RefuseMarkerValues(query.Table, [.. group.Keys, .. (group.KeyExpressions ?? []).OfType<SpoColumnValueExpression>().Select(static e => e.Column)]);
                if (group.Keys.Count > 0)
                {
                    var groupKeys = new string[group.Keys.Count];
                    for (var i = 0; i < group.Keys.Count; i++)
                    {
                        groupKeys[i] = derived is not null ? DerivedKey(group.Keys[i])
                            : group.KeyExpressions is { } exprs && i < exprs.Count && exprs[i] is { } keyExpr
                            ? RenderValue(keyExpr, primary with { Grouping = null })
                            : Distinguished(Column(group.Keys[i], primary), primary);
                    }
                    sql.Append(" GROUP BY ").Append(string.Join(", ", groupKeys));
                }
                if (group.Having is not null)
                    sql.Append(" HAVING ").Append(Predicate(group.Having, primary));
            }
            // Ordering only matters for the result order or for which rows Skip and Take pick. A joined query orders by its own keys after the outer ones.
            var ordering = query.OrderBy.Select(o => (Scope: primary, Ordering: o)).ToList();
            foreach (var joined in Joins(query))
                ordering.AddRange(joined.Inner.OrderBy.Select(o => (Scope: JoinScope(joined), Ordering: o)));
            if (ordered && ordering.Count > 0)
                sql.Append(" ORDER BY ").Append(string.Join(", ", ordering.Select(o =>
                {
                    // A group key ordered by its expression is the key's column of the derived table, not a second rendering.
                    if (o.Ordering.Expression is { } orderExpr && !(derived is not null && o.Ordering.Column is { } keyColumn && GroupKeys(query).Contains(keyColumn, StringComparer.Ordinal)))
                    {
                        var exprScope = o.Scope with { Grouping = null };
                        var exprSql = RenderValue(orderExpr, exprScope);
                        var exprSchema = SchemaOfExpression(o.Scope.Table, orderExpr, existingColumns);
                        return o.Ordering.Collation is { } exprCollation
                            ? dialect.OrderingKey(exprSql, exprSchema, o.Ordering.Descending, exprCollation)
                            : dialect.OrderingKey(exprSql, exprSchema, o.Ordering.Descending);
                    }
                    var col = Column(o.Ordering.Column, o.Scope);
                    // A column of an optional hierarchy level is read through a LEFT JOIN, so it can be NULL whatever its schema says.
                    if (!col.IsNullable && InOptionalLevel(o.Scope, col))
                        col = col with { IsNullable = true };
                    var (reference, operand) = Operand(col, o.Scope);
                    return o.Ordering.Collation is { } collation
                        ? dialect.OrderingKey(reference, operand, o.Ordering.Descending, collation)
                        : dialect.OrderingKey(reference, operand, o.Ordering.Descending);
                })));
            sql.Append(dialect.Paging(query.Skip, query.Take, value => AddParameter(value, source: null), ordered && ordering.Count > 0, () => DefaultOrder(query)));
            if (rowsSql is not null)
            {
                // Rendered last: every part of the statement has named the columns the derived table must hold, and the levels a read shape must join.
                var items = string.Join(", ", derived!.Items.Select(i => i.Sql + " AS " + dialect.QuoteIdentifier(i.Name)));
                return "SELECT " + columns + " FROM " + dialect.DerivedTable("SELECT " + items + " FROM " + Source() + rowsSql) + sql;
            }
            if (query.Distinct && query.Columns is { } distinct)
                RefuseMarkerValues(query.Table, distinct);
            return (query.Distinct && query.Columns is not null ? "SELECT DISTINCT " : "SELECT ") + columns + " FROM " + Source() + sql;
        }

        private static IReadOnlyList<string> GroupKeys(SpoQuery query) => query.Grouping?.Keys ?? [];

        // D-135: grouping or distinct over a marker column would tell deleted rows apart by their marker values, not by the bool, and over a
        // lock counter NULL apart from 0: refused.
        private static void RefuseMarkerValues(SchemaTable table, IReadOnlyList<string> columns)
        {
            foreach (var name in columns)
            {
                var column = table.Columns.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.Ordinal));
                if (column is { IsDeleteMarker: true })
                    throw Query.SpoQueryNotSupportedException.ForColumn(name, "legacy delete marker");
                if (column is { IsLockCounter: true })
                    throw Query.SpoQueryNotSupportedException.ForColumn(name, "legacy lock counter");
            }
        }

        private static bool InOptionalLevel(Scope scope, SchemaColumn column)
        {
            var table = scope.Table.ReadAs ?? scope.Table;
            if (table.Shape is not { } shape)
                return false;
            var index = Keyset.IndexOf(table, column.Name);
            return index >= 0 && !shape.Levels[shape.LevelOfColumn[index]].Required;
        }

        // The order for a dialect that can only page an ordered query: the group keys of a grouped query, otherwise the primary key.
        private string DefaultOrder(SpoQuery query)
        {
            var names = query.Grouping is { } group ? group.Keys : query.Table.PrimaryKey;
            return string.Join(", ", names.Select(name =>
            {
                var column = Column(name, primary);
                return dialect.OrderingKey(Reference(column, primary), column, false);
            }));
        }

        // The WHERE parts of one table reference (D-88, card P1.F10.4). A tenant table needs the row scope as the first conjunct of its
        // filter; it is rendered first, and the rest of the filter stays in its own parentheses, so an OR in it cannot widen the scope.
        // Without the scope the statement is refused: Core's RowScope is the only producer of the condition, on every provider.
        // Card P1.F10.5a-2: a company-owned table needs the company scope next, behind the tenant's, the same way.
        private IReadOnlyList<string> Filter(SpoPredicate? where, Scope scope)
        {
            if (scope.Table.TenantColumn is null && scope.Table.CompanyColumn is null && scope.Table.JoinedCompanyColumns is null)
                return where is null ? [] : [Conjuncts(where, scope, [])];
            var parts = new List<string>(3);
            var rest = where;
            if (scope.Table.TenantColumn is { } tenant)
            {
                var (rowScope, tail) = rest switch
                {
                    SpoScopePredicate p => (p, null),
                    SpoAndPredicate { Left: SpoScopePredicate p } a => (p, a.Right),
                    _ => ((SpoScopePredicate?)null, rest),
                };
                if (rowScope is null || !string.Equals(rowScope.Column, tenant, StringComparison.Ordinal))
                    throw new ObjectSpace.SpoObjectSpaceException(ObjectSpace.SpoObjectSpaceException.UnscopedStatement, Resources.CoreMessages.UnscopedStatement(scope.Table.Name));
                var column = Column(tenant, scope);
                if (!rowScope.AllTenants)
                    parts.Add(dialect.KeyEquals(Reference(column, scope), AddParameter(toStored(column, rowScope.Tenant, scope.Table.Name), column), column));
                rest = tail;
            }
            if (scope.Table.CompanyColumn is { } company)
            {
                var (companyScope, tail) = rest switch
                {
                    SpoCompanyScopePredicate p => (p, null),
                    SpoAndPredicate { Left: SpoCompanyScopePredicate p } a => (p, a.Right),
                    _ => ((SpoCompanyScopePredicate?)null, rest),
                };
                if (companyScope is null || !string.Equals(companyScope.Column, company, StringComparison.Ordinal))
                    throw new ObjectSpace.SpoObjectSpaceException(ObjectSpace.SpoObjectSpaceException.UnscopedStatement, Resources.CoreMessages.UnscopedStatement(scope.Table.Name));
                if (!companyScope.AllCompanies)
                    parts.Add(Companies(company, companyScope.Companies, scope));
                rest = tail;
            }
            if (scope.Table.JoinedCompanyColumns is { Count: > 0 } joinedCompanies)
            {
                for (var i = 0; i < joinedCompanies.Count; i++)
                {
                    var joinedCompany = joinedCompanies[i];
                    var (companyScope, tail) = rest switch
                    {
                        SpoCompanyScopePredicate p => (p, null),
                        SpoAndPredicate { Left: SpoCompanyScopePredicate p } a => (p, a.Right),
                        _ => ((SpoCompanyScopePredicate?)null, rest),
                    };
                    if (companyScope is null || !string.Equals(companyScope.Column, joinedCompany, StringComparison.Ordinal))
                        throw new ObjectSpace.SpoObjectSpaceException(ObjectSpace.SpoObjectSpaceException.UnscopedStatement, Resources.CoreMessages.UnscopedStatement(scope.Table.Name));
                    if (!companyScope.AllCompanies)
                        parts.Add(Companies(joinedCompany, companyScope.Companies, scope, companyScope.AllowNull));
                    rest = tail;
                }
            }
            if (rest is not null)
                parts.Add($"({Conjuncts(rest, scope, parts)})");
            return parts;
        }

        // A condition with a calculation is evaluated only for the rows every other condition lets through: a database evaluates conjuncts in the
        // order it likes, and an overflow or a division by zero on a row the scope or a read filter hides would tell the caller about its values.
        // CASE is the one form whose order every supported database keeps. The other conditions stay conjuncts of their own as well, so they
        // go on using indexes. Of several calculations the last one is asked first: the read filters stand behind the caller's own filter.
        // before: the conditions already rendered for the same rows. The markers are named, so repeating a text adds no parameter.
        private string Conjuncts(SpoPredicate predicate, Scope scope, IReadOnlyList<string> before)
        {
            // A view definition holds no filter of a context, and its text is compared with the database's.
            if (Literals || !Calculations.CanFail(predicate))
                return Predicate(predicate, scope);
            var plain = new List<string>();
            var calculated = new List<string>();
            void Split(SpoPredicate part)
            {
                if (part is SpoAndPredicate and)
                {
                    Split(and.Left);
                    Split(and.Right);
                }
                else
                {
                    (Calculations.CanFail(part) ? calculated : plain).Add(Predicate(part, scope));
                }
            }
            Split(predicate);
            // Nothing decides which rows are read but this one condition. Through a reference path the join's own filters do.
            if (before.Count == 0 && plain.Count == 0 && calculated.Count == 1 && references is not { Count: > 0 })
                return calculated[0];
            // Several calculations are branches of one CASE, not one inside the other: SQL Server nests ten levels at most.
            var guarded = new StringBuilder("CASE");
            for (var i = calculated.Count - 1; i > 0; i--)
                guarded.Append(CultureInfo.InvariantCulture, $" WHEN CASE WHEN {calculated[i]} THEN 1 ELSE 0 END = 0 THEN 0");
            guarded.Append(CultureInfo.InvariantCulture, $" WHEN {calculated[0]} THEN 1 ELSE 0 END");
            if (before.Count + plain.Count > 0)
                guarded.Insert(0, $"CASE WHEN {string.Join(" AND ", [.. before, .. plain])} THEN ").Append(" ELSE 0 END");
            plain.Add($"({guarded} = 1)");
            return string.Join(" AND ", plain);
        }

        private string Predicate(SpoPredicate predicate, Scope scope)
        {
            switch (predicate)
            {
                case SpoConstantPredicate c:
                    return dialect.BooleanLiteral(c.Value);
                case SpoAndPredicate a:
                    return $"({Predicate(a.Left, scope)} AND {Predicate(a.Right, scope)})";
                case SpoOrPredicate o:
                    return $"({Predicate(o.Left, scope)} OR {Predicate(o.Right, scope)})";
                case SpoNotPredicate n:
                    return $"(NOT {Predicate(n.Operand, scope)})";
                case SpoNullCheckPredicate n:
                {
                    // D-135: a legacy lock counter is never null as a value: the null test a list on its nullable column brings
                    // must not hide a NULL row, which counts as 0.
                    var column = Column(n.Column, scope);
                    var tested = column.IsLockCounter ? Operand(column, scope).Sql : Quote(n.Column, scope);
                    return $"({tested} IS {(n.IsNull ? "" : "NOT ")}NULL)";
                }
                case SpoComparisonPredicate c:
                {
                    var tested = Column(c.Column, scope);
                    var (name, column) = Operand(tested, scope);
                    var stored = QueryValue(toStored, column, c.Value, scope.Table.Name);
                    // The framework's own condition on a column that is never NULL, such as "not deleted".
                    if (c.IsFixed && !Literals)
                        return $"({name} = {dialect.Literal(column, stored)})";
                    var p = Bind(column, stored);
                    // A bare column can be found through an index, so its comparison is written in the form the database can seek. Not for
                    // an unknown legacy audit time, whose parameter can be NULL (D-135), and not in a view, whose stored text stays as it is.
                    var bare = !Literals && !column.IsLegacyAuditTime && name == Reference(tested, scope);
                    return c.Operator switch
                    {
                        SpoComparisonOperator.Equal => $"({(bare ? dialect.IndexableEquals(name, p, column) : dialect.NullSafeEquals(name, p, column))})",
                        SpoComparisonOperator.NotEqual => $"({dialect.NullSafeNotEquals(name, p, column)})", // true for NULL, as in C#
                        _ when bare && column.IsNullable => $"({name} IS NOT NULL AND {name} {Sql(c.Operator)} {p})",
                        _ => column.IsNullable
                            ? dialect.TwoValuedComparison(name, Sql(c.Operator), p)
                            : $"({name} {Sql(c.Operator)} {p})",
                    };
                }
                case SpoKeysetComparisonPredicate k:
                {
                    // Card P1.F18.4: the operand ORDER BY sorts by, so the comparison agrees with the order; no null test, no padding test.
                    var (reference, column) = Operand(Column(k.Column, scope), scope);
                    var operand = dialect.OrderingOperand(reference, column, k.Collation);
                    var stored = QueryValue(toStored, column, k.Value, scope.Table.Name);
                    // D-135, card P1.F20.4: a row whose time is unknown reads as default(DateTime), so a cursor that ends on it cannot say
                    // that the column was NULL; comparing with NULL would skip rows, so the page is refused.
                    if (column.IsLegacyAuditTime && stored is DBNull)
                        throw Query.SpoQueryNotSupportedException.ForColumn(k.Column, "unknown legacy audit time in a cursor");
                    var marker = AddParameter(stored, column);
                    return $"({operand} {(k.Operator == SpoComparisonOperator.Equal ? "=" : Sql(k.Operator))} {marker})";
                }
                case SpoRowComparisonPredicate r:
                {
                    if (!dialect.SupportsRowValueComparison || r.Columns.Count < 2 || r.Columns.Count != r.Values.Count || r.Operator is not (SpoComparisonOperator.LessThan or SpoComparisonOperator.GreaterThan))
                        throw new ArgumentException(nameof(SpoRowComparisonPredicate), nameof(predicate));
                    var columns = r.Columns.Select(name => Column(name, scope)).ToList();
                    var names = string.Join(", ", columns.Select(c => Operand(c, scope).Sql));
                    var markers = string.Join(", ", columns.Select((c, i) => AddParameter(QueryValue(toStored, c, r.Values[i], scope.Table.Name), c)));
                    return $"(({names}) {Sql(r.Operator)} ({markers}))";
                }
                case SpoColumnComparisonPredicate c:
                {
                    // Card P1.F18.1: two columns of the same row, two-valued like a comparison with a value (D-46).
                    var (l, left) = Operand(Column(c.Column, scope), scope);
                    var (r, right) = Operand(Column(c.OtherColumn, scope), scope);
                    // A fixed-width text column is read without its padding, so whichever side it is on decides how the two compare.
                    var compared = right.ExistingStorage?.Kind == ExistingColumnKind.FixedText ? right : left;
                    return c.Operator switch
                    {
                        SpoComparisonOperator.Equal => $"({dialect.ColumnEquals(l, r, compared)})",
                        SpoComparisonOperator.NotEqual => $"({dialect.ColumnNotEquals(l, r, compared)})",
                        _ => left.IsNullable || right.IsNullable
                            ? dialect.TwoValuedColumnComparison(l, Sql(c.Operator), r)
                            : $"({l} {Sql(c.Operator)} {r})",
                    };
                }
                case SpoExpressionNullCheckPredicate n:
                {
                    var exprSql = RenderValue(n.Expression, scope);
                    return n.IsNull ? $"({exprSql} IS NULL)" : $"({exprSql} IS NOT NULL)";
                }
                case SpoExpressionComparisonPredicate c:
                {
                    if (c.Left is SpoConstantValueExpression { Value: null } && c.Right is SpoConstantValueExpression { Value: null })
                        return dialect.BooleanLiteral(c.Operator == SpoComparisonOperator.Equal);
                    if (c.Right is SpoConstantValueExpression { Value: null })
                    {
                        var lNull = RenderValue(c.Left, scope);
                        return c.Operator == SpoComparisonOperator.Equal ? $"({lNull} IS NULL)" : $"({lNull} IS NOT NULL)";
                    }
                    if (c.Left is SpoConstantValueExpression { Value: null })
                    {
                        var rNull = RenderValue(c.Right, scope);
                        return c.Operator == SpoComparisonOperator.Equal ? $"({rNull} IS NULL)" : $"({rNull} IS NOT NULL)";
                    }
                    var ls = SchemaOfExpression(scope.Table, c.Left, existingColumns);
                    var rs = SchemaOfExpression(scope.Table, c.Right, existingColumns);
                    var hint = SharedHint(ls, rs);
                    // A storage conversion hint can combine both operands. Provenance for a constant comes from the opposite operand.
                    var l = RenderValueScaled(c.Left, ls, scope, hint, source: rs);
                    var r = RenderValueScaled(c.Right, rs, scope, hint, source: ls);
                    var cmpSchema = hint with { IsNullable = ls.IsNullable || rs.IsNullable };
                    return c.Operator switch
                    {
                        SpoComparisonOperator.Equal => $"({dialect.ColumnEquals(l, r, cmpSchema)})",
                        SpoComparisonOperator.NotEqual => $"({dialect.ColumnNotEquals(l, r, cmpSchema)})",
                        _ => cmpSchema.IsNullable
                            ? dialect.TwoValuedColumnComparison(l, Sql(c.Operator), r)
                            : $"({l} {Sql(c.Operator)} {r})",
                    };
                }
                case SpoKeyInPredicate k:
                    return KeyIn(k, scope);
                case SpoKeyedExistsPredicate e:
                {
                    // Card P1.F2b.13: only a keyed statement has a key to check; anywhere else the node is refused, never rendered half.
                    if (statementKey is null || e.Table.Shape is not { } existsShape)
                        throw new ArgumentException(nameof(SpoKeyedExistsPredicate), nameof(predicate));
                    var inner = new Scope(e.Table, null, null, new bool[existsShape.Levels.Count]);
                    var conditions = new List<string>();
                    foreach (var (keyColumn, value) in statementKey)
                    {
                        var column = Column(keyColumn.Name, inner);
                        conditions.Add(dialect.KeyEquals(Reference(column, inner), AddParameter(value, column), column));
                    }
                    conditions.AddRange(Filter(e.Where, inner));
                    return $"EXISTS (SELECT 1 FROM {JoinedSource(inner)} WHERE {string.Join(" AND ", conditions)})";
                }
                case SpoCollectionPredicate collection:
                    return Collection(collection, scope);
                case SpoSubtypePredicate subtype:
                    // Card P1.F18.25: a probe the row scope did not turn into its scoped sub-select carries none of the subtype's rules: never rendered.
                    throw new ObjectSpace.SpoObjectSpaceException(ObjectSpace.SpoObjectSpaceException.UnscopedStatement, Resources.CoreMessages.UnscopedStatement(subtype.Target.Name));
                case SpoSubqueryPredicate q:
                {
                    var outer = Quote(q.Column, scope);
                    if (q.Table.Shape is { } shape)
                    {
                        // Card P1.F2b.10: the keys of a hierarchy class's rows, selected across its joined tables for a bulk statement on
                        // one of them; the sub-select joins only the levels its filter names, like a read.
                        var levels = new Scope(q.Table, null, null, new bool[shape.Levels.Count]);
                        var key = Reference(Column(q.SelectColumn, levels), levels);
                        var filter = Filter(q.Where, levels);
                        return $"({outer} IN (SELECT {key} FROM {JoinedSource(levels)}{(filter.Count == 0 ? string.Empty : " WHERE " + string.Join(" AND ", filter))}))";
                    }
                    var inner = new Scope(q.Table, null, null);
                    var select = dialect.QuoteIdentifier(Column(q.SelectColumn, inner).Name);
                    var parts = Filter(q.Where, inner);
                    return $"({outer} IN (SELECT {select} FROM {QuoteTable(Plain(q.Table).Name)}{(parts.Count == 0 ? string.Empty : " WHERE " + string.Join(" AND ", parts))}))";
                }
                case SpoTypePredicate t:
                {
                    // D-84, card P1.F2b.5: literals the dialect renders from the parsed Guids in the column's stored form, never parameters
                    // or text from outside the model, so the statement is fixed per class.
                    if (t.Types.Count == 0)
                        return dialect.BooleanLiteral(false);
                    var column = Column(t.Column, scope);
                    if (t.Ids is { } ids)
                        return LegacyTypes(t.Types, ids, column, scope);
                    var literals = t.Types.Select(type => dialect.Literal(column, toStored(column, type, scope.Table.Name))).ToArray();
                    return literals.Length == 1
                        ? $"({Reference(column, scope)} = {literals[0]})"
                        : $"({Reference(column, scope)} IN ({string.Join(", ", literals)}))";
                }
                case SpoStringMatchPredicate s:
                {
                    var column = Column(s.Column, scope);
                    var operand = Reference(column, scope);
                    if (column.ExistingStorage?.Kind == ExistingColumnKind.FixedText)
                        operand = $"RTRIM({operand})";
                    // The text of a match goes to the driver as it is: no converter has checked it.
                    Data.UnicodeText.Refuse(s.Text, scope.Table.Name, column.Name);
                    return dialect.StringMatch(s.Kind, operand, Bind(column, s.Text), column);
                }
                case SpoListHeaderPredicate h:
                {
                    var column = Column(h.Column, scope);
                    var operand = Reference(column, scope);
                    var prefix = Bind(column, h.Prefix);
                    var end = Bind(column, h.End);
                    var items = JsonKeyList.Write(h.Items, static (writer, item) => JsonKeyList.Text(writer, (string)item))
                        ?? throw Frelis.SPO.Core.Query.SpoQueryNotSupportedException.ForColumn(column.Name, column.StorageType.ToString());
                    return dialect.ListHeaderHas(operand, prefix, end, Bind(column, items));
                }
                default:
                    throw new ArgumentException(predicate.GetType().Name, nameof(predicate));
            }
        }

        // Card P1.F20.7: the ids of the database's own type table, bound as parameters, so the text is the same on every database. A NULL is the
        // root class; where the root is not asked for, NULL is false rather than unknown, so a negation of the condition keeps those rows.
        private string LegacyTypes(IReadOnlyList<Guid> types, SpoLegacyTypeIds ids, SchemaColumn column, Scope scope)
        {
            var reference = Reference(column, scope);
            var listed = Literals ? LegacyTypeNames(types, ids, reference) : LegacyTypeList(column, scope, reference, [.. types.SelectMany(ids.IdsOf)]);
            return types.Contains(ids.Root) ? $"({reference} IS NULL OR ({listed}))" : $"({reference} IS NOT NULL AND ({listed}))";
        }

        // Card P1.CR.6: a view is stored and rendered when the model is built, before any database's ids are read, and one model serves databases
        // with other ids: it finds them by type name in the type table. The names come from the model's metadata and are the dialect's escaped
        // literals; the table and its columns are identifiers validated when the model was built. Live statements keep the bound ids (no lookup).
        // The names are compared ordinally, as the activation groups the ids, whatever collation the existing name column has.
        private string LegacyTypeNames(IReadOnlyList<Guid> types, SpoLegacyTypeIds ids, string reference)
        {
            var table = ids.Table;
            var name = new SchemaColumn(table.NameColumn, SpoStorageType.String, false);
            var names = types.Select(type => ids.Names[type]).Distinct(StringComparer.Ordinal).Select(text => dialect.Literal(name, text)).ToArray();
            // A row without an id would make a negated IN unknown instead of true: left out, as the activation leaves it out.
            var id = dialect.QuoteIdentifier(table.IdColumn);
            return $"{reference} IN (SELECT {id} FROM {dialect.QuoteTable(table.TypeTable)}"
                + $" WHERE {id} IS NOT NULL AND {dialect.OrdinalTextIn(dialect.QuoteIdentifier(table.NameColumn), names)})";
        }

        private string LegacyTypeList(SchemaColumn column, Scope scope, string reference, int[] numbers)
        {
            // Different databases can have different numbers of IDs for the same name. Keep one parameter in the statement.
            if (!Literals && dialect.KeyListsAreArrays)
                return dialect.KeyInArray(reference, AddParameter(numbers, column), column);
            if (!Literals && dialect.KeyInJson(column, [.. numbers.Select(number => toStored(column, number, scope.Table.Name))]) is { } json)
                return json.Predicate(reference, AddParameter(json.Json, column));
            var markers = numbers.Select(number => Bind(column, number)).ToArray();
            return markers.Length == 1 ? $"{reference} = {markers[0]}" : $"{reference} IN ({string.Join(", ", markers)})";
        }

        private int collections;

        // Card P1.F18.11: Any, All and Count over the children of the row, correlated to the row's own alias, never a join. The child's scope
        // (tenant, company, soft delete, read filters) and the link row's scope are conjuncts in front of the condition, and the negation of
        // All wraps the condition alone, so a hidden child is no child for any quantifier.
        private string Collection(SpoCollectionPredicate node, Scope scope, bool asValue = false)
        {
            // A node the row scope did not build carries no scope of the child: never rendered.
            if (!node.Scoped)
                throw new ObjectSpace.SpoObjectSpaceException(ObjectSpace.SpoObjectSpaceException.UnscopedStatement, Resources.CoreMessages.UnscopedStatement(node.Child.Name));
            // Without an alias the owner's column would bind to the child's table: refused, as a keyed or bulk statement has none.
            if (scope.Alias is null)
                throw Frelis.SPO.Core.Query.SpoQueryNotSupportedException.ForOperator(node.Name);
            var alias = $"{scope.Alias}_c{++collections}";
            var owner = Column(node.OwnerColumn, scope);
            var outer = Reference(owner, scope);
            var conditions = new List<string>();
            string from;
            Scope childScope;
            if (node.Link is null)
            {
                childScope = new Scope(node.Child, alias);
                var reference = Column(node.ChildColumn!, childScope);
                from = AliasedTable(Plain(node.Child).Name, alias);
                conditions.Add("(" + dialect.KeyEquals(Reference(reference, childScope), outer, reference) + ")");
                AllTenantsMatch(node.Where, scope, childScope, conditions);
                CheckCompanyOwner(node, scope);
            }
            else
            {
                var linkScope = new Scope(node.Link, alias);
                childScope = new Scope(node.Child, alias + "_i");
                var ownerSide = Column(node.LinkOwnerColumn!, linkScope);
                var itemSide = Column(node.LinkItemColumn!, linkScope);
                var key = Column(node.ChildKey!, childScope);
                from = dialect.AliasedTable(Plain(node.Link).Name, alias) + " INNER JOIN " + dialect.AliasedTable(Plain(node.Child).Name, childScope.Alias!)
                    + " ON " + dialect.KeyEquals(Reference(key, childScope), Reference(itemSide, linkScope), key);
                conditions.Add("(" + dialect.KeyEquals(Reference(ownerSide, linkScope), outer, ownerSide) + ")");
                // Keys repeat across tenants: across all tenants the link row and the child must be of the owner's tenant.
                AllTenantsMatch(node.LinkWhere, scope, linkScope, conditions);
                if (node.Where is SpoScopePredicate { AllTenants: true } or SpoAndPredicate { Left: SpoScopePredicate { AllTenants: true } }
                    && node.Link.TenantColumn is { } linkTenant && node.Child.TenantColumn is { } childTenant)
                    conditions.Add(dialect.QualifiedColumn(linkScope.Alias!, linkTenant) + " = " + dialect.QualifiedColumn(childScope.Alias!, childTenant));
                CheckCompanyOwner(node, scope);
                conditions.AddRange(Filter(node.LinkWhere, linkScope));
            }
            conditions.AddRange(Filter(node.Where, childScope));
            if (node.Condition is { } condition)
                conditions.Add(Conjuncts(node.Kind == SpoCollectionKind.All ? new SpoNotPredicate(condition) : condition, childScope, conditions));
            if (node.RegisteredAggregate is { } registered)
            {
                var result = $"(SELECT {RenderValue(registered, childScope)} FROM {from} WHERE {string.Join(" AND ", conditions)})";
                return asValue ? result : CollectionComparison(node, result, SchemaOfExpression(childScope.Table, registered), childScope);
            }
            if (node.Kind == SpoCollectionKind.Registered)
                throw SpoQueryNotSupportedException.ForOperator("registered child aggregate");
            if (node.AggregateColumn is { } aggregateColumn)
                return CollectionAggregate(node, childScope, aggregateColumn, from, conditions, asValue);
            var body = $"SELECT {(node.Kind == SpoCollectionKind.Count ? dialect.CountExpression("*") : "1")} FROM {from} WHERE {string.Join(" AND ", conditions)}";
            if (asValue)
                return $"({body})";
            return node.Kind switch
            {
                SpoCollectionKind.Any => $"EXISTS ({body})",
                SpoCollectionKind.All => $"NOT EXISTS ({body})",
                _ => node.CountOperator switch
                {
                    SpoComparisonOperator.Equal => $"(({body}) = {AddParameter(node.CountValue, source: null)})",
                    SpoComparisonOperator.NotEqual => $"(({body}) <> {AddParameter(node.CountValue, source: null)})",
                    var other => $"(({body}) {Sql(other)} {AddParameter(node.CountValue, source: null)})",
                },
            };
        }

        private string CollectionAggregate(SpoCollectionPredicate node, Scope child, string name, string from, List<string> conditions, bool asValue)
        {
            var column = Column(name, child);
            var (reference, operand) = Operand(column, child);
            var aggregate = node.Kind switch
            {
                SpoCollectionKind.Sum => dialect.NaNIsNull && operand.StorageType == SpoStorageType.Double
                    ? GroupSum(reference, operand) : dialect.SumExpression(reference, operand),
                SpoCollectionKind.Min => $"MIN({reference})",
                SpoCollectionKind.Max => $"MAX({reference})",
                _ => throw SpoQueryNotSupportedException.ForOperator(node.Name),
            };
            var result = $"(SELECT {aggregate} FROM {from} WHERE {string.Join(" AND ", conditions)})";
            if (node.Kind == SpoCollectionKind.Sum && !(dialect.NaNIsNull && operand.StorageType == SpoStorageType.Double))
                result = $"COALESCE({result}, 0)";
            return asValue ? result : CollectionComparison(node, result, operand, child);
        }

        private string CollectionComparison(SpoCollectionPredicate node, string result, SchemaColumn operand, Scope child)
        {
            var op = node.CountOperator;
            if (node.AggregateLimit is null)
                return op switch
                {
                    SpoComparisonOperator.Equal => $"({result} IS NULL)",
                    SpoComparisonOperator.NotEqual => $"({result} IS NOT NULL)",
                    _ => dialect.BooleanLiteral(false),
                };
            var marker = AddParameter(toStored(operand, node.AggregateLimit, child.Table.Name), operand);
            if (node.Kind == SpoCollectionKind.Sum)
            {
                var comparison = op switch
                {
                    SpoComparisonOperator.Equal => "=",
                    SpoComparisonOperator.NotEqual => "<>",
                    _ => Sql(op),
                };
                return $"({result} {comparison} {marker})";
            }
            return op switch
            {
                SpoComparisonOperator.Equal => $"({dialect.NullSafeEquals(result, marker, operand)})",
                SpoComparisonOperator.NotEqual => $"({dialect.NullSafeNotEquals(result, marker, operand)})",
                _ => dialect.TwoValuedComparison(result, Sql(op), marker),
            };
        }

        // The read-only system ObjectSpace across tenants: the child must be of the owner's tenant, or equal keys of two tenants would match.
        private void AllTenantsMatch(SpoPredicate? where, Scope owner, Scope child, List<string> conditions)
        {
            if (where is SpoScopePredicate { AllTenants: true } or SpoAndPredicate { Left: SpoScopePredicate { AllTenants: true } }
                && owner.Table.TenantColumn is { } ownerTenant && child.Table.TenantColumn is { } childTenant)
                conditions.Add(dialect.QualifiedColumn(child.Alias!, childTenant) + " = " + Reference(Column(ownerTenant, owner), owner));
        }

        // A view definition is fixed SQL. For a company-owned owner the foreign key keeps its children in its company; a shared owner cannot say
        // which company's children to count, and counting all of them would cross the companies, so such a view is refused.
        private static void CheckCompanyOwner(SpoCollectionPredicate node, Scope owner)
        {
            if (node.NeedsCompanyOwner && node.Child.CompanyColumn is not null && owner.Table.CompanyColumn is null)
                throw SpoQueryNotSupportedException.ForOperator(node.Name);
        }

        private static string Sql(SpoComparisonOperator op) => op switch
        {
            SpoComparisonOperator.LessThan => "<",
            SpoComparisonOperator.LessThanOrEqual => "<=",
            SpoComparisonOperator.GreaterThan => ">",
            SpoComparisonOperator.GreaterThanOrEqual => ">=",
            _ => throw new ArgumentOutOfRangeException(nameof(op)),
        };

        private string Quote(string column, Scope scope) => Reference(Column(column, scope), scope);

        /// <summary>Whether a key list that is not an array is padded to its bucket (card P1.F6.7); set by the entry points that retry without it when the statement is too long.</summary>
        public bool PadKeyLists { get; init; }

        // Set when a list was padded to more slots than it has keys.
        private bool padded;

        // A list of at most this many keys is never worth one JSON parameter.
        private const int ShortList = 16;

        // Set when a list that could go as JSON was rendered with a parameter per value.
        private bool longList;

        /// <summary>
        /// True: every longer one-column list goes as one JSON parameter (card P1.F5e.10b), the second attempt of a statement that did not fit.
        /// False: the first attempt of a caller that makes a second one. Null: there is no second attempt.
        /// </summary>
        public bool? JsonLists { get; init; }

        // mayCarry: false for the company condition, which statements cached per number of companies bind value by value (CompanyParameters).
        private string KeyIn(SpoKeyInPredicate predicate, Scope scope, bool mayCarry = true)
        {
            if (predicate.Columns.Count == 0)
                throw new ArgumentException(nameof(predicate.Columns), nameof(predicate));
            if (predicate.Keys.Count == 0)
                return dialect.BooleanLiteral(false);

            // D-135: a legacy column is listed as the value its operand renders.
            var operands = predicate.Columns.Select(name => Operand(Column(name, scope), scope)).ToList();
            var columns = operands.Select(static o => o.Column).ToList();
            var tooLong = parameters.Count + predicate.Keys.Count > dialect.MaxParameters;
            // A literal list has no array parameter: one literal per key.
            // A binary column (a searchable field's hash, P1.F16.5) takes the list form while it fits.
            if (columns.Count == 1 && dialect.KeyListIsArray(columns[0]) && !Literals && (tooLong || !IsBinaryKey(predicate, columns[0], scope)))
                return "(" + dialect.KeyInArray(operands[0].Sql, AddParameter(KeyArray(predicate, columns[0], scope), columns[0]), columns[0]) + ")";
            // Card P1.F5e.10b (D-191): a list that does not fit goes as one parameter of JSON text; a short one keeps a parameter per value.
            if (mayCarry && columns.Count == 1 && JsonCompatible(columns[0]) && !dialect.KeyListsAreArrays && !Literals && predicate.Keys.Count > ShortList)
            {
                if ((tooLong || JsonLists == true) && dialect.KeyInJson(columns[0], StoredList(predicate, columns[0], scope)) is { } json)
                    return "(" + json.Predicate(operands[0].Sql, AddParameter(json.Json, columns[0])) + ")";
                longList = true;
            }
            var rows = new List<IReadOnlyList<string>>();
            foreach (var key in predicate.Keys)
            {
                if (key.Count != columns.Count || key.Any(v => v is null))
                    throw new ArgumentException(nameof(predicate.Keys), nameof(predicate));
                rows.Add([.. columns.Select((column, i) => Bind(column, QueryValue(toStored, column, key[i], scope.Table.Name)))]);
            }
            // Padding (card P1.F6.7): the unused slots repeat the last key, so the text is the bucket's and the rows are the same, also under NOT.
            if (PadKeyLists && !Literals)
            {
                var slots = KeyListBuckets.Slots(dialect, rows.Count);
                var last = predicate.Keys[^1];
                for (var i = rows.Count; i < slots; i++)
                    rows.Add([.. columns.Select((column, k) => AddParameter(QueryValue(toStored, column, last[k], scope.Table.Name), column))]);
                padded |= slots > predicate.Keys.Count;
            }
            return "(" + dialect.KeyInList([.. operands.Select(static o => o.Sql)], rows, columns) + ")";
        }

        // A mapped column still holds integers, text or exact decimals that KeyInJson writes; other physical forms keep a parameter per value
        // (the dialect refuses the ones it cannot carry exactly: a decimal kept as text, SQL Server's datetime and datetimeoffset).
        private static bool JsonCompatible(SchemaColumn column) => column.ExistingStorage is null
            || column.ExistingStorage.Value.Kind is not (ExistingColumnKind.SqliteDecimalText or ExistingColumnKind.DateTime or ExistingColumnKind.DateTimeOffset);

        // The stored values of a one-column list, one per key.
        private List<object> StoredList(SpoKeyInPredicate predicate, SchemaColumn column, Scope scope)
        {
            var values = new List<object>(predicate.Keys.Count);
            foreach (var key in predicate.Keys)
                values.Add(key is [{ } value] ? QueryValue(toStored, column, value, scope.Table.Name) : throw new ArgumentException(nameof(predicate.Keys), nameof(predicate)));
            return values;
        }

        private bool IsBinaryKey(SpoKeyInPredicate predicate, SchemaColumn column, Scope scope) =>
            column.ExistingStorage is null && predicate.Keys[0] is [{ } first] && toStored(column, first, scope.Table.Name) is byte[];

        // The keys of a one-column list as one array parameter.
        private object KeyArray(SpoKeyInPredicate predicate, SchemaColumn column, Scope scope) =>
            KeyListParameter(dialect, toStored, column, predicate.Keys, scope.Table.Name);

        public SchemaColumn Column(string name) => Column(name, primary);

        private SchemaColumn Column(string name, Scope scope)
        {
            if (scope.Grouping is not null)
            {
                if (TryGroupKeyExpression(name, scope) is { } keyExpr)
                    return SchemaOfExpression(scope.Table, keyExpr, existingColumns) with { Name = name };
                // In a grouped query only keys and aggregates exist; a column that is neither cannot be filtered or ordered.
                if (GroupSchema.IsAggregate(name))
                    return GroupSchema.ColumnOf(scope.Table, GroupSchema.Parse(scope.Table, name), existingColumns: existingColumns);
                if (!scope.Grouping.Keys.Contains(name, StringComparer.Ordinal))
                    throw new ArgumentException(name, nameof(name));
            }
            if (scope.Table.Columns.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.Ordinal)) is { } own)
                return existingColumns?.Bind(scope.Table, own) ?? own;
            return PathColumn(name, scope) ?? throw new ArgumentException(name, nameof(name));
        }
    }
}
