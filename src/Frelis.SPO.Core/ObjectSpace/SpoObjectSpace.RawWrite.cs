using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Audit;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Resources;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Core.ObjectSpace;

// Raw SQL writes, ExecuteSql (D-120 (4), card P1.F22.4). The text is the application's; every value is a parameter; one statement; no schema
// statement. Raw SQL is a trust boundary (SECURITY.md): FrankenSPO does not rewrite or parse it beyond the guard.
internal sealed partial class SpoObjectSpace
{
    public int ExecuteSql(ref SpoSqlInterpolatedStringHandler sql, SpoSqlWriteOptions? options = null) =>
        RunRawWriteAsync(false, RawParts(ref sql), options, default).GetAwaiter().GetResult();

    public int ExecuteSql(string sql, SpoSqlParameters parameters, SpoSqlWriteOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(sql);
        ArgumentNullException.ThrowIfNull(parameters);
        return RunRawWriteAsync(false, NamedParts(sql, parameters), options, default).GetAwaiter().GetResult();
    }

    public Task<int> ExecuteSqlAsync(SpoSqlInterpolatedStringHandler sql, SpoSqlWriteOptions? options = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return RunRawWriteAsync(true, RawParts(ref sql), options, cancellationToken);
    }

    public Task<int> ExecuteSqlAsync(string sql, SpoSqlParameters parameters, SpoSqlWriteOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sql);
        ArgumentNullException.ThrowIfNull(parameters);
        cancellationToken.ThrowIfCancellationRequested();
        return RunRawWriteAsync(true, NamedParts(sql, parameters), options, cancellationToken);
    }

    private List<RawPart> RawParts(ref SpoSqlInterpolatedStringHandler sql)
    {
        var parts = new List<RawPart>(sql.Parts.Count);
        foreach (var (text, value, isHole) in sql.Parts)
            parts.Add(isHole ? RawHole(value) : new RawText(text!)); // Safe: a literal part always has its text
        return parts;
    }

    private async Task<int> RunRawWriteAsync(bool async, List<RawPart> parts, SpoSqlWriteOptions? options, CancellationToken ct)
    {
        RefuseRemote("ExecuteSql");
        RefuseNested("ExecuteSql");
        var nested = Enter(CallKind.Change, "ExecuteSql");
        try
        {
            ct = await BeginCommitCallAsync(nested, ct, async, "ExecuteSqlAsync").ConfigureAwait(false);
            RefuseAllTenants();
            var unfiltered = RefuseRaw(options?.AcceptUnfiltered == true, options?.Reason, write: true);
            RawSqlGuard.Check(parts, write: true);
            var types = new List<Abstractions.Metadata.EntityMetadata>();
            var targets = new List<EntityInfo>();
            foreach (var table in options?.Tables ?? [])
            {
                var found = model.FindEntity(table) ?? throw Invalid("a class in Tables is not in the model");
                if (found.IsView)
                    throw new SpoObjectSpaceException(SpoObjectSpaceException.ViewReadOnly, CoreMessages.ObjectSpaceViewReadOnly(found.Metadata.ClrName, "ExecuteSql"));
                types.Add(found.Metadata);
                targets.Add(found);
            }
            // D-92: a raw write writes no per-row audit entries. An audited class it names (or one below it) needs AcceptUnaudited and a reason and
            // gets one RawWrite entry in the statement's transaction; without Tables, any audited class of the model refuses it.
            var named = targets.SelectMany(model.ClassesOf).DistinctBy(static t => t.Metadata.Id.Value).ToList();
            var audited = UnauditedWriteGuard.PlanRawWrite(model, named.Count > 0 ? named : [], options?.AcceptUnaudited == true, options?.Reason);
            await EnsureOpenAsync(async, ct);
            if (connection is not IRawWriteConnection raw)
                throw new SpoObjectSpaceException(SpoObjectSpaceException.RawSqlRefused, CoreMessages.ObjectSpaceRawSqlRefused("a provider that runs no raw writes"));
            Checkpoint(ct); // a statement boundary (D-81)
            TraceRaw(parts);
            var hash = RawSqlGuard.Hash(parts);
            if (unfiltered && (openedTrace?.Sink ?? model.Trace) is { IsActive: true } sink)
                sink.Message(SpoTraceEvent.RawUnfiltered, CoreMessages.TraceRawUnfiltered(options!.Reason!, hash));
            var affected = await RunWriteAsync(async, async transaction =>
            {
                var rows = async ? await raw.ExecuteRawAsync(transaction, parts, ct) : raw.ExecuteRaw(transaction, parts);
                // The entry goes into the statement's own transaction: a failure here undoes the statement too.
                if (audited.Count > 0)
                    await UnauditedWriteGuard.RecordRawWriteAsync(async, model, connection!, transaction, context, SystemReason, audited, named, rows, hash, options!.Reason, ct);
                return rows;
            }, ct, uncertainWriteTypes: types);
            if (affected > 0 && model.SecurityChangeSinks.Count > 0)
            {
                var changed = types.Where(static type => type.SecurityRelevant).DistinctBy(static type => type.Id).ToArray();
                // Inside a block the statement is only a savepoint. Report its types when the block commits.
                if (block is { } running)
                {
                    foreach (var type in changed)
                        if (!(running.Top.SecurityTypes ??= []).Contains(type))
                            running.Top.SecurityTypes.Add(type);
                }
                else if (changed.Length != 0)
                    TellSecurityChanged(changed);
            }
            return affected;
        }
        finally
        {
            Leave(nested);
        }
    }
}
