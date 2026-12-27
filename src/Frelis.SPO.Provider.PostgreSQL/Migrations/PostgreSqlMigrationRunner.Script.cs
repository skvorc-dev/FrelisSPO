using System.Globalization;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Core.Schema;
using Frelis.SPO.Provider.PostgreSQL.Data;
using Frelis.SPO.Provider.PostgreSQL.Schema;
using Frelis.SPO.Provider.PostgreSQL.Sql;
using Npgsql;

namespace Frelis.SPO.Provider.PostgreSQL.Migrations;

internal static partial class PostgreSqlMigrationRunner
{
    internal static MigrationScriptSql ScriptSql { get; } =
        new(PostgreSqlDialect.Instance, PostgreSqlValueConverter.ToStored, ["BEGIN", "SET LOCAL standard_conforming_strings = on"], "COMMIT");

    internal static MigrationSchemaScript RenderScript(NpgsqlConnection connection, SchemaModel model, CancellationToken cancellationToken, SpoTraceScope? trace)
    {
        var catalogChanged = false;
        var history = model.History ?? throw new InvalidOperationException("The model has no migration history.");
        var dialect = PostgreSqlDialect.Instance;
        using var transaction = connection.BeginTransaction();
        using (var readOnly = connection.CreateCommand())
        {
            readOnly.Transaction = transaction;
            readOnly.CommandText = "SET TRANSACTION READ ONLY";
            readOnly.ExecuteNonQuery();
        }
        var schemas = PostgreSqlSchemaInitializer.SchemasOf(model.Tables);
        var existing = PostgreSqlSchemaInitializer.TableNames(connection, transaction, schemas, trace);
        var hasHistory = existing.Contains(history.TableName);
        var before = new MigrationDatabaseState(existing.Count > 0, hasHistory,
            hasHistory ? PostgreSqlSchemaInitializer.ReadHistoryRows(connection, transaction, history.TableName) : []);
        if (!hasHistory)
            PostgreSqlSchemaInitializer.CheckExistingViewsCore(connection, transaction, model, dialect, async: false, cancellationToken).GetAwaiter().GetResult();

        var renderer = new PostgreSqlMigrationRenderer(history.TablePrefix);
        var milliseconds = ((int)PostgreSqlMigrationExecutor.DefaultLockTimeout.TotalMilliseconds).ToString(CultureInfo.InvariantCulture);
        return SchemaScriptBuilder.Build(history, before, ScriptSql, Adopt, Install,
            dialect.RenderCreateTable(history.Table), Render, Wrap, cancellationToken, RepairAuditGuards);

        IReadOnlyList<SchemaHistoryRecord> Adopt()
        {
            if (history.Baselines.Count == 0)
                throw new SpoMigrationStateException(SpoMigrationStateKind.NotUnderMigrations, history.TableName);
            return history.Adopt(existing, new Reader(connection, transaction), table =>
            {
                if (!existing.Contains(table.Name))
                    throw new SpoSchemaMismatchException(SpoSchemaMismatchKind.MissingTable, table.Name);
                PostgreSqlSchemaInitializer.CheckTables(connection, transaction, [table], new ExistingColumnMap());
            });
        }

        IEnumerable<string> Install()
        {
            var missing = PostgreSqlSchemaInitializer.MissingSchemasCore(connection, transaction, schemas, async: false, cancellationToken).GetAwaiter().GetResult();
            foreach (var schema in missing)
                yield return dialect.RenderCreateSchema(schema);
            foreach (var statement in PostgreSqlCollations.CreateStatements(model.Tables))
                yield return statement;

            var created = new HashSet<string>(dialect.NameComparer);
            var deferred = new List<string>();
            foreach (var table in model.Tables)
            {
                yield return dialect.RenderCreateTable(table, created, deferred);
                foreach (var guard in PostgreSqlAuditGuard.CreateStatements(table.Name, table.AuditKind))
                    yield return guard;
                created.Add(table.Name);
            }
            foreach (var key in deferred)
                yield return key;
            foreach (var view in model.Views)
                yield return dialect.CreateView(view.Name, view.Select);
        }

        void Render(List<string> statements, SchemaHistoryMigration migration)
        {
            SchemaScriptBuilder.CheckCatalogOrder(ref catalogChanged, migration.Operations, "PostgreSQL");
            statements.Add($"SET LOCAL lock_timeout = '{milliseconds}ms'");
            statements.Add("SET CONSTRAINTS ALL DEFERRED");
            foreach (var (table, column) in model.SoftDeleteDroppedBy(migration.Operations, history.TablePrefix))
                PostgreSqlTenantSwitch.CheckNoRows(statements.Add,
                    $"SELECT 1 FROM {dialect.QuoteTable(table)} WHERE {dialect.QuoteIdentifier(column)}",
                    $"{SpoSoftDeletedRowsException.ErrorCode}: rows still have a soft-delete marker.");
            SchemaScriptBuilder.RenderServerOperations(statements, migration.Operations, model, "PostgreSQL", dialect, RenderOperation,
                renderer.RenderForeignKeys, operation =>
                {
                    if (SchemaScriptBuilder.IsTenantSwitch(operation))
                        PostgreSqlTenantSwitch.Run(connection, transaction, operation, history.TablePrefix, model.CompanyColumn, statements.Add);
                    else
                        PostgreSqlCompanySwitch.Run(connection, transaction, operation, history.TablePrefix, model.TenantColumn, statements.Add);
                });
            statements.Add("SET CONSTRAINTS ALL IMMEDIATE");

            IReadOnlyList<string> RenderOperation(SpoMigrationOperation operation)
            {
                if (operation.Kind != SpoMigrationOperationKind.DropColumn)
                    return renderer.Render(operation);

                var table = renderer.Table(operation.Table);
                var parameters = new Dictionary<string, object?>
                {
                    ["t"] = QualifiedName.Bare(table),
                    ["s"] = QualifiedName.SchemaOf(table),
                    ["c"] = operation.Name,
                };
                var query = MigrationScriptParameters.Render(PostgreSqlMigrationExecutor.KeyColumnSql, parameters, dialect, "PostgreSQL");
                PostgreSqlTenantSwitch.CheckNoRows(statements.Add, query, "A key or index still uses this column.");
                return renderer.Render(operation);
            }
        }

        void RepairAuditGuards(List<string> body)
        {
            var present = model.Tables.Where(table => existing.Contains(table.Name)).ToArray();
            var invalid = PostgreSqlAuditGuard.FindInvalidAsync(connection, transaction, present, async: false, cancellationToken).GetAwaiter().GetResult();
            foreach (var (table, guard) in invalid)
                body.AddRange(guard.Install(table));
        }

        void Wrap(List<string> statements, List<string> body, IReadOnlyList<SchemaHistoryMigration> _)
        {
            if (!before.HasTables && PostgreSqlCollations.CreateStatements(model.Tables) is { Count: > 0 } collations)
                ScriptSql.AddTransaction(statements, [$"SET LOCAL lock_timeout = '{milliseconds}ms'", PostgreSqlSchemaInitializer.LockCreationSql, .. collations]);

            var key = LockKey(connection, transaction, history.TableName).ToString(CultureInfo.InvariantCulture);
            ScriptSql.AddTransaction(statements, [$"SET LOCAL lock_timeout = '{milliseconds}ms'", $"SELECT pg_advisory_xact_lock(CAST({key} AS bigint))", .. body]);
        }
    }
}
