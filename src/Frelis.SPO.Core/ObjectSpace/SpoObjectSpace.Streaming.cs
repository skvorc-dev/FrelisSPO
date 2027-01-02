using System.Linq.Expressions;
using System.Runtime.CompilerServices;
using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Resources;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Core.ObjectSpace;

// Streaming (card P1.F18.6a, D-91): one open reader, objects made row by row. The ObjectSpace is busy from the first row until the
// sequence is disposed, so every other call is SPO1010 (Cancel() and the token getter never enter); the loop's own hooks are fine.
internal sealed partial class SpoObjectSpace
{
    // Bounds the write of a stream's end entry when the ObjectSpace has no per-call timeout.
    private static readonly TimeSpan StreamEndAuditTimeout = TimeSpan.FromSeconds(30);

    private sealed record StreamPlan(SpoQuery Query, Projection? Projection, Func<IReadOnlyList<object?>, object?>? Project,
        EntityInfo Info, bool ReadOnly, bool HasRowCompany, ProjectionCompanies? ProjectionCompanies);

    private StreamPlan PlanStream(Type entityType, Expression expression)
    {
        var info = InfoFor(entityType);
        TraceAs(SpoTraceOperation.Query, info);
        (var query, var terminal, var projection, var project, _, var includes, _, var readOnly, var ignored, info) =
            QueryTranslator.Translate(expression, info, (connection as ISqlDialectProvider)?.Dialect, InfoFor, this, model.FindEntity,
                model.OrderingCollations);
        // Not streamed: a single result, a scalar, or a query that loads more statements (Include comes with chunked streaming).
        if (terminal != QueryTerminal.List)
            throw SpoQueryNotSupportedException.ForOperator(nameof(Queryable));
        if (includes.Count > 0)
            throw SpoQueryNotSupportedException.ForOperator(nameof(SpoQueryableExtensions.Include));
        // D-93, card P1.F16.4: a protected value needs its key while the rows are still coming, on the connection the stream holds open.
        if ((info.HasProtected || info.ProtectedFileNameColumn >= 0) && project is null && projection is null)
            throw SpoQueryNotSupportedException.ForProtected(info.HasProtected ? info.Protected[0].Property.ClrName : "FileName");
        IgnoreFilters(info, ignored);
        CheckReadGranted(info); // D-178 (1): before any statement
        CheckJoinedReadGranted(projection);
        var withCompany = NeedsRowCompanyForReadAudit(info) && projection is null && project is null && query.Columns is null && query.Grouping is null;
        var scoped = withCompany ? rowScope.QueryWithCompany(query) : rowScope.Query(query);
        var companies = projection is null ? null : AddProjectionCompanies(info, projection, ref scoped);
        ignoringScope = null;
        return new StreamPlan(scoped, projection, project, info, readOnly, withCompany, companies);
    }

    // Turns one row into the element: a projection as it is, an entity through the identity map (or untracked when read-only).
    // False for a row of an object this ObjectSpace holds marked for delete, which the list reads leave out too.
    private bool TryMakeStreamed<T>(StreamPlan plan, IReadOnlyList<object?> read, out T item)
    {
        if (plan.Projection is { } projection)
        {
            item = (T)projection.Build(plan.ProjectionCompanies?.Read(read) ?? read)!;
            plan.ProjectionCompanies?.Count(read);
            return true;
        }
        if (plan.Project is { } project)
        {
            item = (T)project(read)!;
            return true;
        }
        var info = plan.Info;
        if (info.IsView)
        {
            item = (T)MaterializeView(info, read);
            return true;
        }
        var (rowInfo, row) = info.Levels is null ? (info, read) : model.ConcreteRow(info, read, rowScope.Grants);
        if (plan.ReadOnly)
        {
            item = (T)(object)Materialize(rowInfo, row, readOnly: true);
            return true;
        }
        var id = rowInfo.KeyOf(row);
        if (map.TryGetValue((info.Identity, id), out var existing))
        {
            item = existing.PendingDelete ? default! : (T)(object)existing.Entity; // the tracked instance wins, with its in-memory values
            return !existing.PendingDelete;
        }
        if (parent is not null && ChainHides(info.Identity, id))
        {
            item = default!;
            return false;
        }
        var entity = Materialize(rowInfo, row, deferLoaded: true);
        MapW[(info.Identity, id)] = NewLoaded(rowInfo, entity, id);
        try
        {
            AfterLoaded(rowInfo, entity, readOnly: false);
        }
        catch
        {
            // A hook that throws fails the load of the row: the new instance does not stay tracked.
            map.Remove((info.Identity, id));
            entity.SpoDetach();
            throw;
        }
        item = (T)(object)entity;
        return true;
    }

    // An iterator cannot catch around its yield, so each step of the reader is typed on its own (D-86).
    private T Typed<T>(Func<T> step)
    {
        try
        {
            return step();
        }
        catch (Exception failure) when (LockError(failure) is { } typed)
        {
            throw typed;
        }
    }

    private async ValueTask<T> TypedAsync<T>(ValueTask<T> step)
    {
        try
        {
            return await step.ConfigureAwait(false);
        }
        catch (Exception failure) when (LockError(failure) is { } typed)
        {
            throw typed;
        }
    }

    private async ValueTask TypedAsync(ValueTask step)
    {
        try
        {
            await step.ConfigureAwait(false);
        }
        catch (Exception failure) when (LockError(failure) is { } typed)
        {
            throw typed;
        }
    }

    private void RefuseNestedStream(bool nested)
    {
        // A stream inside a hook would hold the ObjectSpace for the rest of the hook's caller, also as a call on another one of the tree.
        var tree = RootSpace;
        if (nested || tree.callDepth > 1)
            throw new SpoObjectSpaceException(SpoObjectSpaceException.HookCallRefused, CoreMessages.ObjectSpaceHookCallRefused("AsEnumerable", tree.userCodeName ?? string.Empty));
    }

    private async ValueTask RecordStreamStartAsync(bool async, StreamPlan plan, CancellationToken ct)
    {
        try
        {
            var starts = PrepareProjectionReadAudits(plan.Info, plan.Projection, plan.Query, "stream-start", 0, null);
            try
            {
                await RecordReadAuditBatchAsync(async, connection, ReadAuditTransaction, model.ReadAuditChannel, starts, ct).ConfigureAwait(false);
            }
            catch when (model.AuditOptions.FailureMode == SpoAuditFailure.Block)
            {
                // The batch already retained all unwritten start entries. A refused start also owes a zero-row end for each
                // class, including a start whose commit acknowledgement was lost. This is one failed stream attempt.
                var root = RootSpace;
                var now = model.TimeProvider.GetUtcNow();
                foreach (var start in starts)
                    root.readAuditState!.Owed!.Add(start with
                    {
                        Id = SpoGuid.NewVersion7(model.TimeProvider, now),
                        OccurredAtUtc = Audit.AuditWriter.WholeMicroseconds(now),
                        FilterText = "stream" + start.FilterText!["stream-start".Length..],
                    });
                throw;
            }
        }
        catch when (model.AuditOptions.FailureMode == SpoAuditFailure.Log)
        {
            // Log is best effort. No read is refused because its start entry could not be recorded.
        }
    }

    private async ValueTask RecordStreamEndAsync(bool async, StreamPlan plan, int count, IReadOnlyList<string>? keys,
        ReadAuditGroups? companyRows, bool completed)
    {
        try
        {
            // The reader is closed before this runs. Even a cancelled stream needs its final count and capped keys, so the write does not
            // follow the caller's token; it has a deadline of its own, so closing a stream cannot wait on a blocked insert for good.
            using var deadline = new CancellationTokenSource(callTimeout is { } timeout && timeout > TimeSpan.Zero ? timeout : StreamEndAuditTimeout,
                CallTimeoutClock);
            if (companyRows is not null)
                await RecordGroupedKeyReadAuditAsync(async, plan.Info, "stream", plan.Query.Where, companyRows, deadline.Token).ConfigureAwait(false);
            else
                await RecordProjectionReadAuditAsync(async, plan.Info, plan.Projection, plan.Query, "stream", count, keys,
                    deadline.Token, plan.ProjectionCompanies).ConfigureAwait(false);
        }
        catch when (!completed || model.AuditOptions.FailureMode == SpoAuditFailure.Log)
        {
            // Preserve a consumer/reader exception or cancellation, and let disposal finish. A failed Block entry is owed
            // on the ObjectSpace by the ordinary read recorder. Normal completion propagates its audit failure.
        }
    }

    /// <summary>Streams the query's objects: the ObjectSpace is busy until the sequence is disposed.</summary>
    internal IEnumerable<T> StreamQuery<T>(Type entityType, Expression expression)
    {
        RefuseRemote("AsEnumerable");
        var nested = Enter(CallKind.Read, "AsEnumerable");
        StreamPlan? plan = null;
        var auditStarted = false;
        var completed = false;
        var count = 0;
        List<string>? keys = null;
        ReadAuditGroups? companyRows = null;
        try
        {
            RefuseNestedStream(nested);
            var ct = BeginReadCallAsync(nested, default, false, "AsAsyncEnumerable").GetAwaiter().GetResult();
            plan = PlanStream(entityType, expression);
            var auditReads = AuditsReads(plan.Info);
            var cap = model.AuditOptions.ReadKeyCapValue;
            if (model.AuditReadTable is not null)
            {
                RecordStreamStartAsync(false, plan, ct).GetAwaiter().GetResult();
                auditStarted = true;
            }
            using (var rows = Typed(() => connection.Stream(plan.Query).GetEnumerator()))
            {
                Func<bool> next = rows.MoveNext;
                while (true)
                {
                    Checkpoint(ct);
                    if (!Typed(next))
                        break;
                    var raw = rows.Current;
                    if (TryMakeStreamed<T>(plan, raw, out var item))
                    {
                        count++;
                        if (auditReads && plan.Projection is null && plan.Project is null && item is not null)
                        {
                            var k = Audit.AuditEntryBuilder.KeyTextOf(plan.Info, item);
                            if (plan.HasRowCompany)
                            {
                                var comp = raw[^1] as Guid?;
                                if (comp is { } g)
                                    CompaniesW.AddOrUpdate(item, g);
                                (companyRows ??= new ReadAuditGroups(model.AuditOptions.ReadKeyProbeLimit)).Add(k, comp);
                            }
                            else if ((keys?.Count ?? 0) <= cap && k is not null)
                                (keys ??= []).Add(k);
                        }
                        yield return item;
                    }
                }
            }
            Checkpoint(ct);
            completed = true;
        }
        finally
        {
            try
            {
                if (auditStarted)
                    RecordStreamEndAsync(false, plan!, count, keys, companyRows, completed).GetAwaiter().GetResult();
            }
            finally
            {
                Leave(nested);
            }
        }
    }

    /// <summary>The async twin of <see cref="StreamQuery{T}"/>.</summary>
    internal async IAsyncEnumerable<T> StreamQueryAsync<T>(Type entityType, Expression expression, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        RefuseRemote("AsAsyncEnumerable");
        var nested = Enter(CallKind.Read, "AsAsyncEnumerable");
        StreamPlan? plan = null;
        var auditStarted = false;
        var completed = false;
        var count = 0;
        List<string>? keys = null;
        ReadAuditGroups? companyRows = null;
        try
        {
            RefuseNestedStream(nested);
            var ct = await BeginReadCallAsync(nested, cancellationToken, true, "AsAsyncEnumerable").ConfigureAwait(false);
            await EnsureOpenAsync(true, ct).ConfigureAwait(false);
            plan = PlanStream(entityType, expression);
            var auditReads = AuditsReads(plan.Info);
            var cap = model.AuditOptions.ReadKeyCapValue;
            if (model.AuditReadTable is not null)
            {
                await RecordStreamStartAsync(true, plan, ct).ConfigureAwait(false);
                auditStarted = true;
            }
            var rows = connection.StreamAsync(plan.Query, ct).GetAsyncEnumerator(ct);
            await using (rows.ConfigureAwait(false))
            {
                while (true)
                {
                    var step = rows.MoveNextAsync();
                    if (!(step.IsCompletedSuccessfully ? step.Result : await TypedAsync(step).ConfigureAwait(false)))
                        break;
                    var read = rows.Current;
                    Checkpoint(ct);
                    if (TryMakeStreamed<T>(plan, read, out var item))
                    {
                        count++;
                        if (auditReads && plan.Projection is null && plan.Project is null && item is not null)
                        {
                            var k = Audit.AuditEntryBuilder.KeyTextOf(plan.Info, item);
                            if (plan.HasRowCompany)
                            {
                                var comp = read[^1] as Guid?;
                                if (comp is { } g)
                                    CompaniesW.AddOrUpdate(item, g);
                                (companyRows ??= new ReadAuditGroups(model.AuditOptions.ReadKeyProbeLimit)).Add(k, comp);
                            }
                            else if ((keys?.Count ?? 0) <= cap && k is not null)
                                (keys ??= []).Add(k);
                        }
                        yield return item;
                    }
                }
            }
            Checkpoint(ct);
            completed = true;
        }
        finally
        {
            try
            {
                if (auditStarted)
                    await RecordStreamEndAsync(true, plan!, count, keys, companyRows, completed).ConfigureAwait(false);
            }
            finally
            {
                Leave(nested);
            }
        }
    }
}
