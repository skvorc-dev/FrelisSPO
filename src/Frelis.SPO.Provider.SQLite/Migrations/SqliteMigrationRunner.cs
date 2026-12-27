using System.Data.Common;
using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Core.Schema;
using Frelis.SPO.Provider.SQLite.Data;
using Frelis.SPO.Provider.SQLite.Schema;
using Frelis.SPO.Provider.SQLite.Sql;

namespace Frelis.SPO.Provider.SQLite.Migrations;

/// <summary>
/// <see cref="SpoSchemaMode.Migrate"/> on SQLite (D-68, MG-07): lock, re-read, apply everything pending in one transaction, verify, commit.
/// </summary>
/// <remarks>
/// The lock is the database write lock of <c>BEGIN IMMEDIATE</c>; a second process waits for the busy timeout and then fails with SPO1057.
/// The history is read after the lock is held, so a process that waited finds nothing pending. Any failure rolls back the whole upgrade.
/// </remarks>
internal static partial class SqliteMigrationRunner
{
    /// <summary>
    /// Test seam (card P1.F9.10): when a test sets it in its async flow, the upgrade calls it after every statement it runs, after every
    /// history row, just before the commit and just after it, with the connection and the name of the point. A test throws there to play a failure, or copies
    /// the database files to play a killed process. Null in an application.
    /// </summary>
    internal static readonly AsyncLocal<Action<SqliteConnection, string>?> Interrupt = new();

    private static readonly Func<string, SchemaTable, SchemaColumn, object?, DbParameter> AuditParameter =
        static (name, table, column, value) => new SqliteParameter(name, SqliteValueConverter.ToStored(column, value, table.Name));

    public static void Migrate(SqliteConnection connection, SchemaModel model, ExistingColumnMap? bindings = null)
    {
        var history = model.History ?? throw new InvalidOperationException("The model has no migration history to apply.");
        var disableForeignKeys = false;
        while (true)
        {
            using var keys = SqliteMigrationExecutor.ForeignKeysOff(connection, disableForeignKeys);
            if (TryMigrate(connection, model, bindings, history, disableForeignKeys))
                return;

            // SQLite changes this setting only outside a transaction. The attempt made no changes, and the next
            // one re-reads history under a fresh write lock in case another application migrated in between.
            disableForeignKeys = !disableForeignKeys;
        }
    }

    private static bool TryMigrate(SqliteConnection connection, SchemaModel model, ExistingColumnMap? bindings,
        SchemaHistory history, bool disableForeignKeys)
    {
        var dialect = SqliteDialect.Instance;
        var interrupt = Interrupt.Value;
        var transaction = Begin(connection);
        List<SchemaHistoryMigration> applied = [];
        try
        {
            var existing = SqliteSchemaInitializer.TableNames(connection, transaction, dialect);
            if (existing.Count == 0)
            {
                if (disableForeignKeys)
                    return false;
                SqliteSchemaInitializer.CheckExistingViews(connection, transaction, model, dialect);
                foreach (var (sql, point) in InstallStatements(model))
                {
                    SqliteSchemaInitializer.Execute(connection, transaction, sql);
                    if (point is not null)
                        interrupt?.Invoke(connection, point);
                }
                SqliteSchemaInitializer.Execute(connection, transaction, dialect.RenderCreateTable(history.Table));
                foreach (var record in history.InstallRecords())
                    SqliteSchemaInitializer.InsertHistoryRow(connection, transaction, history, record, dialect);
                Text.SqliteCollationVersions.Record(connection, transaction, Text.SqliteCollationVersions.Used(model));
                interrupt?.Invoke(connection, "commit");
                Commit(connection, transaction, history, applied);
                interrupt?.Invoke(connection, "committed");
                return true;
            }
            var migrationAudit = model.MigrationAudit is null ? null : new MigrationAudit(model, existing);
            IReadOnlyList<SchemaHistoryRecord>? adopted = null;
            if (!existing.Contains(history.TableName))
            {
                SqliteSchemaInitializer.CheckExistingViews(connection, transaction, model, dialect);
                // Tables but no history: adopt at the declared baselines, under the lock and in this transaction (migrations.md, Baseline and adoption).
                if (history.Baselines.Count == 0)
                    throw new SpoMigrationStateException(SpoMigrationStateKind.NotUnderMigrations, history.TableName);
                adopted = history.Adopt(existing, new Reader(connection, transaction), table =>
                {
                    if (!existing.Contains(table.Name))
                        throw new SpoSchemaMismatchException(SpoSchemaMismatchKind.MissingTable, table.Name);
                    SqliteSchemaInitializer.Check(connection, transaction, table, SpoSchemaMode.CheckOnly, dialect, new ExistingColumnMap());
                });
            }

            var rows = adopted is null
                ? SqliteSchemaInitializer.ReadHistoryRows(connection, transaction, history.TableName, dialect)
                : adopted.Select(SchemaScriptPlan.Row).ToList();
            var pending = history.PlanUpgrade(rows);
            if (disableForeignKeys != SqliteMigrationExecutor.NeedsForeignKeysOff(pending.SelectMany(static migration => migration.Operations)))
                return false;

            if (adopted is not null)
            {
                SqliteSchemaInitializer.Execute(connection, transaction, dialect.RenderCreateTable(history.Table));
                foreach (var record in adopted)
                {
                    SqliteSchemaInitializer.InsertHistoryRow(connection, transaction, history, record, dialect);
                    migrationAudit?.Adopted(record);
                }
            }
            var adoptedBindings = rows.Any(static row => row.Kind == "adopted") ? bindings ?? new ExistingColumnMap() : null;
            if (pending.Count == 0)
            {
                history.RequireCurrent(true, true, rows);
                // An adoption at head applied nothing, so the baseline check above is all that ran: verify the whole model (foreign keys of
                // tenant and company mode, indexes) before stamping, as after an upgrade. A mismatch throws and the transaction rolls back.
                if (adoptedBindings is not null)
                    VerifyModel(connection, transaction, model, dialect, adoptedBindings);
                CheckCollationVersions(connection, transaction, model);
                migrationAudit?.Write(connection, transaction, dialect, AuditParameter);
                transaction.Commit();
                return true;
            }

            foreach (var migration in pending)
            {
                SqliteSchemaInitializer.RefuseSoftDeletedRows(connection, transaction, model.SoftDeleteDroppedBy(migration.Operations, history.TablePrefix));
                var clock = Stopwatch.StartNew();
                try
                {
                    var point = interrupt is null ? null : string.Create(System.Globalization.CultureInfo.InvariantCulture, $"statement:{migration.Stream}:{migration.Version}");
                    SqliteMigrationExecutor.Apply(connection, transaction, migration.Operations, history.TablePrefix, tenantColumn: model.TenantColumn, companyColumn: model.CompanyColumn,
                        afterStatement: point is null ? null : () => interrupt!(connection, point)); // Safe: a point is named only with a hook.
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    throw new SpoMigrationRunException(SpoMigrationRunKind.MigrationFailed, migration.Stream, migration.Version, migration.Name, ex);
                }
                var record = history.RecordFor(migration, clock.ElapsedMilliseconds);
                SqliteSchemaInitializer.InsertHistoryRow(connection, transaction, history, record, dialect);
                migrationAudit?.Applied(record, SqliteSchemaInitializer.TableNames(connection, transaction, dialect));
                applied.Add(migration);
                interrupt?.Invoke(connection, string.Create(System.Globalization.CultureInfo.InvariantCulture, $"recorded:{migration.Stream}:{migration.Version}"));
            }

            // Verify: the migrations must have produced the model, or nothing commits (migrations.md, Applying an upgrade, step 6).
            VerifyModel(connection, transaction, model, dialect, adoptedBindings);
            foreach (var (stream, version, hash) in history.Restamps(SqliteSchemaInitializer.ReadHistoryRows(connection, transaction, history.TableName, dialect)))
            {
                Restamp(connection, transaction, history, stream, version, hash);
                interrupt?.Invoke(connection, "restamp:" + stream);
            }
            history.RequireCurrent(true, true, SqliteSchemaInitializer.ReadHistoryRows(connection, transaction, history.TableName, dialect));
            CheckCollationVersions(connection, transaction, model);
            migrationAudit?.Write(connection, transaction, dialect, AuditParameter);
            interrupt?.Invoke(connection, "commit");
            Commit(connection, transaction, history, applied);
            interrupt?.Invoke(connection, "committed");
            return true;
        }
        finally
        {
            transaction.Dispose();
        }
    }

    internal static void VerifyModel(SqliteConnection connection, SqliteTransaction transaction, SchemaModel model, SqliteDialect dialect,
        ExistingColumnMap? bindings)
    {
        var tables = SqliteSchemaInitializer.TableNames(connection, transaction, dialect);
        var differences = new List<SpoSchemaDifference>();
        foreach (var table in model.Tables)
        {
            if (!tables.Contains(table.Name))
                differences.Add(new SpoSchemaDifference(SpoSchemaMismatchKind.MissingTable, table.Name));
            else
                // In tenant mode the composite foreign keys are what keeps a reference inside its tenant, so they are compared too.
                differences.AddRange(SqliteSchemaInitializer.Differences(connection, transaction, table, SpoSchemaMode.CheckOnly, dialect, SchemaForeignKeyCheck.Applies(model.Tables), bindings));
        }
        SqliteSchemaInitializer.CollectViewDifferences(connection, transaction, model, dialect, differences);
        if (differences.Count > 0)
            throw new SpoSchemaMismatchException(differences);
    }

    // D-154: as at the schema check, an index of a collation whose data changed (or was never recorded, as for a column a migration just
    // added) is rebuilt and the version recorded, in the upgrade's transaction.
    private static void CheckCollationVersions(SqliteConnection connection, SqliteTransaction transaction, SchemaModel model)
    {
        var differences = new List<SpoSchemaDifference>();
        Text.SqliteCollationVersions.Check(connection, transaction, Text.SqliteCollationVersions.Used(model), SpoSchemaMode.Migrate, differences);
        if (differences.Count > 0)
            throw new SpoSchemaMismatchException(differences);
    }

    /// <summary>
    /// Replays every registered migration on an empty database, then checks the structure with the <c>CheckOnly</c> rules (MG-08). No
    /// history table is written: the replay tests the migrations, not the upgrade path. Nothing is committed unless the result matches.
    /// </summary>
    public static void Replay(SqliteConnection connection, SchemaModel model)
    {
        var history = model.History ?? throw new InvalidOperationException("The model has no migration history to replay.");
        var dialect = SqliteDialect.Instance;
        using var keys = SqliteMigrationExecutor.ForeignKeysOff(connection, SqliteMigrationExecutor.NeedsForeignKeysOff(history.Migrations.SelectMany(static m => m.Operations)));
        using var transaction = connection.BeginTransaction();
        if (SqliteSchemaInitializer.TableNames(connection, transaction, dialect).Count > 0)
            throw new InvalidOperationException("The replay needs an empty database.");
        foreach (var migration in history.Migrations)
        {
            try
            {
                SqliteMigrationExecutor.Apply(connection, transaction, migration.Operations, history.TablePrefix, tenantColumn: model.TenantColumn, companyColumn: model.CompanyColumn);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                throw new SpoMigrationRunException(SpoMigrationRunKind.MigrationFailed, migration.Stream, migration.Version, migration.Name, ex);
            }
        }

        var tables = SqliteSchemaInitializer.TableNames(connection, transaction, dialect);
        var differences = new List<SpoSchemaDifference>();
        foreach (var table in model.Tables)
        {
            if (!tables.Contains(table.Name))
                differences.Add(new SpoSchemaDifference(SpoSchemaMismatchKind.MissingTable, table.Name));
            else
                differences.AddRange(SqliteSchemaInitializer.Differences(connection, transaction, table, SpoSchemaMode.CheckOnly, dialect, SchemaForeignKeyCheck.Applies(model.Tables)));
        }
        if (differences.Count > 0)
            throw new SpoSchemaMismatchException(differences);
        transaction.Commit();
    }

    private static void Restamp(SqliteConnection connection, SqliteTransaction transaction, SchemaHistory history, string stream, long version, string hash)
    {
        var dialect = SqliteDialect.Instance;
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"UPDATE {dialect.QuoteIdentifier(history.TableName)} SET {dialect.QuoteIdentifier("model_hash")} = $p0 " +
            $"WHERE {dialect.QuoteIdentifier("stream")} = $p1 AND {dialect.QuoteIdentifier("version")} = $p2";
        command.Parameters.AddWithValue("$p0", hash);
        command.Parameters.AddWithValue("$p1", stream);
        command.Parameters.AddWithValue("$p2", version);
        command.ExecuteNonQuery();
    }

    /// <summary>Under the same lock, sets the stored checksum of one applied migration to the registered one.</summary>
    public static void RepairChecksum(SqliteConnection connection, SchemaModel model, string stream, long version)
    {
        var history = model.History ?? throw new InvalidOperationException("The model has no migration history.");
        var migration = history.Migrations.FirstOrDefault(m => m.Stream == stream && m.Version == version)
            ?? throw new InvalidOperationException("The migration is not registered.");
        var dialect = SqliteDialect.Instance;
        using var transaction = Begin(connection);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"UPDATE {dialect.QuoteIdentifier(history.TableName)} SET {dialect.QuoteIdentifier("checksum")} = $p0 " +
            $"WHERE {dialect.QuoteIdentifier("stream")} = $p1 AND {dialect.QuoteIdentifier("version")} = $p2 AND {dialect.QuoteIdentifier("kind")} = 'migration'";
        command.Parameters.AddWithValue("$p0", migration.Checksum);
        command.Parameters.AddWithValue("$p1", stream);
        command.Parameters.AddWithValue("$p2", version);
        if (command.ExecuteNonQuery() != 1)
            throw new InvalidOperationException("The database has no applied row for this migration.");
        transaction.Commit();
    }

    // The foreign version table is only read; the command is the application's constant text (a documented trust boundary).
    private sealed class Reader(SqliteConnection connection, SqliteTransaction transaction) : ISpoAdoptionReader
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

    /// <summary>Reads the tables and history rows in a deferred transaction that is rolled back; it takes no write lock and changes nothing.</summary>
    public static MigrationDatabaseState ReadState(SqliteConnection connection, SchemaModel model)
    {
        var history = model.History ?? throw new InvalidOperationException("The model has no migration history.");
        var dialect = SqliteDialect.Instance;
        using var transaction = connection.BeginTransaction(deferred: true);
        var existing = SqliteSchemaInitializer.TableNames(connection, transaction, dialect);
        var exists = existing.Contains(history.TableName);
        return new MigrationDatabaseState(existing.Count > 0, exists,
            exists ? SqliteSchemaInitializer.ReadHistoryRows(connection, transaction, history.TableName, dialect) : []);
    }

    private static SqliteTransaction Begin(SqliteConnection connection)
    {
        try
        {
            // deferred: false is BEGIN IMMEDIATE, which takes the write lock now.
            return connection.BeginTransaction(deferred: false);
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode is 5 or 6)
        {
            throw new SpoMigrationRunException(SpoMigrationRunKind.LockNotAcquired, innerException: ex);
        }
    }

    // A failed commit leaves the outcome open: read the history back on the same connection; if that is impossible the outcome is uncertain (D-29).
    private static void Commit(SqliteConnection connection, SqliteTransaction transaction, SchemaHistory history, IReadOnlyList<SchemaHistoryMigration> applied)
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
                var rows = SqliteSchemaInitializer.ReadHistoryRows(connection, null, history.TableName, SqliteDialect.Instance);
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
