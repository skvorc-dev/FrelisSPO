using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Schema;

namespace Frelis.SPO.Core.Sql;

/// <summary>The columns a grouped query returns and the schema column each output name stands for (G-01).</summary>
/// <remarks>
/// An aggregate is read through a synthesized <see cref="SchemaColumn"/> whose name starts with <c>$</c>, which no table column can have.
/// Names are matched against the table, never trusted.
/// </remarks>
internal static class GroupSchema
{
    /// <summary>Whether <paramref name="name"/> refers to an aggregate rather than a key column.</summary>
    public static bool IsAggregate(string name) => name.StartsWith('$');

    /// <summary>The output behind an aggregate name such as <c>$Count</c> or <c>$Sum:Qty</c>; the column is checked against the table.</summary>
    public static SpoGroupOutput Parse(SchemaTable table, string name)
    {
        if (name == "$Count")
            return new SpoGroupOutput(SpoGroupFunction.Count);
        var colon = name.IndexOf(':', StringComparison.Ordinal);
        if (colon > 1 && Enum.TryParse<SpoGroupFunction>(name[1..colon], out var function) && function is not (SpoGroupFunction.Key or SpoGroupFunction.Count))
        {
            var column = name[(colon + 1)..];
            _ = Source(table, column, function);
            return new SpoGroupOutput(function, column);
        }
        throw new ArgumentException(name, nameof(name));
    }

    /// <summary>The single value of <paramref name="output"/> as a schema column (for a decimal average, the mean as a double: it is not rendered).</summary>
    /// <remarks>A key may be a column of a reference path (card P1.F18.2), found in <paramref name="references"/>.</remarks>
    public static SchemaColumn ColumnOf(SchemaTable table, SpoGroupOutput output, IReadOnlyList<SpoReferenceJoin>? references = null, ExistingColumnMap? existingColumns = null)
    {
        if (output.Function == SpoGroupFunction.Count)
            return new SchemaColumn(output.Name, SpoStorageType.Int64, false);
        var source = output.Expression is { } expr
            ? SourceOfExpression(table, expr, output.Function, existingColumns)
            : Source(table, output.Column, output.Function, references, existingColumns);
        return output.Function switch
        {
            SpoGroupFunction.Key => source,
            SpoGroupFunction.Min or SpoGroupFunction.Max => source with { Name = output.Name, IsNullable = true },
            SpoGroupFunction.Sum => source.StorageType switch
            {
                SpoStorageType.Int32 or SpoStorageType.Int64 => new SchemaColumn(output.Name, SpoStorageType.Int64, true),
                SpoStorageType.Double => new SchemaColumn(output.Name, SpoStorageType.Double, true),
                // An existing column is read back against its declared size; a sum may need more digits than one value.
                _ when source.ExistingStorage is not null => source with { Name = output.Name, IsNullable = true, Precision = null },
                _ => source with { Name = output.Name, IsNullable = true },
            },
            _ => new SchemaColumn(output.Name, SpoStorageType.Double, true),
        };
    }

    /// <summary>The columns <paramref name="output"/> occupies in a result row: one, or two (sum then count) for the average of a decimal.</summary>
    public static IReadOnlyList<SchemaColumn> Parts(SchemaTable table, SpoGroupOutput output, IReadOnlyList<SpoReferenceJoin>? references = null, ExistingColumnMap? existingColumns = null)
    {
        var source = output.Function == SpoGroupFunction.Count ? null
            : output.Expression is { } expr ? SourceOfExpression(table, expr, output.Function, existingColumns)
            : Source(table, output.Column, output.Function, references, existingColumns);
        if (output.Function == SpoGroupFunction.Average && source!.StorageType == SpoStorageType.Decimal)
            return [ColumnOf(table, output with { Function = SpoGroupFunction.Sum }, references, existingColumns), new SchemaColumn("$Count", SpoStorageType.Int64, false)];
        return [ColumnOf(table, output, references, existingColumns)];
    }

    /// <summary>The columns of a grouped query's rows, in order, each with the storage an existing database column really has.</summary>
    public static IReadOnlyList<SchemaColumn> Columns(SpoQuery query, ExistingColumnMap? existingColumns = null)
    {
        var grouping = query.Grouping!;
        // Without keys the whole filtered query is one group (card P1.F18.3: totals); it then needs outputs and no HAVING.
        if (query.Join is not null || (grouping.Keys.Count == 0 && (grouping.Outputs.Count == 0 || grouping.Having is not null)))
            throw new ArgumentException(nameof(SpoQuery.Grouping), nameof(query));
        for (var i = 0; i < grouping.Keys.Count; i++)
        {
            if (grouping.KeyExpressions is { } exprs && i < exprs.Count && exprs[i] is { } keyExpr)
                _ = SqlRenderer.SchemaOfExpression(query.Table, keyExpr);
            else
                _ = Source(query.Table, grouping.Keys[i], SpoGroupFunction.Key, query.References);
        }
        foreach (var output in grouping.Outputs)
            if (output.Function == SpoGroupFunction.Key && !grouping.Keys.Contains(output.Column, StringComparer.Ordinal))
                throw new ArgumentException(output.Name, nameof(query));
        return [.. grouping.Outputs.SelectMany(o => Parts(query.Table, o, query.References, existingColumns))];
    }

    private static SchemaColumn SourceOfExpression(SchemaTable table, SpoValueExpression expr, SpoGroupFunction function, ExistingColumnMap? existingColumns)
    {
        var column = SqlRenderer.SchemaOfExpression(table, expr, existingColumns);
        if (function is SpoGroupFunction.Sum or SpoGroupFunction.Average
            && column.StorageType is not (SpoStorageType.Int32 or SpoStorageType.Int64 or SpoStorageType.Double or SpoStorageType.Decimal))
            throw new ArgumentException(nameof(expr));
        return column;
    }

    /// <summary>The table column an output reads; Sum and Average need a number.</summary>
    /// <remarks>Only a key may read a column of a reference path (card P1.F18.2); an aggregate of one is refused by the translator.</remarks>
    public static SchemaColumn Source(SchemaTable table, string? name, SpoGroupFunction function, IReadOnlyList<SpoReferenceJoin>? references = null,
        ExistingColumnMap? existingColumns = null)
    {
        var own = table.Columns.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.Ordinal));
        var column = (own is null ? null : existingColumns?.Bind(table, own) ?? own)
            ?? (function == SpoGroupFunction.Key && name is not null ? SqlRenderer.PathColumnOf(references, name, existingColumns) : null)
            ?? throw new ArgumentException(name, nameof(name));
        if (function is SpoGroupFunction.Sum or SpoGroupFunction.Average
            && column.StorageType is not (SpoStorageType.Int32 or SpoStorageType.Int64 or SpoStorageType.Double or SpoStorageType.Decimal))
            throw new ArgumentException(name, nameof(name));
        return column;
    }
}
