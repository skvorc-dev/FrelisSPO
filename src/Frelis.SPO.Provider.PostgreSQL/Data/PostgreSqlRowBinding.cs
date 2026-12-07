using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Provider.PostgreSQL.Data;

/// <summary>The per-table map from slot to column, result ordinal and parameter name, built once at activation (D-107).</summary>
/// <remarks>A slot with no column, ordinal or parameter (a switched-off feature, or a column the query did not select) holds <c>null</c> or <c>-1</c> and is skipped.</remarks>
internal sealed class PostgreSqlRowBinding(string table, SchemaColumn?[] columns, int[] ordinals, string?[] parameterNames)
{
    public string Table { get; } = table;

    public SchemaColumn?[] Columns { get; } = columns;

    public int[] Ordinals { get; } = ordinals;

    public string?[] ParameterNames { get; } = parameterNames;
}
