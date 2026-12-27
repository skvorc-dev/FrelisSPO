using System.Globalization;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Core.Schema;
using Frelis.SPO.Provider.SqlServer.Data;
using Frelis.SPO.Provider.SqlServer.Schema;
using Frelis.SPO.Provider.SqlServer.Sql;
using Microsoft.Data.SqlClient;

namespace Frelis.SPO.Provider.SqlServer.Migrations;

internal static partial class SqlServerMigrationRunner
{
    internal static MigrationScriptSql ScriptSql(SqlServerDialect dialect) =>
        new(dialect, static (column, value, table) => SqlServerValueConverter.ToStored(column, value, table),
            ["SET XACT_ABORT ON", "BEGIN TRANSACTION"], "COMMIT TRANSACTION",
            statement => IsolateBatch(dialect, statement));

    internal static MigrationSchemaScript RenderScript(SqlConnection connection, SchemaModel model, SqlServerDialect dialect, CancellationToken cancellationToken, SpoTraceScope? trace)
    {
        var catalogChanged = false;
        var history = model.History ?? throw new InvalidOperationException("The model has no migration history.");
        var sql = ScriptSql(dialect);
        using var transaction = connection.BeginTransaction();
        var existing = SqlServerSchemaInitializer.TableNames(dialect, connection, transaction, trace);
        var hasHistory = existing.Contains(history.TableName);
        var before = new MigrationDatabaseState(existing.Count > 0, hasHistory,
            hasHistory ? SqlServerSchemaInitializer.ReadHistoryRows(dialect, connection, transaction, history.TableName) : []);
        if (!hasHistory)
            SqlServerSchemaInitializer.CheckExistingViewsCore(connection, transaction, model, dialect, async: false, cancellationToken).GetAwaiter().GetResult();

        var milliseconds = ((int)SqlServerMigrationExecutor.DefaultLockTimeout.TotalMilliseconds).ToString(CultureInfo.InvariantCulture);
        return SchemaScriptBuilder.Build(history, before, sql, Adopt, Install,
            dialect.RenderHistoryTable(history.Table), Render, Wrap, cancellationToken, RepairAuditGuards);

        IReadOnlyList<SchemaHistoryRecord> Adopt()
        {
            if (history.Baselines.Count == 0)
                throw new SpoMigrationStateException(SpoMigrationStateKind.NotUnderMigrations, history.TableName);
            return history.Adopt(existing, new Reader(connection, transaction), table =>
            {
                if (!existing.Contains(table.Name))
                    throw new SpoSchemaMismatchException(SpoSchemaMismatchKind.MissingTable, table.Name);
                SqlServerSchemaInitializer.CheckTables(dialect, connection, transaction, [table], new ExistingColumnMap());
            });
        }

        IEnumerable<string> Install()
        {
            var created = new HashSet<string>(StringComparer.Ordinal);
            var deferred = new List<string>();
            foreach (var table in model.Tables)
            {
                yield return dialect.RenderCreateTable(table, created, deferred);
                foreach (var guard in SqlServerAuditGuard.CreateStatements(dialect, table))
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
            SchemaScriptBuilder.CheckCatalogOrder(ref catalogChanged, migration.Operations, "SQL Server");
            var switches = migration.Operations.Any(static operation =>
                SchemaScriptBuilder.IsTenantSwitch(operation) || SchemaScriptBuilder.IsCompanySwitch(operation));
            var renderer = new SqlServerMigrationRenderer(dialect, history.TablePrefix)
            {
                TenantColumn = switches ? null : model.TenantColumn,
                CompanyMode = !switches && model.CompanyColumn is not null,
            };
            statements.Add("SET LOCK_TIMEOUT " + milliseconds);
            foreach (var (table, column) in model.SoftDeleteDroppedBy(migration.Operations, history.TablePrefix))
                SqlServerTenantSwitch.CheckNoRows(statements.Add,
                    $"SELECT 1 FROM {dialect.QuoteTable(table)} WHERE {dialect.QuoteIdentifier(column)} = 1",
                    $"{SpoSoftDeletedRowsException.ErrorCode}: rows still have a soft-delete marker.");
            SchemaScriptBuilder.RenderServerOperations(statements, migration.Operations, model, "SQL Server", dialect, RenderOperation,
                renderer.RenderForeignKeys, operation =>
                {
                    if (SchemaScriptBuilder.IsTenantSwitch(operation))
                        SqlServerTenantSwitch.Run(connection, transaction, operation, dialect, history.TablePrefix, model, statements.Add);
                    else
                        SqlServerCompanySwitch.Run(connection, transaction, operation, dialect, history.TablePrefix, model, statements.Add);
                }, sql.DataStatement);

            IReadOnlyList<string> RenderOperation(SpoMigrationOperation operation)
            {
                if (operation.Kind != SpoMigrationOperationKind.DropColumn)
                    return renderer.Render(operation);

                var parameters = new Dictionary<string, object?>
                {
                    ["t"] = dialect.QuoteTable(renderer.Table(operation.Table)),
                    ["c"] = operation.Name,
                };
                var query = MigrationScriptParameters.Render(SqlServerMigrationExecutor.KeyColumnSql, parameters, dialect, "SQL Server");
                SqlServerTenantSwitch.CheckNoRows(statements.Add, query, "A key or index still uses this column.");
                return renderer.Render(operation);
            }
        }

        void RepairAuditGuards(List<string> body)
        {
            var present = model.Tables.Where(table => existing.Contains(table.Name)).ToArray();
            var invalid = SqlServerAuditGuard.FindInvalidAsync(connection, transaction, dialect, present, async: false, cancellationToken).GetAwaiter().GetResult();
            foreach (var table in invalid)
                body.AddRange(SqlServerAuditGuard.RepairStatements(dialect, table));
        }

        void Wrap(List<string> statements, List<string> body, IReadOnlyList<SchemaHistoryMigration> pending)
        {
            var resource = dialect.Literal(new SchemaColumn("resource", SpoStorageType.String, false), LockName(dialect, history.TableName));
            var transactionBody = new List<string>
            {
                "DECLARE @spo_script_lock int",
                $"EXEC @spo_script_lock = sp_getapplock @Resource = {resource}, @LockMode = N'Exclusive', @LockOwner = N'Transaction', @LockTimeout = {milliseconds}",
                "IF @spo_script_lock < 0 THROW 51000, 'Could not acquire the migration lock.', 1",
            };
            if (pending.Count > 0)
                transactionBody.Add("DECLARE @spo_script_lock_timeout int = @@LOCK_TIMEOUT");
            transactionBody.AddRange(body.Select(InBatch));
            if (pending.Count > 0)
            {
                transactionBody.Add("DECLARE @spo_script_restore nvarchar(32) = N'SET LOCK_TIMEOUT ' + CONVERT(nvarchar(12), @spo_script_lock_timeout)");
                transactionBody.Add("EXEC sys.sp_executesql @spo_script_restore");
            }
            sql.AddTransaction(statements, transactionBody);
        }

        string InBatch(string statement) => NeedsOwnBatch(statement) ? sql.DataStatement(statement) : statement;
    }

    // A view must start its batch, and a statement that declares local variables must not share one: the live executor runs each
    // statement as its own command, so two operations may declare the same name; one script batch would reject the second.
    internal static bool NeedsOwnBatch(string statement) =>
        statement.StartsWith("CREATE VIEW ", StringComparison.OrdinalIgnoreCase)
        || statement.StartsWith("DECLARE ", StringComparison.OrdinalIgnoreCase);

    private static string IsolateBatch(SqlServerDialect dialect, string sql) =>
        "EXEC sys.sp_executesql " + dialect.Literal(new SchemaColumn("batch", SpoStorageType.String, false), sql);
}
