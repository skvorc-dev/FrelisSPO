using System.Data.Common;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.SqlClient;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Core.Schema;
using Frelis.SPO.Provider.SqlServer.Data;
using Frelis.SPO.Provider.SqlServer.Schema;
using Frelis.SPO.Provider.SqlServer.Sql;

namespace Frelis.SPO.Provider.SqlServer.Migrations;

/// <summary>
/// <see cref="SpoSchemaMode.Migrate"/> on SQL Server (D-68, MG-07, card P1.F12.6): application lock, re-read, apply everything pending
/// in one transaction, verify, commit.
/// </summary>
/// <remarks>
/// The lock is an application lock (<c>sp_getapplock</c>) owned by the transaction, on a name derived from the schema and the history
/// table name (so from the application prefix); it is released at commit or rollback. Its timeout bounds the wait; an expired wait
/// fails with SPO1057. The history is read after the lock is held. DDL is transactional on SQL Server, so an upgrade that fails
/// leaves the schema as it was.
/// </remarks>
internal static partial class SqlServerMigrationRunner
{

    private static readonly Func<string, SchemaTable, SchemaColumn, object?, DbParameter> AuditParameter =
        static (name, table, column, value) =>
        {
            var length = SqlServerParameters.TextLength(table, column);
            var parameter = SqlServerParameters.Create(name, column, length);
            parameter.Value = SqlServerValueConverter.ToStored(column, value, table.Name, length);
            return parameter;
        };
    public static void Migrate(SqlConnection connection, SchemaModel model, SqlServerDialect dialect, bool canRetry = true,
        ExistingColumnMap? bindings = null)
    {
        var history = model.History ?? throw new InvalidOperationException("The model has no migration history to apply.");
        RunWithDeadlockRetry(canRetry, _ =>
        {
            bindings?.Clear();
            MigrateOnce(connection, model, history, dialect, bindings);
        });
    }

    internal static void RunWithDeadlockRetry(bool canRetry, Action<int> run, Action<int>? pause = null)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                run(attempt);
                return;
            }
            catch (Exception ex) when (IsMigrationDeadlock(ex))
            {
                if (!canRetry || attempt > SqlServerSchemaInitializer.CatalogReadRetries)
                {
                    if (ex is Frelis.SPO.Abstractions.Exceptions.SpoDeadlockException)
                        throw;
                    throw new Frelis.SPO.Abstractions.Exceptions.SpoDeadlockException(ex);
                }
            }
            if (pause is not null)
                pause(attempt);
            else
                Thread.Sleep(SqlServerSchemaInitializer.CatalogRetryDelay(attempt, Random.Shared.NextDouble()));
        }
    }

    private static bool IsMigrationDeadlock(Exception ex)
    {
        for (var current = ex; current is not null; current = current.InnerException)
        {
            if (current is Frelis.SPO.Abstractions.Exceptions.SpoDeadlockException || SqlServerSchemaInitializer.IsDeadlockVictim(current))
                return true;
        }
        return false;
    }

    private static void MigrateOnce(SqlConnection connection, SchemaModel model, SchemaHistory history, SqlServerDialect dialect, ExistingColumnMap? bindings)
    {
        var transaction = Begin(connection, history, dialect);
        List<SchemaHistoryMigration> applied = [];
        try
        {
            var existing = SqlServerSchemaInitializer.TableNames(dialect, connection, transaction);
            if (existing.Count == 0)
            {
                SqlServerSchemaInitializer.CheckExistingViewsCore(connection, transaction, model, dialect, async: false, default).GetAwaiter().GetResult();
                SqlServerSchemaInitializer.CreateStampedIn(dialect, connection, transaction, model, history);
                Commit(connection, transaction, history, applied, dialect);
                return;
            }
            var migrationAudit = model.MigrationAudit is null ? null : new MigrationAudit(model, existing);
            if (!existing.Contains(history.TableName))
            {
                SqlServerSchemaInitializer.CheckExistingViewsCore(connection, transaction, model, dialect, async: false, default).GetAwaiter().GetResult();
                // Tables but no history: adopt at the declared baselines, under the lock and in this transaction (migrations.md, Baseline and adoption).
                if (history.Baselines.Count == 0)
                    throw new SpoMigrationStateException(SpoMigrationStateKind.NotUnderMigrations, history.TableName);
                var adopted = history.Adopt(existing, new Reader(connection, transaction), table =>
                {
                    if (!existing.Contains(table.Name))
                        throw new SpoSchemaMismatchException(SpoSchemaMismatchKind.MissingTable, table.Name);
                    SqlServerSchemaInitializer.CheckTables(dialect, connection, transaction, [table], new ExistingColumnMap());
                });
                SqlServerSchemaInitializer.CreateHistoryTable(dialect, connection, transaction, history);
                foreach (var record in adopted)
                {
                    SqlServerSchemaInitializer.InsertHistoryRow(dialect, connection, transaction, history, record);
                    migrationAudit?.Adopted(record);
                }
            }

            var rows = SqlServerSchemaInitializer.ReadHistoryRows(dialect, connection, transaction, history.TableName);
            var adoptedBindings = rows.Any(static row => row.Kind == "adopted") ? bindings ?? new ExistingColumnMap() : null;
            var pending = history.PlanUpgrade(rows);
            if (pending.Count == 0)
            {
                history.RequireCurrent(true, true, rows);
                // An adoption at head applied nothing, so only the baseline check ran: verify the whole model (foreign keys of tenant and
                // company mode, indexes) before stamping, as after an upgrade. A mismatch throws and the transaction rolls back.
                if (adoptedBindings is not null)
                    SqlServerSchemaInitializer.Verify(dialect, connection, transaction, model, adoptedBindings);
                var missingAuditTable = model.Tables.FirstOrDefault(table => table.AuditKind != AuditTableKind.None && !existing.Contains(table.Name));
                if (missingAuditTable is not null)
                    throw new SpoSchemaMismatchException(SpoSchemaMismatchKind.MissingTable, missingAuditTable.Name);
                SqlServerSchemaInitializer.RepairAuditGuardsCore(connection, transaction, dialect, model.Tables, async: false, default).GetAwaiter().GetResult();
                migrationAudit?.Write(connection, transaction, dialect, AuditParameter);
                transaction.Commit();
                return;
            }

            foreach (var migration in pending)
            {
                SqlServerSchemaInitializer.RefuseSoftDeletedRows(dialect, connection, transaction, model.SoftDeleteDroppedBy(migration.Operations, history.TablePrefix));
                var clock = Stopwatch.StartNew();
                try
                {
                    SqlServerMigrationExecutor.Apply(connection, transaction, migration.Operations, dialect, history.TablePrefix, model: model);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    throw new SpoMigrationRunException(SpoMigrationRunKind.MigrationFailed, migration.Stream, migration.Version, migration.Name, ex);
                }
                var record = history.RecordFor(migration, clock.ElapsedMilliseconds);
                SqlServerSchemaInitializer.InsertHistoryRow(dialect, connection, transaction, history, record);
                migrationAudit?.Applied(record, SqlServerSchemaInitializer.TableNames(dialect, connection, transaction));
                applied.Add(migration);
            }

            // Verify: the migrations must have produced the model, or nothing commits (migrations.md, Applying an upgrade, step 6).
            SqlServerSchemaInitializer.Verify(dialect, connection, transaction, model, adoptedBindings);
            SqlServerSchemaInitializer.RepairAuditGuardsCore(connection, transaction, dialect, model.Tables, async: false, default).GetAwaiter().GetResult();
            foreach (var (stream, version, hash) in history.Restamps(SqlServerSchemaInitializer.ReadHistoryRows(dialect, connection, transaction, history.TableName)))
                Restamp(connection, transaction, history, stream, version, hash, dialect);
            history.RequireCurrent(true, true, SqlServerSchemaInitializer.ReadHistoryRows(dialect, connection, transaction, history.TableName));
            migrationAudit?.Write(connection, transaction, dialect, AuditParameter);
            Commit(connection, transaction, history, applied, dialect);
        }
        finally
        {
            transaction.Dispose();
        }
    }

    private static void Restamp(SqlConnection connection, SqlTransaction transaction, SchemaHistory history, string stream, long version, string hash,
        SqlServerDialect dialect)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"UPDATE {dialect.QuoteTable(history.TableName)} SET {dialect.QuoteIdentifier("model_hash")} = @p0 " +
            $"WHERE {dialect.QuoteIdentifier("stream")} = @p1 AND {dialect.QuoteIdentifier("version")} = @p2";
        command.Parameters.Add(new SqlParameter("@p0", System.Data.SqlDbType.NVarChar, -1) { Value = hash });
        command.Parameters.Add(new SqlParameter("@p1", System.Data.SqlDbType.NVarChar, SqlServerSchemaInitializer.HistoryKeyLength) { Value = stream });
        command.Parameters.Add(new SqlParameter("@p2", System.Data.SqlDbType.BigInt) { Value = version });
        command.ExecuteNonQuery();
    }

    /// <summary>Under the same lock, sets the stored checksum of one applied migration to the registered one.</summary>
    public static void RepairChecksum(SqlConnection connection, SchemaModel model, string stream, long version, SqlServerDialect dialect)
    {
        var history = model.History ?? throw new InvalidOperationException("The model has no migration history.");
        var migration = history.Migrations.FirstOrDefault(m => m.Stream == stream && m.Version == version)
            ?? throw new InvalidOperationException("The migration is not registered.");
        RunWithDeadlockRetry(canRetry: true, _ =>
        {
            using var transaction = Begin(connection, history, dialect);
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"UPDATE {dialect.QuoteTable(history.TableName)} SET {dialect.QuoteIdentifier("checksum")} = @p0 " +
                $"WHERE {dialect.QuoteIdentifier("stream")} = @p1 AND {dialect.QuoteIdentifier("version")} = @p2 AND {dialect.QuoteIdentifier("kind")} = N'migration'";
            command.Parameters.Add(new SqlParameter("@p0", System.Data.SqlDbType.NVarChar, -1) { Value = migration.Checksum });
            command.Parameters.Add(new SqlParameter("@p1", System.Data.SqlDbType.NVarChar, SqlServerSchemaInitializer.HistoryKeyLength) { Value = stream });
            command.Parameters.Add(new SqlParameter("@p2", System.Data.SqlDbType.BigInt) { Value = version });
            if (command.ExecuteNonQuery() != 1)
                throw new InvalidOperationException("The database has no applied row for this migration.");
            transaction.Commit();
        });
    }

    // The foreign version table is only read; the command is the application's constant text (a documented trust boundary).
    private sealed class Reader(SqlConnection connection, SqlTransaction transaction) : ISpoAdoptionReader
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
    public static MigrationDatabaseState ReadState(SqlConnection connection, SchemaModel model, SqlServerDialect dialect)
    {
        var history = model.History ?? throw new InvalidOperationException("The model has no migration history.");
        return SqlServerSchemaInitializer.RetryCatalogReadAsync(async: false, canRetry: true, _ =>
        {
            var priorityLowered = false;
            using var transaction = connection.BeginTransaction();
            try
            {
                SqlServerSchemaInitializer.SetDeadlockPriority(connection, transaction, low: true);
                priorityLowered = true;
                var existing = SqlServerSchemaInitializer.TableNames(dialect, connection, transaction);
                var exists = existing.Contains(history.TableName);
                var rows = exists ? SqlServerSchemaInitializer.ReadHistoryRows(dialect, connection, transaction, history.TableName) : [];
                SqlServerSchemaInitializer.SetDeadlockPriority(connection, transaction, low: false);
                priorityLowered = false;
                return Task.FromResult(new MigrationDatabaseState(existing.Count > 0, exists, rows));
            }
            finally
            {
                transaction.Dispose();
                if (priorityLowered)
                    SqlServerSchemaInitializer.TryRestoreDeadlockPriority(connection);
            }
        }, default).GetAwaiter().GetResult();
    }

    /// <summary>
    /// Replays every registered migration on an empty database, then checks the structure with the <c>CheckOnly</c> rules (MG-08). No
    /// history table is written. Foreign keys are not compared, so a deferrable migration key does not count as a difference.
    /// </summary>
    public static void Replay(SqlConnection connection, SchemaModel model, SqlServerDialect dialect, bool canRetry = true)
    {
        var history = model.History ?? throw new InvalidOperationException("The model has no migration history to replay.");
        RunWithDeadlockRetry(canRetry, _ =>
        {
            using var transaction = connection.BeginTransaction();
            if (SqlServerSchemaInitializer.TableNames(dialect, connection, transaction).Count > 0)
                throw new InvalidOperationException("The replay needs an empty database.");
            foreach (var migration in history.Migrations)
            {
                try
                {
                    SqlServerMigrationExecutor.Apply(connection, transaction, migration.Operations, dialect, history.TablePrefix, model: model);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    throw new SpoMigrationRunException(SpoMigrationRunKind.MigrationFailed, migration.Stream, migration.Version, migration.Name, ex);
                }
            }
            var differences = SqlServerSchemaInitializer.TableDifferences(dialect, connection, transaction, model.Tables);
            if (differences.Count > 0)
                throw new SpoSchemaMismatchException(differences);
            SqlServerSchemaInitializer.RepairAuditGuardsCore(connection, transaction, dialect, model.Tables, async: false, default).GetAwaiter().GetResult();
            transaction.Commit();
        });
    }

    // The lock is an application lock owned by the transaction: it is released with the commit or the rollback, never left behind.
    // Its return value is checked: 0 and 1 mean granted; a timeout, a cancellation or a deadlock mean it was not.
    private static SqlTransaction Begin(SqlConnection connection, SchemaHistory history, SqlServerDialect dialect)
    {
        var transaction = connection.BeginTransaction();
        try
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText =
                "DECLARE @spo_result int; " +
                "EXEC @spo_result = sp_getapplock @Resource = @resource, @LockMode = N'Exclusive', @LockOwner = N'Transaction', @LockTimeout = @timeout; " +
                "SELECT @spo_result";
            command.Parameters.Add(new SqlParameter("@resource", System.Data.SqlDbType.NVarChar, 255) { Value = LockName(dialect, history.TableName) });
            command.Parameters.Add(new SqlParameter("@timeout", System.Data.SqlDbType.Int) { Value = (int)SqlServerMigrationExecutor.DefaultLockTimeout.TotalMilliseconds });
            var result = Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
            if (result < 0)
                throw new SpoMigrationRunException(SpoMigrationRunKind.LockNotAcquired);
            return transaction;
        }
        catch
        {
            transaction.Dispose();
            throw;
        }
    }

    // A stable name per schema and history table, so applications with different prefixes or schemas in one database do not block
    // each other. Application locks are per database. The name is a hash, so it fits the 255 characters a lock name may have.
    internal static string LockName(SqlServerDialect dialect, string historyTable) =>
        "spo_migrations_" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("Frelis.SPO.migrations:" + dialect.SchemaName + ":" + historyTable)), 0, 16);

    // A failed commit leaves the outcome open: read the history back on the same connection; if that is impossible the outcome is uncertain (D-29).
    private static void Commit(SqlConnection connection, SqlTransaction transaction, SchemaHistory history, IReadOnlyList<SchemaHistoryMigration> applied, SqlServerDialect dialect)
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
                var rows = SqlServerSchemaInitializer.ReadHistoryRows(dialect, connection, null, history.TableName);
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
