using System.Globalization;
using System.Resources;
using Frelis.SPO.Abstractions.Localization;

namespace Frelis.SPO.Provider.SqlServer.Resources;

/// <summary>Reads the SQL Server provider's user-visible messages from the embedded <c>SqlServerMessages</c> resources (D-40, D-41).</summary>
/// <remarks>Messages never contain values or the driver's error text. An unsupported culture falls back to English.</remarks>
internal static class SqlServerMessages
{
    private static readonly ResourceManager Resources =
        new("Frelis.SPO.Provider.SqlServer.Resources.SqlServerMessages", typeof(SqlServerMessages).Assembly);

    internal static string ServerNotSupported(int version, int engineEdition) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ServerNotSupported)), version, engineEdition);

    internal static string ReadCommittedSnapshotOff => Get(nameof(ReadCommittedSnapshotOff));

    internal static string SnapshotIsolationOff => Get(nameof(SnapshotIsolationOff));

    internal static string CompatibilityLevelTooLow(int level) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(CompatibilityLevelTooLow)), level);

    internal static string SessionOptionOff(string option) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(SessionOptionOff)), option);

    internal static string SessionOptionOn(string option) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(SessionOptionOn)), option);

    internal static string MultipleActiveResultSets => Get(nameof(MultipleActiveResultSets));

    internal static string DatabaseCollation(string collation) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(DatabaseCollation)), collation);

    internal static string DatabaseMissing => Get(nameof(DatabaseMissing));
    internal static string SchemaActivationLockTimeout => Get(nameof(SchemaActivationLockTimeout));

    internal static string DatabaseNameMissing => Get(nameof(DatabaseNameMissing));

    internal static string DecimalPrecisionMissing(string table, string column) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(DecimalPrecisionMissing)), table, column);

    internal static string DecimalPrecisionTooLarge(string table, string column, int precision) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(DecimalPrecisionTooLarge)), table, column, precision);

    internal static string IndexKeyTooLarge(string table, string columns, int bytes, int limit) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(IndexKeyTooLarge)), table, columns, bytes, limit);

    internal static string IndexColumnUnbounded(string index, string table, string column) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(IndexColumnUnbounded)), index, table, column);

    internal static string EnumNameTooLong(string table, string column, int limit) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(EnumNameTooLong)), table, column, limit);

    internal static string ConnectionHookFailed => Get(nameof(ConnectionHookFailed));

    internal static string ConnectionFactoryReturnedNull => Get(nameof(ConnectionFactoryReturnedNull));

    internal static string ConnectionStringNotUsed => Get(nameof(ConnectionStringNotUsed));

    internal static string NotSqlServerModel => Get(nameof(NotSqlServerModel));

    internal static string MigrateOnApplicationConnection => Get(nameof(MigrateOnApplicationConnection));

    internal static string KeyColumnRequired(string table) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(KeyColumnRequired)), table);

    internal static string KeyValueCountMismatch(string table, int keyColumns, int values) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(KeyValueCountMismatch)), table, keyColumns, values);

    internal static string ValueCountMismatch(string table, int columns, int values) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ValueCountMismatch)), table, columns, values);

    internal static string UnknownColumn(string table, string column) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(UnknownColumn)), table, column);

    internal static string AuditTableAppendOnly => Get(nameof(AuditTableAppendOnly));

    internal static string TransactionDoomed => Get(nameof(TransactionDoomed));


    private static string Get(string name) =>
        SpoLocalization.GetString(Resources, nameof(SqlServerMessages), name)
        ?? throw new InvalidOperationException($"Missing SQL Server provider resource '{name}'.");
}
