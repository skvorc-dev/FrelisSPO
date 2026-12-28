using System.Globalization;
using System.Text;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Resources;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Core.Schema;

/// <summary>An index as a database catalog describes it: its key columns in order, whether it is unique, and the text of its condition.</summary>
/// <param name="Name">The index name.</param>
/// <param name="Columns">The key columns, in order. An empty name stands for an expression key.</param>
/// <param name="IsUnique">Whether the index is unique.</param>
/// <param name="Condition">The condition as the catalog stores it, or null when the index covers every row.</param>
internal sealed record ActualIndex(string Name, IReadOnlyList<string> Columns, bool IsUnique, string? Condition)
{
    internal IReadOnlyList<IndexKeyCollationDifference> CollationDifferences { get; init; } = [];
}

internal readonly record struct IndexKeyCollationDifference(string Column, string Expected, string? Actual);

/// <summary>Renders the condition of an index and compares the indexes of a model table with those a catalog reports (D-130).</summary>
/// <remarks>
/// Nothing here talks to a database. A condition is rendered from its structured terms with the dialect's quoting and literals; no
/// text of the application reaches the SQL. The comparison is by index name: the model's index must exist under its name with the
/// same columns in the same order, the same uniqueness and the same condition. An index the model does not have is not looked at.
/// </remarks>
internal static class SchemaIndexCheck
{
    /// <summary>The condition as SQL: the terms joined by <c>AND</c>, each column quoted by <paramref name="quote"/>.</summary>
    /// <param name="condition">The condition.</param>
    /// <param name="quote">Validates and quotes a column name.</param>
    /// <param name="trueLiteral">The dialect's literal for true.</param>
    /// <param name="falseLiteral">The dialect's literal for false.</param>
    public static string Render(SchemaIndexCondition condition, Func<string, string> quote, string trueLiteral, string falseLiteral)
    {
        var sql = new StringBuilder();
        foreach (var term in condition.Terms)
        {
            if (sql.Length > 0)
                sql.Append(" AND ");
            sql.Append(quote(term.Column));
            if (term.Operator is SchemaIndexOperator.IsNotNull or SchemaIndexOperator.IsNull)
            {
                sql.Append(term.Operator == SchemaIndexOperator.IsNull ? " IS NULL" : " IS NOT NULL");
                continue;
            }
            sql.Append(term.Operator == SchemaIndexOperator.Equal ? " = " : " <> ");
            // Safe: the constructor of the condition allows a bool or a long, nothing else.
            sql.Append(term.Value is bool flag ? (flag ? trueLiteral : falseLiteral) : ((long)term.Value!).ToString(CultureInfo.InvariantCulture));
        }
        return sql.ToString();
    }

    /// <summary>
    /// A condition in the form two spellings of it share: no white space, no parentheses, brackets or quotes, no type cast
    /// (<c>::bigint</c>), lower case. Empty for no condition.
    /// </summary>
    /// <remarks>
    /// A catalog returns the condition in its own spelling (PostgreSQL adds parentheses, SQL Server brackets and parentheses, SQLite
    /// keeps the text of the statement). The terms a <see cref="SchemaIndexCondition"/> can hold have one normal form each, so equal
    /// normal forms mean equal conditions.
    /// </remarks>
    public static string Normalize(string? condition)
    {
        if (string.IsNullOrEmpty(condition))
            return string.Empty;
        var text = new StringBuilder(condition.Length);
        for (var i = 0; i < condition.Length; i++)
        {
            var c = condition[i];
            if (c == ':' && i + 1 < condition.Length && condition[i + 1] == ':')
            {
                // A cast: skip the type name behind it (one word: the constants are booleans and integers).
                i += 2;
                while (i < condition.Length && (char.IsAsciiLetterOrDigit(condition[i]) || condition[i] == '_'))
                    i++;
                i--;
                continue;
            }
            if (char.IsWhiteSpace(c) || c is '(' or ')' or '[' or ']' or '"' or '`')
                continue;
            text.Append(char.ToLowerInvariant(c));
        }
        return text.ToString();
    }

    /// <summary>
    /// Refuses a model with an index on a column whose stored form the provider cannot compare (D-46): such a column cannot be
    /// used in a filter or a sort either, so an index on it could never be used, and some databases cannot build it at all.
    /// </summary>
    /// <exception cref="SpoModelException"><c>SPO1121</c>; the message names the index, the table, the column and the provider.</exception>
    public static void RequireIndexable(SchemaModel model, ISqlDialect dialect, string provider)
    {
        foreach (var table in model.Tables)
        {
            foreach (var index in table.Indexes)
            {
                foreach (var name in index.Columns)
                {
                    var column = table.Columns.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.Ordinal));
                    // The keyed hash of a searchable protected field (card P1.F16.5) is only ever compared for equality, which every provider indexes.
                    if (column is not null && column.SearchOf is null && !dialect.IsComparable(column))
                        throw new SpoModelException(SpoModelException.IndexNotSupported, CoreMessages.ModelIndexNotSupported(index.Name, table.Name, name, provider));
                }
            }
        }
    }

    /// <summary>Adds missing indexes, index shape differences and index-key collation differences in model order.</summary>
    /// <param name="table">The model table.</param>
    /// <param name="actual">The indexes the catalog reports for the table.</param>
    /// <param name="expectedCondition">The condition the dialect creates the index with, as SQL, or null for none.</param>
    /// <param name="names">How the database compares names.</param>
    /// <param name="differences">The list the differences are added to.</param>
    public static void Collect(SchemaTable table, IEnumerable<ActualIndex> actual, Func<SchemaIndex, string?> expectedCondition, IEqualityComparer<string> names,
        List<SpoSchemaDifference> differences)
    {
        if (table.Indexes.Count == 0)
            return;
        var byName = new Dictionary<string, ActualIndex>(names);
        foreach (var index in actual)
            byName[index.Name] = index;
        foreach (var index in table.Indexes)
        {
            if (!byName.TryGetValue(index.Name, out var found))
                differences.Add(new SpoSchemaDifference(SpoSchemaMismatchKind.MissingIndex, table.Name) { Index = index.Name });
            else if (found.IsUnique != index.IsUnique || !found.Columns.SequenceEqual(index.Columns, names)
                || !string.Equals(Normalize(found.Condition), Normalize(expectedCondition(index)), StringComparison.Ordinal))
                differences.Add(new SpoSchemaDifference(SpoSchemaMismatchKind.IndexDiffers, table.Name) { Index = index.Name });
            else
                foreach (var key in found.CollationDifferences)
                    differences.Add(new SpoSchemaDifference(SpoSchemaMismatchKind.IndexDiffers, table.Name, key.Column)
                    {
                        Index = index.Name,
                        ExpectedCollation = key.Expected,
                        ActualCollation = key.Actual,
                    });
        }
    }
}
