using Npgsql;
using NpgsqlTypes;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Provider.PostgreSQL.Resources;
using Frelis.SPO.Provider.PostgreSQL.Sql;

namespace Frelis.SPO.Provider.PostgreSQL.Schema;

/// <summary>
/// Creates a missing PostgreSQL database in <c>CreateOrCheck</c> and <c>Migrate</c> modes (card P1.F12.17).
/// An existing database is never altered, and encoding/collation stay the server defaults.
/// </summary>
/// <remarks>
/// Connects to the configured maintenance database (default <c>postgres</c>) with the target connection string's credentials and
/// validates the target database name with <see cref="PostgreSqlDialect.QuoteIdentifier"/> before any connection or statement runs.
/// </remarks>
internal static class PostgreSqlDatabaseCreator
{
    internal const string DefaultMaintenanceDatabase = "postgres";

    internal static bool IsDatabaseMissing(PostgresException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return string.Equals(exception.SqlState, PostgresErrorCodes.InvalidCatalogName, StringComparison.Ordinal);
    }

    internal static (string Name, string QuotedName) ValidateTargetDatabaseName(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        var builder = new NpgsqlConnectionStringBuilder(connectionString);
        var name = builder.Database;
        try
        {
            return (name!, PostgreSqlDialect.Instance.QuoteIdentifier(name ?? string.Empty));
        }
        catch (ArgumentException ex)
        {
            throw new SpoModelException(SpoModelException.InvalidName, PostgreSqlMessages.DatabaseNameInvalid(PostgreSqlDialect.IdentifierLimit), ex);
        }
    }

    /// <summary>Creates the database named in <paramref name="connectionString"/> if missing. True when this call created it.</summary>
    internal static bool CreateIfMissing(string connectionString, string maintenanceDatabase) =>
        CreateIfMissingCore(connectionString, maintenanceDatabase, async: false, default).GetAwaiter().GetResult();

    /// <summary>Async twin of <see cref="CreateIfMissing"/>.</summary>
    internal static Task<bool> CreateIfMissingAsync(string connectionString, string maintenanceDatabase, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return CreateIfMissingCore(connectionString, maintenanceDatabase, async: true, cancellationToken);
    }

    private static async Task<bool> CreateIfMissingCore(string connectionString, string maintenanceDatabase, bool async, CancellationToken cancellationToken)
    {
        var (name, quotedName) = ValidateTargetDatabaseName(connectionString);
        ArgumentException.ThrowIfNullOrWhiteSpace(maintenanceDatabase);

        // Pooling off so no idle session stays open on the maintenance database; SearchPath cleared because the target schema may not exist there.
        var maintenance = new NpgsqlConnectionStringBuilder(connectionString)
        {
            Database = maintenanceDatabase,
            Pooling = false,
            SearchPath = null,
        };

        var connection = new NpgsqlConnection(maintenance.ConnectionString);
        await using (connection.ConfigureAwait(false))
        {
            if (async)
                await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            else
                connection.Open();

            var exists = connection.CreateCommand();
            await using (exists.ConfigureAwait(false))
            {
                exists.CommandText = "SELECT 1 FROM pg_database WHERE datname = @name";
                exists.Parameters.Add(new NpgsqlParameter("@name", NpgsqlDbType.Text) { Value = name });
                var found = async
                    ? await exists.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false)
                    : exists.ExecuteScalar();
                if (found is not (null or DBNull))
                    return false;
            }

            var create = connection.CreateCommand();
            await using (create.ConfigureAwait(false))
            {
                create.CommandText = "CREATE DATABASE " + quotedName;
                try
                {
                    if (async)
                        await create.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                    else
                        create.ExecuteNonQuery();
                    return true;
                }
                catch (PostgresException ex) when (IsAlreadyExists(ex))
                {
                    // Another instance created it between the check and CREATE DATABASE: it is there now and checked normally.
                    return false;
                }
                catch (PostgresException ex) when (IsPermissionDenied(ex))
                {
                    throw new SpoModelException(SpoModelException.DatabaseCreateDenied, PostgreSqlMessages.DatabaseCreateDenied(name), ex);
                }
            }
        }
    }

    private static bool IsAlreadyExists(PostgresException exception) =>
        string.Equals(exception.SqlState, PostgresErrorCodes.DuplicateDatabase, StringComparison.Ordinal)
        || string.Equals(exception.SqlState, PostgresErrorCodes.UniqueViolation, StringComparison.Ordinal);

    private static bool IsPermissionDenied(PostgresException exception) =>
        string.Equals(exception.SqlState, PostgresErrorCodes.InsufficientPrivilege, StringComparison.Ordinal);
}
