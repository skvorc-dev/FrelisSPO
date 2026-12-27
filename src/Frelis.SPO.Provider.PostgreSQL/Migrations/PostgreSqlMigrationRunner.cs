using System.Data.Common;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Npgsql;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Core.Schema;
using Frelis.SPO.Provider.PostgreSQL.Data;
using Frelis.SPO.Provider.PostgreSQL.Schema;
using Frelis.SPO.Provider.PostgreSQL.Sql;

namespace Frelis.SPO.Provider.PostgreSQL.Migrations;

/// <summary>
/// <see cref="SpoSchemaMode.Migrate"/> on PostgreSQL (D-68, MG-07): advisory lock, re-read, apply everything pending in one transaction, verify, commit.
/// </summary>
/// <remarks>
/// The lock is <c>pg_advisory_xact_lock</c> on a key derived from the history table name (so from the application prefix), released at commit
/// or rollback. <c>lock_timeout</c> bounds the wait; an expired wait fails with SPO1057. The history is read after the lock is held.
/// Foreign keys created by migrations are <c>DEFERRABLE INITIALLY IMMEDIATE</c> while model-created ones are not; the structure check
/// does not look at foreign keys and both enforce the same rule, so the difference is harmless.
/// </remarks>
internal static partial class PostgreSqlMigrationRunner
{
    private static readonly Func<string, SchemaTable, SchemaColumn, object?, DbParameter> AuditParameter =
        static (name, table, column, value) => new NpgsqlParameter(name, PostgreSqlValueConverter.ToStored(column, value, table.Name));
    public static void Migrate(NpgsqlConnection connection, SchemaModel model, ExistingColumnMap? bindings = null)
    {
        var history = model.History ?? throw new InvalidOperationException("The model has no migration history to apply.");
        // Card P1.F9.13: the collations of an empty schema are committed before the long transaction that creates it.
        try
        {
            PostgreSqlSchemaInitializer.CreateCollationsFirst(connection, model, PostgreSqlMigrationExecutor.DefaultLockTimeout);
        }
        catch (PostgresException ex) when (ex.SqlState == "55P03")
        {
            throw new SpoMigrationRunException(SpoMigrationRunKind.LockNotAcquired, innerException: ex);
        }
        var transaction = Begin(connection, history);
        List<SchemaHistoryMigration> applied = [];
        try
        {
            var existing = PostgreSqlSchemaInitializer.TableNames(connection, transaction, PostgreSqlSchemaInitializer.SchemasOf(model.Tables));
            if (existing.Count == 0)
            {
                PostgreSqlSchemaInitializer.CheckExistingViewsCore(connection, transaction, model, PostgreSqlDialect.Instance, async: false, default).GetAwaiter().GetResult();
                PostgreSqlSchemaInitializer.CreateStampedIn(connection, transaction, model, history);
                Commit(connection, transaction, history, applied);
                return;
            }
            var migrationAudit = model.MigrationAudit is null ? null : new MigrationAudit(model, existing);
            if (!existing.Contains(history.TableName))
            {
                PostgreSqlSchemaInitializer.CheckExistingViewsCore(connection, transaction, model, PostgreSqlDialect.Instance, async: false, default).GetAwaiter().GetResult();
                // Tables but no history: adopt at the declared baselines, under the lock and in this transaction (migrations.md, Baseline and adoption).
                if (history.Baselines.Count == 0)
                    throw new SpoMigrationStateException(SpoMigrationStateKind.NotUnderMigrations, history.TableName);
                var adopted = history.Adopt(existing, new Reader(connection, transaction), table =>
                {
                    if (!existing.Contains(table.Name))
                        throw new SpoSchemaMismatchException(SpoSchemaMismatchKind.MissingTable, table.Name);
                    PostgreSqlSchemaInitializer.CheckTables(connection, transaction, [table], new ExistingColumnMap());
                });
                PostgreSqlSchemaInitializer.CreateHistoryTable(connection, transaction, history);
                foreach (var record in adopted)
                {
                    PostgreSqlSchemaInitializer.InsertHistoryRow(connection, transaction, history, record);
                    migrationAudit?.Adopted(record);
                }
            }

            var rows = PostgreSqlSchemaInitializer.ReadHistoryRows(connection, transaction, history.TableName);
            var adoptedBindings = rows.Any(static row => row.Kind == "adopted") ? bindings ?? new ExistingColumnMap() : null;
            var pending = history.PlanUpgrade(rows);
            if (pending.Count == 0)
            {
                history.RequireCurrent(true, true, rows);
                // An adoption at head applied nothing, so only the baseline check ran: verify the whole model (foreign keys of tenant and
                // company mode, indexes) before stamping, as after an upgrade. A mismatch throws and the transaction rolls back.
                if (adoptedBindings is not null)
                    PostgreSqlSchemaInitializer.Verify(connection, transaction, model, adoptedBindings);
                var missingAuditTable = model.Tables.FirstOrDefault(table => table.AuditKind != AuditTableKind.None && !existing.Contains(table.Name));
                if (missingAuditTable is not null)
                    throw new SpoSchemaMismatchException(SpoSchemaMismatchKind.MissingTable, missingAuditTable.Name);
                PostgreSqlSchemaInitializer.RepairAuditGuardsCore(connection, transaction, model.Tables, async: false, default).GetAwaiter().GetResult();
                migrationAudit?.Write(connection, transaction, PostgreSqlDialect.Instance, AuditParameter);
                transaction.Commit();
                return;
            }

            foreach (var migration in pending)
            {
                PostgreSqlSchemaInitializer.RefuseSoftDeletedRows(connection, transaction, model.SoftDeleteDroppedBy(migration.Operations, history.TablePrefix));
                var clock = Stopwatch.StartNew();
                try
                {
                    PostgreSqlMigrationExecutor.Apply(connection, transaction, migration.Operations, history.TablePrefix, tenantColumn: model.TenantColumn, companyColumn: model.CompanyColumn);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    throw new SpoMigrationRunException(SpoMigrationRunKind.MigrationFailed, migration.Stream, migration.Version, migration.Name, ex);
                }
                var record = history.RecordFor(migration, clock.ElapsedMilliseconds);
                PostgreSqlSchemaInitializer.InsertHistoryRow(connection, transaction, history, record);
                migrationAudit?.Applied(record, PostgreSqlSchemaInitializer.TableNames(connection, transaction, PostgreSqlSchemaInitializer.SchemasOf(model.Tables)));
                applied.Add(migration);
            }

            // Verify: the migrations must have produced the model, or nothing commits (migrations.md, Applying an upgrade, step 6).
            PostgreSqlSchemaInitializer.Verify(connection, transaction, model, adoptedBindings);
            PostgreSqlSchemaInitializer.RepairAuditGuardsCore(connection, transaction, model.Tables, async: false, default).GetAwaiter().GetResult();
            foreach (var (stream, version, hash) in history.Restamps(PostgreSqlSchemaInitializer.ReadHistoryRows(connection, transaction, history.TableName)))
                Restamp(connection, transaction, history, stream, version, hash);
            history.RequireCurrent(true, true, PostgreSqlSchemaInitializer.ReadHistoryRows(connection, transaction, history.TableName));
            migrationAudit?.Write(connection, transaction, PostgreSqlDialect.Instance, AuditParameter);
            Commit(connection, transaction, history, applied);
        }
        finally
        {
            transaction.Dispose();
        }
    }

    private static void Restamp(NpgsqlConnection connection, NpgsqlTransaction transaction, SchemaHistory history, string stream, long version, string hash)
    {
        var dialect = PostgreSqlDialect.Instance;
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"UPDATE {dialect.QuoteIdentifier(history.TableName)} SET {dialect.QuoteIdentifier("model_hash")} = $1 " +
            $"WHERE {dialect.QuoteIdentifier("stream")} = $2 AND {dialect.QuoteIdentifier("version")} = $3";
        command.Parameters.Add(new NpgsqlParameter { Value = hash });
        command.Parameters.Add(new NpgsqlParameter { Value = stream });
        command.Parameters.Add(new NpgsqlParameter { Value = version });
        command.ExecuteNonQuery();
    }

    /// <summary>Under the same lock, sets the stored checksum of one applied migration to the registered one.</summary>
    public static void RepairChecksum(NpgsqlConnection connection, SchemaModel model, string stream, long version)
    {
        var history = model.History ?? throw new InvalidOperationException("The model has no migration history.");
        var migration = history.Migrations.FirstOrDefault(m => m.Stream == stream && m.Version == version)
            ?? throw new InvalidOperationException("The migration is not registered.");
        var dialect = PostgreSqlDialect.Instance;
        using var transaction = Begin(connection, history);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"UPDATE {dialect.QuoteIdentifier(history.TableName)} SET {dialect.QuoteIdentifier("checksum")} = $1 " +
            $"WHERE {dialect.QuoteIdentifier("stream")} = $2 AND {dialect.QuoteIdentifier("version")} = $3 AND {dialect.QuoteIdentifier("kind")} = 'migration'";
        command.Parameters.Add(new NpgsqlParameter { Value = migration.Checksum });
        command.Parameters.Add(new NpgsqlParameter { Value = stream });
        command.Parameters.Add(new NpgsqlParameter { Value = version });
        if (command.ExecuteNonQuery() != 1)
            throw new InvalidOperationException("The database has no applied row for this migration.");
        transaction.Commit();
    }

    // The foreign version table is only read; the command is the application's constant text (a documented trust boundary).
    private sealed class Reader(NpgsqlConnection connection, NpgsqlTransaction transaction) : ISpoAdoptionReader
    {
        public string? ReadText(string sql)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(sql);
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = sql;
            return command.ExecuteScalar() switch
            {
                null or DBNull => null,
                var value => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture),
            };
        }
    }

    /// <summary>Reads the tables and history rows in a transaction that is rolled back; it takes no lock and changes nothing.</summary>
    public static MigrationDatabaseState ReadState(NpgsqlConnection connection, SchemaModel model)
    {
        var history = model.History ?? throw new InvalidOperationException("The model has no migration history.");
        using var transaction = connection.BeginTransaction();
        var existing = PostgreSqlSchemaInitializer.TableNames(connection, transaction, PostgreSqlSchemaInitializer.SchemasOf(model.Tables));
        var exists = existing.Contains(history.TableName);
        return new MigrationDatabaseState(existing.Count > 0, exists,
            exists ? PostgreSqlSchemaInitializer.ReadHistoryRows(connection, transaction, history.TableName) : []);
    }

    /// <summary>
    /// Replays every registered migration on an empty database, then checks the structure with the <c>CheckOnly</c> rules (MG-08). No
    /// history table is written. Foreign keys are not compared, so a deferrable migration key does not count as a difference.
    /// </summary>
    public static void Replay(NpgsqlConnection connection, SchemaModel model)
    {
        var history = model.History ?? throw new InvalidOperationException("The model has no migration history to replay.");
        using var transaction = connection.BeginTransaction();
        if (PostgreSqlSchemaInitializer.TableNames(connection, transaction).Count > 0)
            throw new InvalidOperationException("The replay needs an empty database.");
        foreach (var migration in history.Migrations)
        {
            try
            {
                PostgreSqlMigrationExecutor.Apply(connection, transaction, migration.Operations, history.TablePrefix, tenantColumn: model.TenantColumn, companyColumn: model.CompanyColumn);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                throw new SpoMigrationRunException(SpoMigrationRunKind.MigrationFailed, migration.Stream, migration.Version, migration.Name, ex);
            }
        }
        var differences = PostgreSqlSchemaInitializer.TableDifferences(connection, transaction, model.Tables);
        if (differences.Count > 0)
            throw new SpoSchemaMismatchException(differences);
        PostgreSqlSchemaInitializer.RepairAuditGuardsCore(connection, transaction, model.Tables, async: false, default).GetAwaiter().GetResult();
        transaction.Commit();
    }

    private static NpgsqlTransaction Begin(NpgsqlConnection connection, SchemaHistory history)
    {
        var transaction = connection.BeginTransaction();
        try
        {
            var milliseconds = (int)PostgreSqlMigrationExecutor.DefaultLockTimeout.TotalMilliseconds;
            using (var timeout = connection.CreateCommand())
            {
                timeout.Transaction = transaction;
                timeout.CommandText = $"SET LOCAL lock_timeout = '{milliseconds}ms'";
                timeout.ExecuteNonQuery();
            }
            using var lockCommand = connection.CreateCommand();
            lockCommand.Transaction = transaction;
            lockCommand.CommandText = "SELECT pg_advisory_xact_lock($1)";
            lockCommand.Parameters.Add(new NpgsqlParameter { Value = LockKey(connection, transaction, history.TableName) });
            lockCommand.ExecuteNonQuery();
            return transaction;
        }
        catch (PostgresException ex) when (ex.SqlState == "55P03")
        {
            transaction.Dispose();
            throw new SpoMigrationRunException(SpoMigrationRunKind.LockNotAcquired, innerException: ex);
        }
        catch
        {
            transaction.Dispose();
            throw;
        }
    }

    // A stable 64-bit key per history table, so applications with different prefixes in one database do not block each other.
    // The schema is part of the key: advisory locks are per database, and the same history table name in another schema is another history.
    internal static long LockKey(NpgsqlConnection connection, NpgsqlTransaction? transaction, string historyTable)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT current_schema()";
        var schema = Convert.ToString(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
        return BitConverter.ToInt64(SHA256.HashData(Encoding.UTF8.GetBytes("Frelis.SPO.migrations:" + schema + ":" + historyTable)), 0);
    }

    // A failed commit leaves the outcome open: read the history back on the same connection; if that is impossible the outcome is uncertain (D-29).
    private static void Commit(NpgsqlConnection connection, NpgsqlTransaction transaction, SchemaHistory history, IReadOnlyList<SchemaHistoryMigration> applied)
    {
        try
        {
            transaction.Commit();
        }
        catch (Exception ex)
        {
            try
            {
                transaction.Dispose();
                var rows = PostgreSqlSchemaInitializer.ReadHistoryRows(connection, null, history.TableName);
                if (rows.Count > 0 && applied.All(m => rows.Any(r => r.Stream == m.Stream && r.Version == m.Version && r.Checksum == m.Checksum)))
                    return;
            }
            catch (Exception)
            {
                throw new SpoMigrationRunException(SpoMigrationRunKind.OutcomeUncertain, innerException: ex);
            }
            var first = applied.FirstOrDefault();
            throw new SpoMigrationRunException(SpoMigrationRunKind.MigrationFailed, first?.Stream, first?.Version, first?.Name, ex);
        }
    }
}
