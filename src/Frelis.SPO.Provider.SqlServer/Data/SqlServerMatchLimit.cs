using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Provider.SqlServer.Data;

/// <summary>
/// Refuses a text match that SQL Server cannot run, before any SQL is sent: a <c>LIKE</c> pattern holds at most 8 000 bytes, and a
/// longer one fails with "String or binary data would be truncated" instead of matching.
/// </summary>
/// <remarks>
/// The escaped text (each <c>% _ [ ] \</c> doubled) and the two <c>%</c> signs of a part match must fit 4 000 UTF-16 characters, so a text
/// of up to <see cref="MaxTextLength"/> characters always does. Equality, ordering and membership have no such limit.
/// </remarks>
internal static class SqlServerMatchLimit
{
    /// <summary>The longest text a <c>StartsWith</c>, <c>EndsWith</c> or <c>Contains</c> takes on SQL Server, in UTF-16 characters.</summary>
    public const int MaxTextLength = 1998;

    private const string Provider = "SQL Server";

    /// <summary>Returns <paramref name="query"/> when every text match in it, its join included, fits.</summary>
    /// <exception cref="SpoValueException"><c>SPO1231</c>: a text to match is longer than <see cref="MaxTextLength"/>.</exception>
    public static SpoQuery Checked(SpoQuery query)
    {
        Check(query.Table.Name, query.Where);
        foreach (var join in SqlRenderer.Joins(query))
            Checked(join.Inner);
        return query;
    }

    /// <summary>Returns <paramref name="table"/> when every text match in its row filter, the filter of a keyed statement, fits.</summary>
    public static Abstractions.Schema.SchemaTable Checked(Abstractions.Schema.SchemaTable table)
    {
        Check(table.Name, table.RowFilter);
        return table;
    }

    /// <summary>Returns <paramref name="probes"/> when every text match in them fits.</summary>
    public static IReadOnlyList<(Abstractions.Schema.SchemaTable Table, SpoPredicate Where)> Checked(
        IReadOnlyList<(Abstractions.Schema.SchemaTable Table, SpoPredicate Where)> probes)
    {
        foreach (var (table, where) in probes)
            Check(table.Name, where);
        return probes;
    }

    /// <summary>Returns <paramref name="bulk"/> when every text match in its filter and in its statements before it fits.</summary>
    public static BulkCommand Checked(BulkCommand bulk)
    {
        Check(bulk.Table.Name, bulk.Where);
        foreach (var (table, where) in bulk.Before)
            Check(table.Name, where);
        foreach (var leading in bulk.Leading)
            Check(leading.Table.Name, leading.Where);
        return bulk;
    }

    private static void Check(string table, SpoPredicate? predicate)
    {
        switch (predicate)
        {
            case SpoStringMatchPredicate match when match.Text.Length > MaxTextLength:
                throw SpoValueException.MatchTextTooLong(table, match.Column, MaxTextLength, Provider);
            case SpoAndPredicate and:
                Check(table, and.Left);
                Check(table, and.Right);
                break;
            case SpoOrPredicate or:
                Check(table, or.Left);
                Check(table, or.Right);
                break;
            case SpoNotPredicate not:
                Check(table, not.Operand);
                break;
            case SpoSubqueryPredicate subquery:
                Check(subquery.Table.Name, subquery.Where);
                break;
            case SpoCollectionPredicate collection:
                // Card P1.F18.11: the condition and the filters of the children match text inside the subquery.
                Check(collection.Child.Name, collection.Condition);
                Check(collection.Child.Name, collection.Rows);
                Check(collection.Child.Name, collection.Where);
                break;
            case SpoSubtypePredicate subtype:
                // Card P1.F18.25: the subtype's condition matches text in its probe.
                Check(subtype.Target.Name, subtype.Condition);
                break;
            case SpoKeyedExistsPredicate exists:
                Check(exists.Table.Name, exists.Where);
                break;
        }
    }
}
