using System.Security.Cryptography;
using System.Text;
using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Core.Sql;

/// <summary>Names of the schema objects a provider creates for the model without the application naming them.</summary>
internal static class SchemaNames
{
    /// <summary>
    /// The name of the index on <paramref name="columns"/> of <paramref name="table"/>: <c>ix_&lt;table&gt;_&lt;columns&gt;</c>, or
    /// <c>ux_&lt;table&gt;_&lt;columns&gt;</c> for a unique one. It includes the table because index names are unique per schema on most
    /// databases. A name above <paramref name="maxLength"/> is cut and ends in eight hex digits of a hash of the whole name, so two
    /// long names stay different and the name is the same on every run.
    /// </summary>
    /// <remarks>Built from validated identifiers only, so the result is one as well. A table's schema is not part of it (D-135).</remarks>
    public static string Index(string table, IReadOnlyList<string> columns, int maxLength, bool unique = false) =>
        Shorten($"{(unique ? "ux" : "ix")}_{QualifiedName.Bare(table)}_{string.Join("_", columns)}", maxLength);

    /// <summary>
    /// The name of the foreign key on <paramref name="columns"/> of <paramref name="table"/>: <c>fk_&lt;table&gt;_&lt;columns&gt;</c>
    /// (P1.F10.2), shortened like <see cref="Index"/>. The table is the database name, with the application table prefix.
    /// </summary>
    /// <remarks>Built from validated identifiers only, so the result is one as well. Every provider and every migration uses it.</remarks>
    public static string ForeignKey(string table, IReadOnlyList<string> columns, int maxLength) =>
        Constraint("fk", table, columns, maxLength);

    /// <summary>The name <c>&lt;prefix&gt;_&lt;table&gt;[_&lt;columns&gt;]</c> of a constraint, shortened like <see cref="Index"/>.</summary>
    public static string Constraint(string prefix, string table, IReadOnlyList<string> columns, int maxLength) =>
        Shorten(columns.Count == 0 ? $"{prefix}_{QualifiedName.Bare(table)}" : $"{prefix}_{QualifiedName.Bare(table)}_{string.Join("_", columns)}", maxLength);

    /// <summary>
    /// The database name of an index a migration names. A migration writes names without the application table prefix (D-56), and a
    /// created schema names an index after the prefixed table. So a name that follows the convention for <paramref name="table"/>
    /// (<c>ix_&lt;table&gt;_…</c> or <c>ux_&lt;table&gt;_…</c>) gets the prefix in front of the table, and is shortened like
    /// <see cref="Index"/> does. Any other name, and every name without a prefix, is used as written.
    /// </summary>
    public static string MigrationIndex(string name, string table, string? tablePrefix, int maxLength)
    {
        if (string.IsNullOrEmpty(tablePrefix))
            return name;
        foreach (var kind in (ReadOnlySpan<string>)["ix_", "ux_"])
        {
            if (name.StartsWith(kind + QualifiedName.Bare(table) + "_", StringComparison.Ordinal))
                return Shorten(string.Concat(kind, tablePrefix, name.AsSpan(kind.Length)), maxLength);
        }
        return name;
    }

    private static string Shorten(string full, int maxLength)
    {
        if (full.Length <= maxLength)
            return full;
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(full));
        return string.Concat(full.AsSpan(0, maxLength - 9), "_", Convert.ToHexStringLower(hash.AsSpan(0, 4)));
    }
}
