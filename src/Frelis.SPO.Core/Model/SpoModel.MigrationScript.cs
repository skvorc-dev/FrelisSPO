using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Abstractions.Updates;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Core.Schema;

namespace Frelis.SPO.Core.Model;

public sealed partial class SpoModel
{
    internal SpoMigrationScript GenerateMigrationScript(ISpoConnection connection, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (connection is not IMigrationScriptConnection scriptConnection)
            throw new NotSupportedException();

        AttachTrace(connection);
        var schemaScript = scriptConnection.RenderSchemaScript(schema, cancellationToken);
        if (connection is not IUpdateTableConnection tables)
            throw new NotSupportedException();

        var schemaStatements = new List<string>(schemaScript.Statements);
        AddTypeRows(connection, scriptConnection.ScriptSql, tables, schemaStatements);
        if (!UsesUpdates(SpoSchemaMode.Migrate))
            return new SpoMigrationScript(MigrationScriptSql.Render(schemaStatements));

        if (UpdateTable is not { } updateTable || schema.History is not { } history)
            throw new NotSupportedException();

        var units = ResolveUnits();
        var tableExists = tables.UpdateTableExists(updateTable);
        var done = tableExists ? ToKeys(connection.Query(AllRecords(updateTable))) : [];
        var before = schemaScript.Before;
        var unrecorded = before.HistoryExists && UnrecordedInstallAsync(false, connection, cancellationToken).GetAwaiter().GetResult().Count > 0;
        var isNew = !before.HasTables || unrecorded;
        var adopting = before.HasTables && !before.HistoryExists;
        var planner = new UpdateScriptSqlPlan(this, scriptConnection, updateTable, units, done, cancellationToken);
        var statements = new List<string>();
        var ran = false;

        if (!isNew && !adopting)
        {
            if (!tableExists)
            {
                statements.Add(scriptConnection.CreateScriptUpdateTable(updateTable));
                tableExists = true;
            }
            ran |= planner.AddPhase(statements, SpoUpdatePhase.BeforeSchema, before.Rows);
        }

        statements.AddRange(schemaStatements);
        if (!tableExists)
            statements.Add(scriptConnection.CreateScriptUpdateTable(updateTable));

        if (isNew)
            planner.AddInstall(statements, history, schemaScript.Installs, unrecorded);
        else
        {
            if (adopting)
                ran |= planner.AddPhase(statements, SpoUpdatePhase.BeforeSchema, schemaScript.RowsAfter);
            ran |= planner.AddPhase(statements, SpoUpdatePhase.AfterSchema, schemaScript.RowsAfter);
        }

        var changed = ran || isNew || adopting
            || !Versions(before.Rows).OrderBy(static pair => pair.Key, StringComparer.Ordinal)
                .SequenceEqual(Versions(schemaScript.RowsAfter).OrderBy(static pair => pair.Key, StringComparer.Ordinal));
        planner.AddSeeders(statements, changed);
        planner.RequireScripts();
        return new SpoMigrationScript(MigrationScriptSql.Render(statements));
    }

    private void AddTypeRows(ISpoConnection connection, MigrationScriptSql sql, IUpdateTableConnection tables, List<string> statements)
    {
        if (TypeTable is not { } table)
            return;

        var found = tables.UpdateTableExists(table) ? connection.Query(TypeTableSync.All(table)) : [];
        var plan = TypeTableSync.Plan(TypeRows, found);
        if (plan.Count > 0)
            sql.AddTransaction(statements, plan.Select(item => item.Exists
                ? sql.UpdateByKey(table, TypeTableSync.Changes(item.Row), item.Row.Id)
                : sql.Insert(table, [item.Row.Id, item.Row.Name, item.Row.Class, item.Row.Root])));
    }

    private sealed class UpdateScriptSqlPlan(
        SpoModel model,
        IMigrationScriptConnection connection,
        SchemaTable table,
        IReadOnlyList<SpoUpdateUnit> units,
        HashSet<RecordKey> done,
        CancellationToken cancellationToken)
    {
        private readonly Dictionary<object, string?> declaredSql = new(ReferenceEqualityComparer.Instance);
        private readonly List<string> missing = [];
        private readonly HashSet<(string Module, string Id)> recordedMissing = [];

        public bool AddPhase(List<string> destination, SpoUpdatePhase phase, IReadOnlyList<SpoHistoryRow> rows)
        {
            var ran = false;
            foreach (var module in model.UpdatePlan.Modules)
            {
                var skip = model.IsNewModule(module.Module, rows);
                foreach (var step in module.Of(phase))
                    foreach (var unit in units)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (!done.Add(KeyOf(module.Module, step.Id, unit)))
                            continue;
                        var stamp = model.Record(module.Module, step, unit, 0,
                            skip ? UpdateScriptTable.SkippedNewDatabase : UpdateScriptTable.Applied);
                        if (skip)
                            connection.ScriptSql.AddTransaction(destination, [connection.ScriptSql.Insert(table, stamp)]);
                        else
                        {
                            AddStep(destination, module.Module, step.Id, step, stamp);
                            ran = true;
                        }
                    }
            }
            return ran;
        }

        public void AddInstall(List<string> destination, SchemaHistory history, IReadOnlyList<SchemaHistoryRecord> installs, bool unrecorded)
        {
            var statements = new List<string>();
            foreach (var module in model.UpdatePlan.Modules)
                foreach (var step in module.Scripts)
                    foreach (var unit in units)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (done.Add(KeyOf(module.Module, step.Id, unit)))
                            statements.Add(connection.ScriptSql.Insert(table, model.Record(module.Module, step, unit, 0, UpdateScriptTable.SkippedNewDatabase)));
                    }
            if (unrecorded)
                statements.Add(connection.ScriptSql.MarkInstallsAsApplied(history));
            else
                foreach (var install in installs.Where(static row => row.State == SchemaHistory.Unrecorded))
                    statements.Add(connection.ScriptSql.UpdateHistory(history.Table, "state", SchemaHistory.Applied, install.Stream, install.Version));
            if (statements.Count > 0)
                connection.ScriptSql.AddTransaction(destination, statements);
        }

        public void AddSeeders(List<string> destination, bool changed)
        {
            foreach (var module in model.UpdatePlan.Modules)
                foreach (var seeder in module.Seeders)
                    foreach (var unit in units)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var stampId = UpdateScriptTable.SeederStampId(seeder.Name, seeder.Version);
                        var first = done.Add(KeyOf(module.Module, stampId, unit));
                        if (first || changed)
                            AddStep(destination, module.Module, seeder.Name, seeder,
                                first ? model.SeederRecord(module.Module, seeder, stampId, unit, 0) : null);
                    }
        }

        private void AddStep(List<string> destination, string module, string id, object step, object?[]? stamp)
        {
            if (!declaredSql.TryGetValue(step, out var sql))
            {
                sql = (step as ISpoScriptableStep)?.GetScriptSql(model.Provider.Name);
                declaredSql.Add(step, sql);
            }
            if (string.IsNullOrWhiteSpace(sql))
            {
                if (recordedMissing.Add((module, id)))
                    missing.Add(module + "/" + id);
                return;
            }

            var statements = new List<string> { connection.ScriptSql.DataStatement(sql) };
            if (stamp is not null)
                statements.Add(connection.ScriptSql.Insert(table, stamp));
            connection.ScriptSql.AddTransaction(destination, statements);
        }

        public void RequireScripts()
        {
            if (missing.Count > 0)
                throw new SpoMigrationScriptException(missing);
        }
    }
}
