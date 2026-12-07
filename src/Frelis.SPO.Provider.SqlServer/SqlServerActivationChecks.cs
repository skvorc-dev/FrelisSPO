using Microsoft.Data.SqlClient;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Provider.SqlServer.Resources;

namespace Frelis.SPO.Provider.SqlServer;

/// <summary>What one statement tells about the server, the database and the session; what the activation checks decide on.</summary>
/// <param name="MajorVersion">The server's major version (16 for SQL Server 2022; 12 on Azure SQL Database).</param>
/// <param name="EngineEdition">The engine edition: 5 is Azure SQL Database, 8 is Azure SQL Managed Instance.</param>
/// <param name="ReadCommittedSnapshot">Whether <c>READ_COMMITTED_SNAPSHOT</c> is on in the database.</param>
/// <param name="SnapshotIsolationState">The database's snapshot isolation state: 1 is on.</param>
/// <param name="CompatibilityLevel">The database's compatibility level.</param>
/// <param name="Collation">The database's collation, or null when the server does not tell.</param>
/// <param name="SessionOptions">The session's <c>@@OPTIONS</c> bits.</param>
internal readonly record struct SqlServerFacts(
    int MajorVersion, int EngineEdition, bool ReadCommittedSnapshot, int SnapshotIsolationState, int CompatibilityLevel, string? Collation, int SessionOptions);

/// <summary>
/// The checks the provider makes before it uses a server, a database, a connection or a model (card P1.F12.1). Each failure is a
/// <see cref="SpoSqlServerActivationException"/> with its own code; nothing is ever changed to make a check pass.
/// </summary>
internal static class SqlServerActivationChecks
{
    internal const int MinimumMajorVersion = 16;
    internal const int MinimumCompatibilityLevel = 160;
    internal const int MaximumDecimalPrecision = 28;
    internal const string RequiredCollation = "Latin1_General_100_BIN2";

    private const int AzureSqlDatabase = 5;
    private const int AzureSqlManagedInstance = 8;
    private const int SnapshotIsolationOn = 1;

    // The @@OPTIONS bits of the session options that indexes on filtered and computed data depend on. ARITHABORT is left out on
    // purpose: the driver leaves it off, and with ANSI_WARNINGS on it counts as on from compatibility level 90, which is checked.
    private static readonly (int Bit, string Name)[] RequiredOn =
    [
        (8, "ANSI_WARNINGS"), (16, "ANSI_PADDING"), (32, "ANSI_NULLS"), (256, "QUOTED_IDENTIFIER"), (4096, "CONCAT_NULL_YIELDS_NULL"),
    ];

    private const int NumericRoundAbort = 8192;

    // One statement, one row: the server, the current database and the session.
    internal const string FactsSql =
        "SELECT CAST(SERVERPROPERTY('ProductMajorVersion') AS int), CAST(SERVERPROPERTY('EngineEdition') AS int), " +
        "d.is_read_committed_snapshot_on, CAST(d.snapshot_isolation_state AS int), CAST(d.compatibility_level AS int), " +
        "d.collation_name, @@OPTIONS FROM sys.databases d WHERE d.database_id = DB_ID()";

    /// <summary>Refuses a connection string that turns on multiple active result sets.</summary>
    public static void CheckConnectionString(string connectionString)
    {
        if (new SqlConnectionStringBuilder(connectionString).MultipleActiveResultSets)
            throw new SpoSqlServerActivationException(SpoSqlServerActivationKind.MultipleActiveResultSets, SqlServerMessages.MultipleActiveResultSets);
    }

    /// <summary>Reads the facts on an open connection and checks them.</summary>
    public static void CheckDatabase(SqlConnection connection, SqlTransaction? transaction) => Check(ReadFacts(connection, transaction));

    public static SqlServerFacts ReadFacts(SqlConnection connection, SqlTransaction? transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = FactsSql;
        using var reader = command.ExecuteReader();
        if (!reader.Read())
            throw new SpoSqlServerActivationException(SpoSqlServerActivationKind.DatabaseMissing, SqlServerMessages.DatabaseMissing);
        return new SqlServerFacts(
            reader.GetInt32(0), reader.GetInt32(1), reader.GetBoolean(2), reader.GetInt32(3), reader.GetInt32(4),
            reader.IsDBNull(5) ? null : reader.GetString(5), reader.GetInt32(6));
    }

    public static async Task<SqlServerFacts> ReadFactsAsync(SqlConnection connection, CancellationToken cancellationToken)
    {
        var command = connection.CreateCommand();
        await using (command.ConfigureAwait(false))
        {
            command.CommandText = FactsSql;
            var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    throw new SpoSqlServerActivationException(SpoSqlServerActivationKind.DatabaseMissing, SqlServerMessages.DatabaseMissing);
                return new SqlServerFacts(
                    reader.GetInt32(0), reader.GetInt32(1), reader.GetBoolean(2), reader.GetInt32(3), reader.GetInt32(4),
                    reader.IsDBNull(5) ? null : reader.GetString(5), reader.GetInt32(6));
            }
        }
    }

    /// <summary>The decision, apart from the reading, so that every case can be tested without a server.</summary>
    public static void Check(SqlServerFacts facts)
    {
        var azure = facts.EngineEdition is AzureSqlDatabase or AzureSqlManagedInstance;
        // The Azure engines report their own version numbers; they are supported by their edition.
        if (!azure && facts.MajorVersion < MinimumMajorVersion)
            throw Refused(SpoSqlServerActivationKind.ServerNotSupported, SqlServerMessages.ServerNotSupported(facts.MajorVersion, facts.EngineEdition));
        if (facts.CompatibilityLevel < MinimumCompatibilityLevel)
            throw Refused(SpoSqlServerActivationKind.CompatibilityLevelTooLow, SqlServerMessages.CompatibilityLevelTooLow(facts.CompatibilityLevel));
        if (!string.Equals(facts.Collation, RequiredCollation, StringComparison.Ordinal))
            throw Refused(SpoSqlServerActivationKind.DatabaseCollation, SqlServerMessages.DatabaseCollation(facts.Collation ?? string.Empty));
        if (!facts.ReadCommittedSnapshot)
            throw Refused(SpoSqlServerActivationKind.ReadCommittedSnapshotOff, SqlServerMessages.ReadCommittedSnapshotOff);
        if (facts.SnapshotIsolationState != SnapshotIsolationOn)
            throw Refused(SpoSqlServerActivationKind.SnapshotIsolationOff, SqlServerMessages.SnapshotIsolationOff);
        foreach (var (bit, name) in RequiredOn)
        {
            if ((facts.SessionOptions & bit) == 0)
                throw Refused(SpoSqlServerActivationKind.SessionOption, SqlServerMessages.SessionOptionOff(name));
        }
        if ((facts.SessionOptions & NumericRoundAbort) != 0)
            throw Refused(SpoSqlServerActivationKind.SessionOption, SqlServerMessages.SessionOptionOn("NUMERIC_ROUNDABORT"));
    }

    /// <summary>
    /// The model rules SQL Server adds: every <c>decimal</c> column has a declared precision of at most 28, and every key and unique
    /// index fits the index key size (<see cref="Schema.SqlServerIndexSizes"/>).
    /// </summary>
    public static void CheckModel(SchemaModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        foreach (var table in model.Tables)
        {
            foreach (var column in table.Columns)
            {
                if (column.EnumFormat.IsText() && column.EnumMembers is { } members)
                {
                    foreach (var member in members)
                    {
                        if (member.Name.Length > Schema.SqlServerIndexSizes.EnumTextLength)
                            throw Refused(SpoSqlServerActivationKind.EnumNameTooLong,
                                SqlServerMessages.EnumNameTooLong(table.Name, column.Name, Schema.SqlServerIndexSizes.EnumTextLength));
                    }
                }
                if (column.StorageType != SpoStorageType.Decimal)
                    continue;
                if (column.Precision is not { } precision)
                    throw Refused(SpoSqlServerActivationKind.DecimalPrecision, SqlServerMessages.DecimalPrecisionMissing(table.Name, column.Name));
                if (precision > MaximumDecimalPrecision)
                    throw Refused(SpoSqlServerActivationKind.DecimalPrecision, SqlServerMessages.DecimalPrecisionTooLarge(table.Name, column.Name, precision));
            }
        }
        Schema.SqlServerIndexSizes.Check(model);
    }

    private static SpoSqlServerActivationException Refused(SpoSqlServerActivationKind kind, string message) => new(kind, message);
}
