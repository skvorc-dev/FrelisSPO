using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Core.Migrations;

/// <summary>Composes provider statements with the history rows used by the migration runner.</summary>
internal static class SchemaScriptBuilder
{
    internal static MigrationSchemaScript Build(
        SchemaHistory history,
        MigrationDatabaseState before,
        MigrationScriptSql sql,
        Func<IReadOnlyList<SchemaHistoryRecord>> adopt,
        Func<IEnumerable<string>> install,
        string createHistory,
        Action<List<string>, SchemaHistoryMigration> render,
        Action<List<string>, List<string>, IReadOnlyList<SchemaHistoryMigration>> wrap,
        CancellationToken cancellationToken,
        Action<List<string>>? reconcileAuditGuards = null)
    {
        var body = new List<string>();
        var statements = new List<string>();
        if (!before.HasTables)
        {
            var installs = history.InstallRecords();
            body.AddRange(install());
            body.Add(createHistory);
            body.AddRange(installs.Select(record => sql.InsertHistory(history, record)));
            wrap(statements, body, []);
            return new(before, installs.Select(SchemaScriptPlan.Row).ToArray(), installs, statements);
        }

        var rows = before.Rows;
        if (!before.HistoryExists)
        {
            var adopted = adopt();
            body.Add(createHistory);
            body.AddRange(adopted.Select(record => sql.InsertHistory(history, record)));
            rows = adopted.Select(SchemaScriptPlan.Row).ToArray();
        }

        var plan = SchemaScriptPlan.Upgrade(history, rows);
        foreach (var migration in plan.Pending)
        {
            cancellationToken.ThrowIfCancellationRequested();
            body.Add(MigrationScriptSql.MigrationHeader(migration));
            try
            {
                render(body, migration);
            }
            catch (Exception error) when (error is NotSupportedException or SpoQueryNotSupportedException)
            {
                throw new SpoMigrationScriptException([$"{migration.Stream}:{migration.Version} {migration.Name}"]);
            }
            body.Add(sql.InsertHistory(history, history.RecordFor(migration, 0)));
        }

        foreach (var (stream, version, hash) in plan.Restamps)
            body.Add(sql.UpdateHistory(history.Table, "model_hash", hash, stream, version));
        reconcileAuditGuards?.Invoke(body);
        if (body.Count > 0)
            wrap(statements, body, plan.Pending);
        return new(before, plan.RowsAfter, [], statements);
    }

    // Catalog-dependent operations use the inspected schema. Refuse when preceding SQL could change what they read.
    public static void CheckCatalogOrder(ref bool changed, IReadOnlyList<SpoMigrationOperation> operations, string provider,
        Func<SpoMigrationOperation, bool>? requiresCatalog = null, bool readsViews = false)
    {
        foreach (var operation in operations)
        {
            if (operation.Kind == SpoMigrationOperationKind.ResetSequence
                || operation.Kind == SpoMigrationOperationKind.Sql && !string.Equals(operation.Provider, provider, StringComparison.OrdinalIgnoreCase)
                || !readsViews && operation.Kind is SpoMigrationOperationKind.CreateView or SpoMigrationOperationKind.DropView)
                continue;

            if (changed && (IsTenantSwitch(operation) || IsCompanySwitch(operation) || requiresCatalog?.Invoke(operation) == true))
                throw new NotSupportedException();

            changed = true;
        }
    }

    public static bool IsTenantSwitch(SpoMigrationOperation operation) =>
        operation.Kind is SpoMigrationOperationKind.EnableTenantMode or SpoMigrationOperationKind.DisableTenantMode;

    public static bool IsCompanySwitch(SpoMigrationOperation operation) => operation.Kind is
        SpoMigrationOperationKind.MarkCompanyOwned or SpoMigrationOperationKind.UnmarkCompanyOwned
        or SpoMigrationOperationKind.EnableCompanyMode or SpoMigrationOperationKind.DisableCompanyMode;

    public static void RenderServerOperations(
        List<string> statements,
        IReadOnlyList<SpoMigrationOperation> operations,
        SchemaModel model,
        string provider,
        ISqlDialect dialect,
        Func<SpoMigrationOperation, IReadOnlyList<string>> render,
        Func<SpoMigrationOperation, IReadOnlyList<string>> renderForeignKeys,
        Action<SpoMigrationOperation> switchMode,
        Func<string, string>? isolateBatch = null)
    {
        var foreignKeys = new List<string>();
        foreach (var operation in operations)
        {
            if (IsTenantSwitch(operation) || IsCompanySwitch(operation))
            {
                statements.AddRange(foreignKeys);
                foreignKeys.Clear();
                switchMode(operation);
                continue;
            }

            if (operation.Kind == SpoMigrationOperationKind.Sql)
            {
                AddRawSql(statements, operation, provider, dialect, isolateBatch);
                continue;
            }

            var shaped = TenantSwitchPlan.TenantShaped(operation, model.TenantColumn, model.CompanyColumn);
            statements.AddRange(render(shaped));
            foreignKeys.AddRange(renderForeignKeys(shaped));
        }
        statements.AddRange(foreignKeys);
    }

    public static void AddRawSql(List<string> statements, SpoMigrationOperation operation, string provider, ISqlDialect dialect,
        Func<string, string>? isolateBatch = null)
    {
        if (!string.Equals(operation.Provider, provider, StringComparison.OrdinalIgnoreCase))
            return;
        // The builder requires SQL for a raw operation and limits the types of its configured constants.
        var text = MigrationScriptParameters.Render(operation.Sql!, operation.Parameters, dialect, provider);
        statements.Add(isolateBatch is null ? text : isolateBatch(text));
    }
}
