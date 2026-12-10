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
            ct = BeginCall(nested, ct, async, "ExecuteSqlAsync");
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
            // D-92: a raw write writes no audit entries. The classes it names refuse it when audited; without Tables it could change any
            // class, so every audited class of the model does.
            UnauditedWriteGuard.Refuse(model, targets.Count > 0 ? targets.SelectMany(model.ClassesOf) : model.Entities.Select(e => model.FindEntity(e.Id.Value)).OfType<EntityInfo>());
            await EnsureOpenAsync(async, ct);
            if (connection is not IRawWriteConnection raw)
                throw new SpoObjectSpaceException(SpoObjectSpaceException.RawSqlRefused, CoreMessages.ObjectSpaceRawSqlRefused("a provider that runs no raw writes"));
            Checkpoint(ct); // a statement boundary (D-81)
            TraceRaw(parts);
            var hash = RawSqlGuard.Hash(parts);
            if (unfiltered && (openedTrace?.Sink ?? model.Trace) is { IsActive: true } sink)
                sink.Message(SpoTraceEvent.RawUnfiltered, CoreMessages.TraceRawUnfiltered(options!.Reason!, hash));
            var affected = await RunWriteAsync(async, transaction => async ? raw.ExecuteRawAsync(transaction, parts, ct) : Task.FromResult(raw.ExecuteRaw(transaction, parts)), ct);
            if (affected > 0 && model.SecurityChangeSinks.Count > 0 && types.Exists(static t => t.SecurityRelevant))
                TellSecurityChanged(types.Find(static t => t.SecurityRelevant)!); // Safe: Exists just said so
            return affected;
        }
        finally
        {
            Leave(nested);
        }
    }
}
