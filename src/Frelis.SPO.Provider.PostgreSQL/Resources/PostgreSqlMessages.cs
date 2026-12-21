using System.Globalization;
using System.Resources;
using Frelis.SPO.Abstractions.Localization;

namespace Frelis.SPO.Provider.PostgreSQL.Resources;

/// <summary>Reads the PostgreSQL provider's user-visible messages from the embedded <c>PostgreSqlMessages</c> resources (D-40, D-41).</summary>
/// <remarks>Messages never contain SQL text or values. An unsupported culture falls back to English.</remarks>
internal static class PostgreSqlMessages
{
    private static readonly ResourceManager Resources =
        new("Frelis.SPO.Provider.PostgreSQL.Resources.PostgreSqlMessages", typeof(PostgreSqlMessages).Assembly);

    internal static string KeyColumnRequired(string table) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(KeyColumnRequired)), table);

    internal static string KeyValueCountMismatch(string table, int keyColumns, int values) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(KeyValueCountMismatch)), table, keyColumns, values);

    internal static string ValueCountMismatch(string table, int columns, int values) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ValueCountMismatch)), table, columns, values);

    internal static string UnknownColumn(string table, string column) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(UnknownColumn)), table, column);

    internal static string DatabaseNameInvalid(int maxLength) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(DatabaseNameInvalid)), maxLength);

    internal static string DatabaseCreateDenied(string database) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(DatabaseCreateDenied)), database);

    internal static string ApplicationDatabaseNotCreated() =>
        Get(nameof(ApplicationDatabaseNotCreated));

    private static string Get(string name) =>
        SpoLocalization.GetString(Resources, nameof(PostgreSqlMessages), name)
        ?? throw new InvalidOperationException($"Missing PostgreSQL provider resource '{name}'.");
}
