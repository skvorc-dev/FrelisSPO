using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Text;

namespace Frelis.SPO.Provider.PostgreSQL.Sql;

/// <summary>FrankenSPO collations as native PostgreSQL ICU collations (D-154, card P1.F18.20).</summary>
/// <remarks>
/// <para>A declared collation becomes a collation of the current schema with FrankenSPO's SQL name, for example <c>spo_hr_hr</c>,
/// created with <c>CREATE COLLATION IF NOT EXISTS</c> before the tables that use it (schema creation and migrations). The ICU locale is the
/// culture name (<c>und</c> for <c>unicode</c>); the case-insensitive form adds <c>-u-ks-level2</c> and is nondeterministic, so texts that
/// differ only in case are equal in comparisons, grouping and unique indexes. A deterministic ICU collation breaks the ties of texts its
/// order cannot tell apart by their bytes, so the order is total, as on SQLite.</para>
/// <para>Every name and locale comes from a name <see cref="TextCollation.IsValidName"/> accepted (ASCII letters, digits and <c>-</c>), never
/// from input. The server needs ICU support (the usual builds have it); without it the <c>CREATE COLLATION</c> fails.</para>
/// </remarks>
internal static class PostgreSqlCollations
{
    /// <summary>The collation of a text column without a declared one: ordinal, by byte (D-61).</summary>
    public const string Ordinal = "\"C\"";

    /// <summary>The SQL name of the column's FrankenSPO collation, or null when it declares none.</summary>
    public static string? NameOf(SchemaColumn column) =>
        column is { StorageType: SpoStorageType.String, Collation: { } name } ? TextCollation.SqlNameOf(name, column.CollationIgnoresCase) : null;

    /// <summary>The quoted collation a text column is created with: its FrankenSPO collation, or <c>"C"</c>.</summary>
    public static string Of(SchemaColumn column) => NameOf(column) is { } name ? PostgreSqlDialect.Instance.QuoteIdentifier(name) : Ordinal;

    /// <summary>The statement that creates the collation of <paramref name="column"/> when the schema lacks it, or null for a column without one.</summary>
    public static string? CreateStatement(SchemaColumn column)
    {
        if (column is not { StorageType: SpoStorageType.String, Collation: { } name })
            return null;
        var ignoreCase = column.CollationIgnoresCase;
        var sqlName = TextCollation.SqlNameOf(name, ignoreCase); // validates the name; the locale below is built from the same name
        var locale = (string.Equals(name, Abstractions.Metadata.SpoCollationAttribute.Unicode, StringComparison.OrdinalIgnoreCase) ? "und" : name)
            + (ignoreCase ? "-u-ks-level2" : string.Empty);
        return $"CREATE COLLATION IF NOT EXISTS {PostgreSqlDialect.Instance.QuoteIdentifier(sqlName)} " +
            $"(provider = icu, locale = '{locale}', deterministic = {(ignoreCase ? "false" : "true")})";
    }

    /// <summary>One <c>CREATE COLLATION</c> per distinct collation the columns use, in the order they first appear.</summary>
    public static IReadOnlyList<string> CreateStatements(IEnumerable<SchemaColumn> columns) =>
        [.. columns.Select(CreateStatement).OfType<string>().Distinct(StringComparer.Ordinal)];

    /// <summary><see cref="CreateStatements(IEnumerable{SchemaColumn})"/> for every column of <paramref name="tables"/>.</summary>
    public static IReadOnlyList<string> CreateStatements(IEnumerable<SchemaTable> tables) => CreateStatements(tables.SelectMany(static t => t.Columns));
}
