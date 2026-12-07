using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Text;

namespace Frelis.SPO.Provider.SqlServer.Sql;

/// <summary>FrankenSPO collations as SQL Server column collations (D-154, card P1.F18.20).</summary>
/// <remarks>
/// <para>SQL Server cannot create a collation, so a culture maps to one of its version-100 Windows collations from a fixed list, with
/// <c>_CS_AS_SC</c> (case- and accent-sensitive, supplementary characters as one character) or, ignoring case, <c>_CI_AS_SC</c>:
/// <c>hr-HR</c> is <c>Croatian_100_CS_AS_SC</c>, <c>unicode</c> is <c>Latin1_General_100_CS_AS_SC</c>. A culture is looked up by its
/// full name, then by language and script, then by language; a culture outside the list is refused at activation (<c>SPO1237</c>).
/// Every other text column keeps the database's binary collation <c>Latin1_General_100_BIN2</c>.</para>
/// <para>Limits, stated honestly: the Windows collation tables are not ICU, so the order of rare characters can differ from SQLite and
/// PostgreSQL (the Croatian alphabet and the cases of the conformance tests agree); texts the collation cannot tell apart are not
/// broken by code point, so they tie and the next key (at least the primary key) decides; several cultures share one collation
/// (<c>en</c>, <c>de</c>, <c>it</c>, <c>nl</c>, <c>pt</c> all use <c>Latin1_General_100</c>).</para>
/// </remarks>
internal static class SqlServerCollations
{
    // Culture (full name, language-script or language, lower case) -> collation designator. Only names SQL Server 2019+ has with _100.
    private static readonly Dictionary<string, string> Designators = new(StringComparer.OrdinalIgnoreCase)
    {
        ["unicode"] = "Latin1_General_100",
        ["en"] = "Latin1_General_100",
        ["de"] = "Latin1_General_100",
        ["it"] = "Latin1_General_100",
        ["nl"] = "Latin1_General_100",
        ["pt"] = "Latin1_General_100",
        ["fr"] = "French_100",
        ["es"] = "Modern_Spanish_100",
        ["hr"] = "Croatian_100",
        ["bs-Latn"] = "Bosnian_Latin_100",
        ["bs"] = "Bosnian_Latin_100",
        ["sr-Latn"] = "Serbian_Latin_100",
        ["sr-Cyrl"] = "Serbian_Cyrillic_100",
        ["sl"] = "Slovenian_100",
        ["cs"] = "Czech_100",
        ["sk"] = "Slovak_100",
        ["pl"] = "Polish_100",
        ["hu"] = "Hungarian_100",
        ["ro"] = "Romanian_100",
        ["tr"] = "Turkish_100",
        ["lt"] = "Lithuanian_100",
        ["lv"] = "Latvian_100",
        ["et"] = "Estonian_100",
        ["sv"] = "Finnish_Swedish_100",
        ["fi"] = "Finnish_Swedish_100",
        ["da"] = "Danish_Greenlandic_100",
        ["nb"] = "Norwegian_100",
        ["el"] = "Greek_100",
        ["ru"] = "Cyrillic_General_100",
        ["bg"] = "Cyrillic_General_100",
        ["uk"] = "Ukrainian_100",
    };

    /// <summary>The SQL Server collation of a culture name with the case rule, or null when the list has none.</summary>
    /// <param name="name"><c>unicode</c> or a culture name that passed <see cref="TextCollation.IsValidName"/>.</param>
    /// <param name="ignoreCase">Whether the collation ignores case.</param>
    public static string? Native(string name, bool ignoreCase)
    {
        if (!TextCollation.IsValidName(name))
            return null;
        var parts = name.Split('-');
        string? designator = null;
        if (!Designators.TryGetValue(name, out designator)
            && !(parts.Length > 1 && parts[1].Length == 4 && Designators.TryGetValue(parts[0] + "-" + parts[1], out designator))
            && !Designators.TryGetValue(parts[0], out designator))
            return null;
        // A language whose script must be named (Serbian) is never guessed from the language alone.
        if (string.Equals(parts[0], "sr", StringComparison.OrdinalIgnoreCase) && !(parts.Length > 1 && parts[1].Length == 4))
            return null;
        return designator + (ignoreCase ? "_CI_AS_SC" : "_CS_AS_SC");
    }

    /// <summary>The collation a text column is created with: its mapped collation, or the database's binary one.</summary>
    public static string Of(SchemaColumn column) =>
        column is { StorageType: SpoStorageType.String, Collation: { } name }
            ? Native(name, column.CollationIgnoresCase) ?? throw new ArgumentException("The collation has no SQL Server collation.", nameof(column))
            : SqlServerActivationChecks.RequiredCollation;

    /// <summary>Whether the column declares a FrankenSPO collation.</summary>
    public static bool IsCollated(SchemaColumn column) => column is { StorageType: SpoStorageType.String, Collation: not null };
}
