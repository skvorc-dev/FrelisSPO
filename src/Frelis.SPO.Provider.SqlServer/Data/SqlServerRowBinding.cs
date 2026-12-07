using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Provider.SqlServer.Data;

/// <summary>The per-table map from slot to column, result ordinal, parameter name and declared text length, built once at activation (D-107).</summary>
/// <remarks>
/// A slot with no column, ordinal or parameter (a switched-off feature, or a column the query did not select) holds <c>null</c> or
/// <c>-1</c> and is skipped. <see cref="TextLengths"/> holds, per slot, the declared length of a text column in characters, or 0 for
/// <c>nvarchar(max)</c> and for a column that is not text; it may be empty for a binding that only reads.
/// </remarks>
internal sealed class SqlServerRowBinding(string table, SchemaColumn?[] columns, int[] ordinals, string?[] parameterNames, int[] textLengths)
{
    public string Table { get; } = table;

    public SchemaColumn?[] Columns { get; } = columns;

    public int[] Ordinals { get; } = ordinals;

    public string?[] ParameterNames { get; } = parameterNames;

    public int[] TextLengths { get; } = textLengths;

    /// <summary>The declared text length of a slot; 0 when unbounded or unknown.</summary>
    public int TextLength(int slot) => (uint)slot < (uint)TextLengths.Length ? TextLengths[slot] : 0;
}
