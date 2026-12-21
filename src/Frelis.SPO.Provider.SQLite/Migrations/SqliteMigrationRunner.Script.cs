using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Core.Schema;
using Frelis.SPO.Provider.SQLite.Data;
using Frelis.SPO.Provider.SQLite.Schema;
using Frelis.SPO.Provider.SQLite.Sql;
using Microsoft.Data.Sqlite;

namespace Frelis.SPO.Provider.SQLite.Migrations;

internal static partial class SqliteMigrationRunner
{
    internal static MigrationScriptSql ScriptSql { get; } =
        new(SqliteDialect.Instance, SqliteValueConverter.ToStored, ["BEGIN IMMEDIATE"], "COMMIT");

    internal static MigrationSchemaScript RenderScript(SqliteConnection connection, SchemaModel model, CancellationToken cancellationToken, SpoTraceScope? trace)
    {
        var catalogChanged = false;
        var history = model.History ?? throw new InvalidOperationException("The model has no migration history.");
        var dialect = SqliteDialect.Instance;
        using var transaction = connection.BeginTransaction(deferred: true);
        var existing = SqliteSchemaInitializer.TableNames(connection, transaction, dialect, trace);
        var hasHistory = existing.Contains(history.TableName);
        var before = new MigrationDatabaseState(existing.Count > 0, hasHistory,
            hasHistory ? SqliteSchemaInitializer.ReadHistoryRows(connection, transaction, history.TableName, dialect) : []);
        if (!hasHistory)
            SqliteSchemaInitializer.CheckExistingViews(connection, transaction, model, dialect);

        var renderer = new SqliteMigrationRenderer(history.TablePrefix);
        var plannedTables = new HashSet<string>(existing, dialect.NameComparer);
        var collationSql = Text.SqliteCollationVersions.RenderRecords(connection, transaction, Text.SqliteCollationVersions.Used(model), installing: !before.HasTables);
        var script = SchemaScriptBuilder.Build(history, before, ScriptSql, Adopt,
            () => InstallStatements(model).Select(static statement => statement.Sql),
            dialect.RenderCreateTable(history.Table), Render, Wrap, cancellationToken);
        if (script.Statements.Count == 0 && collationSql.Count != 0)
        {
            var statements = new List<string>();
            ScriptSql.AddTransaction(statements, collationSql);
            return script with { Statements = statements };
        }
        return script;

        IReadOnlyList<SchemaHistoryRecord> Adopt()
        {
            if (history.Baselines.Count == 0)
                throw new SpoMigrationStateException(SpoMigrationStateKind.NotUnderMigrations, history.TableName);
            return history.Adopt(existing, new Reader(connection, transaction), table =>
            {
                if (!existing.Contains(table.Name))
                    throw new SpoSchemaMismatchException(SpoSchemaMismatchKind.MissingTable, table.Name);
                SqliteSchemaInitializer.Check(connection, transaction, table, SpoSchemaMode.CheckOnly, dialect, new ExistingColumnMap());
            });
        }

        void Render(List<string> statements, SchemaHistoryMigration migration)
        {
            SchemaScriptBuilder.CheckCatalogOrder(ref catalogChanged, migration.Operations, "SQLite", static operation => operation.Kind == SpoMigrationOperationKind.ChangeGeneratedKey || SqliteMigrationExecutor.IsDefaultRebuild(operation), readsViews: true);
            SqliteMigrationExecutor.CheckVersion(connection, transaction, SqliteMigrationExecutor.MinimumVersion);
            statements.Add("PRAGMA defer_foreign_keys = ON");
            foreach (var (table, column) in model.SoftDeleteDroppedBy(migration.Operations, history.TablePrefix))
                SqliteTenantSwitch.CheckNoRows(statements.Add, $"SELECT 0 FROM {dialect.QuoteIdentifier(table)} WHERE {dialect.QuoteIdentifier(column)} <> 0 LIMIT 1");
            foreach (var operation in migration.Operations)
            {
                if (SchemaScriptBuilder.IsTenantSwitch(operation))
                    SqliteTenantSwitch.Run(connection, transaction, operation, history.TablePrefix, model.CompanyColumn, statements.Add);
                else if (SchemaScriptBuilder.IsCompanySwitch(operation))
                    SqliteCompanySwitch.Run(connection, transaction, operation, history.TablePrefix, model.TenantColumn, statements.Add);
                else if (operation.Kind == SpoMigrationOperationKind.ChangeGeneratedKey)
                    SqliteGeneratedKeyMigration.Run(connection, transaction, operation, renderer.Table(operation.Table), statements.Add);
                else if (SqliteMigrationExecutor.IsDefaultRebuild(operation))
                    SqliteDefaultMigration.Run(connection, transaction, operation, renderer.Table(operation.Table), statements.Add);
                else if (operation.Kind == SpoMigrationOperationKind.Sql)
                    SchemaScriptBuilder.AddRawSql(statements, operation, "SQLite", dialect);
                else if (operation.Kind != SpoMigrationOperationKind.ResetSequence || plannedTables.Contains(renderer.Table(operation.Table)))
                {
                    if (operation.Kind == SpoMigrationOperationKind.DropColumn)
                    {
                        var parameters = new Dictionary<string, object?> { ["t"] = renderer.Table(operation.Table), ["c"] = operation.Name };
                        foreach (var query in SqliteMigrationExecutor.KeyColumnQueries)
                            SqliteTenantSwitch.CheckNoRows(statements.Add, MigrationScriptParameters.Render(query, parameters, dialect, "SQLite"));
                    }
                    statements.AddRange(renderer.Render(TenantSwitchPlan.TenantShaped(operation, model.TenantColumn, model.CompanyColumn)));
                    if (operation.Kind == SpoMigrationOperationKind.CreateTable)
                        plannedTables.Add(renderer.Table(operation.Table));
                    else if (operation.Kind is SpoMigrationOperationKind.DropTable or SpoMigrationOperationKind.RenameTable)
                    {
                        plannedTables.Remove(renderer.Table(operation.Table));
                        if (operation.Kind == SpoMigrationOperationKind.RenameTable)
                            plannedTables.Add(renderer.Table(operation.NewName!));
                    }
                }
            }

            // The live executor aborts when this pragma yields a row. A standalone SQL script needs the same rollback on violation.
            SqliteTenantSwitch.CheckNoRows(statements.Add, "SELECT 0 FROM pragma_foreign_key_check LIMIT 1");
        }

        void Wrap(List<string> statements, List<string> body, IReadOnlyList<SchemaHistoryMigration> pending)
        {
            var rebuild = SqliteMigrationExecutor.NeedsForeignKeysOff(pending.SelectMany(static migration => migration.Operations));
            if (rebuild)
                statements.Add("PRAGMA foreign_keys = OFF");
            body.AddRange(collationSql);
            ScriptSql.AddTransaction(statements, body);
            if (rebuild)
                statements.Add("PRAGMA foreign_keys = ON");
        }
    }

    private static IEnumerable<(string Sql, string? Point)> InstallStatements(SchemaModel model)
    {
        var dialect = SqliteDialect.Instance;
        foreach (var table in model.Tables)
        {
            yield return (dialect.RenderCreateTable(table), "create:" + table.Name);
            foreach (var index in dialect.RenderCreateIndexes(table))
                yield return (index, "index:" + table.Name);
        }
        foreach (var view in model.Views)
            yield return (dialect.CreateView(view.Name, view.Select), null);
    }
}
