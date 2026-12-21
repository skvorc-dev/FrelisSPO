using System.Globalization;
using System.Resources;
using Frelis.SPO.Abstractions.Localization;

namespace Frelis.SPO.Provider.SQLite.Resources;

/// <summary>Reads the SQLite provider's user-visible messages from the embedded <c>SqliteMessages</c> resources (D-40, D-41).</summary>
/// <remarks>Messages never contain SQL text or values. An unsupported culture falls back to English.</remarks>
internal static class SqliteMessages
{
    private static readonly ResourceManager Resources =
        new("Frelis.SPO.Provider.SQLite.Resources.SqliteMessages", typeof(SqliteMessages).Assembly);

    internal static string ConnectionHookFailed => Get(nameof(ConnectionHookFailed));

    internal static string DatabaseFileNotADatabase => Get(nameof(DatabaseFileNotADatabase));

    internal static string DatabaseFileCorrupt => Get(nameof(DatabaseFileCorrupt));

    internal static string KeyColumnRequired(string table) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(KeyColumnRequired)), table);

    internal static string KeyValueCountMismatch(string table, int keyColumns, int values) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(KeyValueCountMismatch)), table, keyColumns, values);

    internal static string ValueCountMismatch(string table, int columns, int values) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ValueCountMismatch)), table, columns, values);

    internal static string UnknownColumn(string table, string column) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(UnknownColumn)), table, column);

    private static string Get(string name) =>
        SpoLocalization.GetString(Resources, nameof(SqliteMessages), name)
        ?? throw new InvalidOperationException($"Missing SQLite provider resource '{name}'.");
}
