using System.Diagnostics;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Abstractions.Updates;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Schema;
using Frelis.SPO.Core.Updates;

namespace Frelis.SPO.Core.Model;

// Update scripts and seeders (D-187, card P1.F9.7). One update, in this order: scripts of phase BeforeSchema, the schema migrations (unchanged:
// one transaction under the provider's lock), scripts of phase AfterSchema, then the seeders. Modules run in registration order, scripts of a
// module by Order. Each script runs in a transaction of its own together with its run record; a failure rolls both back and stops the update.
public sealed partial class SpoModel
{
    /// <summary>The scripts and seeders of the model's modules (D-187).</summary>
    internal UpdatePlan UpdatePlan { get; init; } = UpdatePlan.Empty;

    /// <summary>The run-record table of update scripts, or null when no module declares a script or seeder.</summary>
    internal SchemaTable? UpdateTable { get; init; }

    /// <summary>False skips scripts and seeders in <c>Migrate</c> (a debugging session).</summary>
    internal bool RunUpdateScripts { get; init; } = true;

    internal string? ApplicationVersionSetting { get; init; }

    internal Func<string?, IReadOnlyList<SpoUpdateUnit>>? UpdateScopes { get; init; }

    internal string? UpdateTargetKey { get; init; }

    private bool UsesUpdates(SpoSchemaMode mode) =>
        UpdateTable is not null && RunUpdateScripts && mode is SpoSchemaMode.Migrate or SpoSchemaMode.RequireCurrent;

    private readonly record struct RecordKey(string Module, string Id, Guid Tenant, Guid Company);

    private string ApplicationVersion
    {
        get
        {
            var version = ApplicationVersionSetting ?? System.Reflection.Assembly.GetEntryAssembly()?.GetName().Version?.ToString() ?? "unknown";
            return version.Length > UpdateScriptTable.VersionLength ? version[..UpdateScriptTable.VersionLength] : version;
        }
    }

    private async Task EnsureSchemaCoreAsync(bool async, ISpoConnection connection, SpoSchemaMode mode, CancellationToken ct)
    {
        if (async)
            await connection.EnsureSchemaAsync(schema, mode, ct).ConfigureAwait(false);
        else
            connection.EnsureSchema(schema, mode);
        if (TypeTable is { } types)
        {
            if (async)
                await TypeTableSync.RunAsync(connection, types, TypeRows, mode, ct).ConfigureAwait(false);
            else
                TypeTableSync.Run(connection, types, TypeRows, mode);
        }
        await ReadLegacyTypesAsync(async, connection, mode, ct).ConfigureAwait(false);
        if (mode == SpoSchemaMode.Migrate)
            StatementCache?.Clear();
    }

    private async Task RunUpdatesAsync(bool async, ISpoConnection connection, SpoSchemaMode mode, CancellationToken ct)
    {
        var first = UpdatePlan.Modules[0].Module;
        // Scripts and their record need a provider that can create the record table; a provider outside this repository fails closed.
        if (connection is not IUpdateTableConnection tables || connection is not IMigrationStateConnection reader)
            throw new SpoUpdateException(SpoUpdateErrorKind.ProviderNotSupported, first);
        var table = UpdateTable!; // Safe: UsesUpdates checked it.
        var units = ResolveUnits();
        if (mode == SpoSchemaMode.RequireCurrent)
        {
            await EnsureSchemaCoreAsync(async, connection, mode, ct).ConfigureAwait(false);
            var current = reader.ReadMigrationState(schema);
            var records = await ReadRecordsAsync(async, connection, tables, table, ct).ConfigureAwait(false);
            if (PendingScripts(current, units, records).FirstOrDefault() is { } pending)
                throw new SpoUpdateException(SpoUpdateErrorKind.Pending, pending.Module, pending.Id, pending.Phase);
            // Without a unit nothing is listed as pending, but a creation that never finished still needs the migrate step.
            if (units.Count == 0 && (await UnrecordedInstallAsync(async, connection, ct).ConfigureAwait(false)).Count > 0)
            {
                var owner = UpdatePlan.Modules.First(static m => m.Scripts.Count > 0);
                throw new SpoUpdateException(SpoUpdateErrorKind.Pending, owner.Module, owner.Scripts[0].Id, owner.Scripts[0].Phase);
            }
            return;
        }

        using var updateLock = tables.AcquireUpdateLock(table);

        var before = reader.ReadMigrationState(schema);
        // A database whose creation committed but whose scripts were not recorded (the process ended between the two) is still new: it was
        // built from a current model, so no data fix applies to it, and the first-phase scripts could not even read its tables.
        var isNew = !before.HasTables || (before.HistoryExists && (await UnrecordedInstallAsync(async, connection, ct).ConfigureAwait(false)).Count > 0);
        var adopting = before.HasTables && !before.HistoryExists;
        var startVersions = Versions(before.Rows);
        HashSet<RecordKey> done = [];
        if (!isNew && !adopting)
        {
            // An existing database under migrations: the data fixes that must see the old structure run first.
            tables.EnsureUpdateTable(table);
            done = await ReadRecordsAsync(async, connection, tables, table, ct).ConfigureAwait(false);
            await RunPhaseAsync(async, connection, SpoUpdatePhase.BeforeSchema, units, done, startVersions, startVersions, before.Rows, ct).ConfigureAwait(false);
        }

        await EnsureSchemaCoreAsync(async, connection, mode, ct).ConfigureAwait(false);

        var after = reader.ReadMigrationState(schema);
        var nowVersions = Versions(after.Rows);
        // The database has tables now, so the record table can be made. A database taken over from a foreign version table has not been through
        // the first phase (it could not be validated before adoption), so its first-phase scripts run now, before the second.
        tables.EnsureUpdateTable(table);
        done = await ReadRecordsAsync(async, connection, tables, table, ct).ConfigureAwait(false);
        var ran = false;
        if (isNew)
        {
            // Built from the current model: no old data to fix. The scripts are recorded as skipped so they never run here later.
            ran = true;
            await RecordInstallAsync(async, connection, units, done, ct).ConfigureAwait(false);
        }
        else
        {
            if (adopting)
                ran |= await RunPhaseAsync(async, connection, SpoUpdatePhase.BeforeSchema, units, done, startVersions, nowVersions, after.Rows, ct).ConfigureAwait(false);
            ran |= await RunPhaseAsync(async, connection, SpoUpdatePhase.AfterSchema, units, done, startVersions, nowVersions, after.Rows, ct).ConfigureAwait(false);
        }

        // Seeders run after every update that applied anything, AND whenever a seeder (by name and version) has not been stamped yet for a unit.
        var changed = ran || isNew || adopting || !startVersions.OrderBy(static p => p.Key, StringComparer.Ordinal).SequenceEqual(nowVersions.OrderBy(static p => p.Key, StringComparer.Ordinal));
        await RunSeedersAsync(async, connection, units, done, changed, startVersions, nowVersions, ct).ConfigureAwait(false);
    }

    /// <summary>Runs the pending update scripts and seeders for one tenant or company (for example one created after the last update, D-187).</summary>
    /// <param name="unit">The tenant and/or company to update; must match the model's tenant and company modes (<c>SPO1366</c>).</param>
    /// <param name="connectionString">The provider's connection string, or null for a provider that owns its connection source.</param>
    /// <remarks>
    /// Runs under the database's update lock. First-phase (<see cref="SpoUpdatePhase.BeforeSchema"/>) scripts are recorded as skipped (the
    /// database is already at the current schema); pending second-phase (<see cref="SpoUpdatePhase.AfterSchema"/>) scripts and pending seeders
    /// run for <paramref name="unit"/> only. Idempotent: calling it again for the same unit does nothing. Experimental (D-64).
    /// </remarks>
    public void RunPendingUpdates(SpoUpdateUnit unit, string? connectionString = null)
    {
        RefuseOnClientModel();
        RunOnConnection(Open(connectionString), connection => RunPendingUpdates(connection, unit));
    }

    /// <summary>The async twin of <see cref="RunPendingUpdates(SpoUpdateUnit, string?)"/>.</summary>
    /// <param name="unit">The tenant and/or company to update; must match the model's tenant and company modes (<c>SPO1366</c>).</param>
    /// <param name="connectionString">The provider's connection string, or null for a provider that owns its connection source.</param>
    /// <param name="cancellationToken">Cancels the call before or during the update.</param>
    /// <returns>A task that completes when the pending scripts and seeders for <paramref name="unit"/> finish.</returns>
    public async Task RunPendingUpdatesAsync(SpoUpdateUnit unit, string? connectionString = null, CancellationToken cancellationToken = default)
    {
        RefuseOnClientModel();
        await using var connection = Open(connectionString);
        await RunPendingUpdatesAsync(connection, unit, cancellationToken).ConfigureAwait(false);
    }

    internal void RunPendingUpdates(ISpoConnection connection, SpoUpdateUnit unit)
    {
        AttachTrace(connection);
        RunPendingUpdatesCoreAsync(false, connection, unit, default).GetAwaiter().GetResult();
    }

    internal Task RunPendingUpdatesAsync(ISpoConnection connection, SpoUpdateUnit unit, CancellationToken cancellationToken)
    {
        AttachTrace(connection);
        return RunPendingUpdatesCoreAsync(true, connection, unit, cancellationToken);
    }

    private async Task RunPendingUpdatesCoreAsync(bool async, ISpoConnection connection, SpoUpdateUnit unit, CancellationToken ct)
    {
        var first = UpdatePlan.IsEmpty ? "app" : UpdatePlan.Modules[0].Module;
        ValidateUnit(unit, first);
        if (UpdateTable is not { } table || !RunUpdateScripts)
            return;
        if (connection is not IUpdateTableConnection tables || connection is not IMigrationStateConnection reader)
            throw new SpoUpdateException(SpoUpdateErrorKind.ProviderNotSupported, first);

        using var updateLock = tables.AcquireUpdateLock(table);
        var state = reader.ReadMigrationState(schema);
        var versions = Versions(state.Rows);
        tables.EnsureUpdateTable(table);
        var done = await ReadRecordsAsync(async, connection, tables, table, ct).ConfigureAwait(false);
        SpoUpdateUnit[] units = [unit];
        // The database is already at the current schema: first-phase scripts have no pre-schema data to fix for a late unit.
        await RunPhaseAsync(async, connection, SpoUpdatePhase.BeforeSchema, units, done, versions, versions, state.Rows, ct, skipAll: true).ConfigureAwait(false);
        var ran = await RunPhaseAsync(async, connection, SpoUpdatePhase.AfterSchema, units, done, versions, versions, state.Rows, ct).ConfigureAwait(false);
        await RunSeedersAsync(async, connection, units, done, ran, versions, versions, ct).ConfigureAwait(false);
    }

    private static Dictionary<string, long> Versions(IReadOnlyList<SpoHistoryRow> rows)
    {
        var versions = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var row in rows)
            versions[row.Stream] = versions.TryGetValue(row.Stream, out var known) ? Math.Max(known, row.Version) : row.Version;
        return versions;
    }

    // A module whose stream is stamped in this model's history but has no row yet in an existing database is new to it: its tables come from the
    // current model, so its scripts (data fixes of old data) are recorded as skipped. A module that keeps no stream of its own is never new.
    private bool IsNewModule(string module, IReadOnlyList<SpoHistoryRow> rows) =>
        schema.History is { } history && history.Streams.Any(s => string.Equals(s.Stream, module, StringComparison.Ordinal))
        && !rows.Any(r => string.Equals(r.Stream, module, StringComparison.Ordinal));

    private void ValidateUnit(SpoUpdateUnit unit, string module)
    {
        var tenantOk = TenantMode ? unit.TenantId is { } tenant && tenant != Guid.Empty : unit.TenantId is null;
        var companyOk = CompanyMode ? unit.CompanyId is { } company && company != Guid.Empty : unit.CompanyId is null;
        if (!tenantOk || !companyOk)
            throw new SpoUpdateException(SpoUpdateErrorKind.InvalidUnit, module);
    }

    // FrankenSPO keeps no catalog of tenants or companies: in tenant or company mode the application names them (UseUpdateScopes).
    private List<SpoUpdateUnit> ResolveUnits()
    {
        var module = UpdatePlan.Modules[0].Module;
        if (!TenantMode && !CompanyMode)
            return [default];
        if (UpdateScopes is null)
            throw new SpoUpdateException(SpoUpdateErrorKind.ScopeSourceMissing, module);
        var units = new List<SpoUpdateUnit>();
        foreach (var unit in UpdateScopes(UpdateTargetKey) ?? [])
        {
            ValidateUnit(unit, module);
            if (!units.Contains(unit))
                units.Add(unit);
        }
        return units;
    }

    private static RecordKey KeyOf(string module, string id, SpoUpdateUnit unit) => new(module, id, unit.TenantId ?? Guid.Empty, unit.CompanyId ?? Guid.Empty);

    private static SpoQuery AllRecords(SchemaTable table) => new(table, null, [], null, null);

    private static HashSet<RecordKey> ToKeys(IReadOnlyList<IReadOnlyList<object?>> rows) =>
        [.. rows.Select(static r => new RecordKey((string)r[0]!, (string)r[1]!, (Guid)r[2]!, (Guid)r[3]!))];

    private static async Task<HashSet<RecordKey>> ReadRecordsAsync(bool async, ISpoConnection connection, IUpdateTableConnection tables, SchemaTable table, CancellationToken ct)
    {
        if (!tables.UpdateTableExists(table))
            return [];
        return ToKeys(async ? await connection.QueryAsync(AllRecords(table), ct).ConfigureAwait(false) : connection.Query(AllRecords(table)));
    }

    // The scripts that would run now, in the order they run: all first-phase scripts, then all second-phase scripts, each by module.
    private List<SpoPendingUpdateScript> PendingScripts(MigrationDatabaseState state, IReadOnlyList<SpoUpdateUnit> units, HashSet<RecordKey> done)
    {
        var pending = new List<SpoPendingUpdateScript>();
        if (!state.HasTables)
            return pending;
        foreach (var phase in new[] { SpoUpdatePhase.BeforeSchema, SpoUpdatePhase.AfterSchema })
            foreach (var module in UpdatePlan.Modules)
            {
                if (state.HistoryExists && IsNewModule(module.Module, state.Rows))
                    continue;
                foreach (var script in module.Of(phase))
                    if (units.Any(unit => !done.Contains(KeyOf(module.Module, script.Id, unit))))
                        pending.Add(new SpoPendingUpdateScript(module.Module, script.Id, script.Description ?? string.Empty, phase, script.Order));
            }
        return pending;
    }

    /// <summary>The scripts that have not run in this database; nothing is created or run, and a missing record table means every script is pending.</summary>
    private IReadOnlyList<SpoPendingUpdateScript> ListPendingUpdates(ISpoConnection connection, MigrationDatabaseState state)
    {
        if (UpdateTable is null || !RunUpdateScripts || connection is not IUpdateTableConnection tables)
            return [];
        List<SpoUpdateUnit> units;
        try
        {
            units = ResolveUnits();
        }
        catch (SpoUpdateException)
        {
            // Listing reports; it does not refuse. Without a usable scope source the database as a whole is looked at.
            units = [default];
        }
        var records = tables.UpdateTableExists(UpdateTable) ? ToKeys(connection.Query(AllRecords(UpdateTable))) : [];
        return PendingScripts(state, units, records);
    }

    // The install rows of a database whose scripts are not recorded yet, as their keys.
    private async Task<List<SpoKeyValue>> UnrecordedInstallAsync(bool async, ISpoConnection connection, CancellationToken ct)
    {
        if (schema.History is not { RecordsScriptsAfterInstall: true } history)
            return [];
        var query = AllRecords(history.Table);
        var rows = async ? await connection.QueryAsync(query, ct).ConfigureAwait(false) : connection.Query(query);
        var columns = history.Table.Columns.Select(static c => c.Name).ToList();
        var (stream, version, state) = (columns.IndexOf("stream"), columns.IndexOf("version"), columns.IndexOf("state"));
        return [.. rows.Where(r => string.Equals((string?)r[state], SchemaHistory.Unrecorded, StringComparison.Ordinal))
            .Select(r => new SpoKeyValue(r[stream]!, r[version]!))]; // Safe: both are the history's primary key, never null.
    }

    // A new database: every script is recorded as skipped and the install rows are marked as done, in one transaction, so that the database
    // is either still new or completely recorded.
    private async Task RecordInstallAsync(bool async, ISpoConnection connection, IReadOnlyList<SpoUpdateUnit> units, HashSet<RecordKey> done, CancellationToken ct)
    {
        var records = new List<(RecordKey Key, object?[] Values)>();
        foreach (var module in UpdatePlan.Modules)
            foreach (var script in module.Scripts)
                foreach (var unit in units)
                {
                    var key = KeyOf(module.Module, script.Id, unit);
                    if (!done.Contains(key))
                        records.Add((key, Record(module.Module, script, unit, 0, UpdateScriptTable.SkippedNewDatabase)));
                }
        var installs = await UnrecordedInstallAsync(async, connection, ct).ConfigureAwait(false);
        if (records.Count == 0 && installs.Count == 0)
            return;
        SpoColumnValue[] applied = [new("state", SchemaHistory.Applied)];
        if (async)
        {
            var transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
            await using (transaction.ConfigureAwait(false))
            {
                foreach (var record in records)
                    await connection.InsertAsync(transaction, UpdateTable!, record.Values, ct).ConfigureAwait(false);
                foreach (var install in installs)
                    await connection.UpdateAsync(transaction, schema.History!.Table, install, applied, null, null, ct).ConfigureAwait(false); // Safe: rows came from it.
                await transaction.CommitAsync(ct).ConfigureAwait(false);
            }
        }
        else
        {
            using var transaction = connection.BeginTransaction();
            foreach (var record in records)
                connection.Insert(transaction, UpdateTable!, record.Values);
            foreach (var install in installs)
                connection.Update(transaction, schema.History!.Table, install, applied, null, null); // Safe: rows came from it.
            transaction.Commit();
        }
        done.UnionWith(records.Select(static r => r.Key));
    }

    private async Task<bool> RunPhaseAsync(bool async, ISpoConnection connection, SpoUpdatePhase phase, IReadOnlyList<SpoUpdateUnit> units, HashSet<RecordKey> done,
        Dictionary<string, long> startVersions, Dictionary<string, long> nowVersions, IReadOnlyList<SpoHistoryRow> rows, CancellationToken ct, bool skipAll = false)
    {
        var ran = false;
        foreach (var module in UpdatePlan.Modules)
        {
            var skipModule = skipAll || IsNewModule(module.Module, rows);
            foreach (var script in module.Of(phase))
                foreach (var unit in units)
                {
                    var key = KeyOf(module.Module, script.Id, unit);
                    if (done.Contains(key))
                        continue;
                    if (skipModule)
                        await RecordSkippedAsync(async, connection, module.Module, script, unit, ct).ConfigureAwait(false);
                    else
                        ran |= await RunScriptAsync(async, connection, module.Module, script, unit, startVersions, nowVersions, ct).ConfigureAwait(false);
                    done.Add(key);
                }
        }
        return ran;
    }

    private object?[] Record(string module, ISpoUpdateScript script, SpoUpdateUnit unit, long durationMs, int outcome)
    {
        var description = script.Description ?? string.Empty;
        return
        [
            module, script.Id, unit.TenantId ?? Guid.Empty, unit.CompanyId ?? Guid.Empty,
            description.Length > UpdateScriptTable.DescriptionLength ? description[..UpdateScriptTable.DescriptionLength] : description,
            (int)script.Phase, script.Order, SpoObjectSpace.WholeMicroseconds(UtcNow()), ApplicationVersion, durationMs, outcome,
        ];
    }

    private SpoObjectSpace SpaceFor(SpoUpdateUnit unit, ISpoConnection connection, string module, string id) =>
        new(this, connection, SpoExecutionContext.CreateSystem(unit.TenantId, unit.CompanyId is { } company ? [company] : null, false, unit.CompanyId),
            null, null, isSystem: true, systemReason: "Update script " + module + "/" + id)
        {
            LeaveConnectionOpen = true,
        };

    // Another instance may have run the same script a moment ago: its record is then in the table, and this failure is only the lost race.
    private async Task<bool> RecordedByAnotherAsync(bool async, ISpoConnection connection, string module, string id, SpoUpdateUnit unit, CancellationToken ct)
    {
        try
        {
            var found = await ReadRecordsAsync(async, connection, (IUpdateTableConnection)connection, UpdateTable!, CancellationToken.None).ConfigureAwait(false);
            return found.Contains(KeyOf(module, id, unit));
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return false;
        }
    }

    private async Task<bool> RunScriptAsync(bool async, ISpoConnection connection, string module, ISpoUpdateScript script, SpoUpdateUnit unit,
        Dictionary<string, long> startVersions, Dictionary<string, long> nowVersions, CancellationToken ct)
    {
        var table = UpdateTable!; // Safe: UsesUpdates checked it.
        var space = SpaceFor(unit, connection, module, script.Id);
        try
        {
            var current = script.Phase == SpoUpdatePhase.BeforeSchema ? startVersions : nowVersions;
            var context = new SpoUpdateContext(module, current.GetValueOrDefault(module), startVersions.GetValueOrDefault(module), script.Phase, unit, space, ApplicationVersion);
            if (async)
                await space.ExecuteInTransactionAsync(async _ =>
                {
                    var clock = Stopwatch.StartNew();
                    await script.RunAsync(context, ct).ConfigureAwait(false);
                    await space.CommitChangesAsync(ct).ConfigureAwait(false);
                    await space.InsertUpdateRecordAsync(true, table, Record(module, script, unit, clock.ElapsedMilliseconds, UpdateScriptTable.Applied), ct).ConfigureAwait(false);
                }, null, ct).ConfigureAwait(false);
            else
                space.ExecuteInTransaction(_ =>
                {
                    var clock = Stopwatch.StartNew();
                    script.Run(context);
                    space.CommitChanges();
                    space.InsertUpdateRecordAsync(false, table, Record(module, script, unit, clock.ElapsedMilliseconds, UpdateScriptTable.Applied), default).GetAwaiter().GetResult();
                });
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (await RecordedByAnotherAsync(async, connection, module, script.Id, unit, ct).ConfigureAwait(false))
                return false;
            throw new SpoUpdateException(SpoUpdateErrorKind.ScriptFailed, module, script.Id, script.Phase, ex);
        }
        finally
        {
            if (async)
                await space.DisposeAsync().ConfigureAwait(false);
            else
                space.Dispose();
        }
    }

    private async Task RecordSkippedAsync(bool async, ISpoConnection connection, string module, ISpoUpdateScript script, SpoUpdateUnit unit, CancellationToken ct)
    {
        var values = Record(module, script, unit, 0, UpdateScriptTable.SkippedNewDatabase);
        try
        {
            if (async)
            {
                var transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
                await using (transaction.ConfigureAwait(false))
                {
                    await connection.InsertAsync(transaction, UpdateTable!, values, ct).ConfigureAwait(false);
                    await transaction.CommitAsync(ct).ConfigureAwait(false);
                }
            }
            else
            {
                using var transaction = connection.BeginTransaction();
                connection.Insert(transaction, UpdateTable!, values);
                transaction.Commit();
            }
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // Another instance may have recorded it first: then the record is as wanted.
            if (!await RecordedByAnotherAsync(async, connection, module, script.Id, unit, ct).ConfigureAwait(false))
                throw;
        }
    }

    private object?[] SeederRecord(string module, ISpoSeeder seeder, string stampId, SpoUpdateUnit unit, long durationMs) =>
    [
        module, stampId, unit.TenantId ?? Guid.Empty, unit.CompanyId ?? Guid.Empty,
        seeder.Name.Length > UpdateScriptTable.DescriptionLength ? seeder.Name[..UpdateScriptTable.DescriptionLength] : seeder.Name,
        UpdateScriptTable.SeederPhase, seeder.Version, SpoObjectSpace.WholeMicroseconds(UtcNow()), ApplicationVersion, durationMs, UpdateScriptTable.Applied,
    ];

    private async Task RunSeedersAsync(bool async, ISpoConnection connection, IReadOnlyList<SpoUpdateUnit> units, HashSet<RecordKey> done, bool changed,
        Dictionary<string, long> startVersions, Dictionary<string, long> nowVersions, CancellationToken ct)
    {
        var table = UpdateTable!; // Safe: UsesUpdates or RunPendingUpdatesCoreAsync checked it.
        foreach (var module in UpdatePlan.Modules)
            foreach (var seeder in module.Seeders)
                foreach (var unit in units)
                {
                    var stampId = UpdateScriptTable.SeederStampId(seeder.Name, seeder.Version);
                    var stampKey = KeyOf(module.Module, stampId, unit);
                    var alreadyStamped = done.Contains(stampKey);
                    if (!changed && alreadyStamped)
                        continue;

                    var space = SpaceFor(unit, connection, module.Module, seeder.Name);
                    try
                    {
                        var context = new SpoUpdateContext(module.Module, nowVersions.GetValueOrDefault(module.Module), startVersions.GetValueOrDefault(module.Module), null, unit, space, ApplicationVersion);
                        if (async)
                            await space.ExecuteInTransactionAsync(async _ =>
                            {
                                var clock = Stopwatch.StartNew();
                                await seeder.RunAsync(context, ct).ConfigureAwait(false);
                                await space.CommitChangesAsync(ct).ConfigureAwait(false);
                                if (!alreadyStamped)
                                    await space.InsertUpdateRecordAsync(true, table, SeederRecord(module.Module, seeder, stampId, unit, clock.ElapsedMilliseconds), ct).ConfigureAwait(false);
                            }, null, ct).ConfigureAwait(false);
                        else
                            space.ExecuteInTransaction(_ =>
                            {
                                var clock = Stopwatch.StartNew();
                                seeder.Run(context);
                                space.CommitChanges();
                                if (!alreadyStamped)
                                    space.InsertUpdateRecordAsync(false, table, SeederRecord(module.Module, seeder, stampId, unit, clock.ElapsedMilliseconds), default).GetAwaiter().GetResult();
                            });
                        if (!alreadyStamped)
                            done.Add(stampKey);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        if (!alreadyStamped && await RecordedByAnotherAsync(async, connection, module.Module, stampId, unit, ct).ConfigureAwait(false))
                        {
                            done.Add(stampKey);
                            continue;
                        }
                        throw new SpoUpdateException(SpoUpdateErrorKind.SeederFailed, module.Module, seeder.Name, null, ex);
                    }
                    finally
                    {
                        if (async)
                            await space.DisposeAsync().ConfigureAwait(false);
                        else
                            space.Dispose();
                    }
                }
    }
}
