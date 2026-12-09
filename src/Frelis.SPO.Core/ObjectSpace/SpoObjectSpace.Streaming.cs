using System.Linq.Expressions;
using System.Runtime.CompilerServices;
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
    private sealed record StreamPlan(SpoQuery Query, Projection? Projection, Func<IReadOnlyList<object?>, object?>? Project, EntityInfo Info, bool ReadOnly);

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
        var scoped = rowScope.Query(query);
        ignoringScope = null;
        return new StreamPlan(scoped, projection, project, info, readOnly);
    }

    // Turns one row into the element: a projection as it is, an entity through the identity map (or untracked when read-only).
    // False for a row of an object this ObjectSpace holds marked for delete, which the list reads leave out too.
    private bool TryMakeStreamed<T>(StreamPlan plan, IReadOnlyList<object?> read, out T item)
    {
        if (plan.Projection is { } projection)
        {
            item = (T)projection.Build(read)!;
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

    private void RefuseNestedStream(bool nested)
    {
        // A stream inside a hook would hold the ObjectSpace for the rest of the hook's caller, also as a call on another one of the tree.
        var tree = RootSpace;
        if (nested || tree.callDepth > 1)
            throw new SpoObjectSpaceException(SpoObjectSpaceException.HookCallRefused, CoreMessages.ObjectSpaceHookCallRefused("AsEnumerable", tree.userCodeName ?? string.Empty));
    }

    /// <summary>Streams the query's objects: the ObjectSpace is busy until the sequence is disposed.</summary>
    internal IEnumerable<T> StreamQuery<T>(Type entityType, Expression expression)
    {
        RefuseRemote("AsEnumerable");
        var nested = Enter(CallKind.Read, "AsEnumerable");
        StreamPlan? plan = null;
        var count = 0;
        List<string>? keys = null;
        try
        {
            RefuseNestedStream(nested);
            var ct = BeginCall(nested, default, false, "AsAsyncEnumerable");
            plan = PlanStream(entityType, expression);
            var auditReads = model.AuditReadTable is not null && model.ResolveAuditLevel(plan.Info.Metadata) >= Frelis.SPO.Abstractions.Audit.SpoAuditLevel.Reads;
            var cap = model.AuditOptions.ReadKeyCapValue;
            using (var rows = connection.Stream(plan.Query).GetEnumerator())
            {
                while (true)
                {
                    Checkpoint(ct);
                    if (!rows.MoveNext())
                        break;
                    if (TryMakeStreamed<T>(plan, rows.Current, out var item))
                    {
                        count++;
                        if (auditReads && plan.Projection is null && plan.Project is null && item is not null && (keys?.Count ?? 0) <= cap
                            && Audit.AuditEntryBuilder.KeyTextOf(plan.Info, item) is { } k)
                            (keys ??= []).Add(k);
                        yield return item;
                    }
                }
            }
            if (auditReads && count > 0)
                RecordReadAuditAsync(false, plan.Info, "stream", plan.Query.Where, count, keys, default).GetAwaiter().GetResult();
            if (count > 0)
                RecordJoinedReadAuditAsync(false, plan.Projection, plan.Query, "stream", count, default).GetAwaiter().GetResult();
        }
        finally
        {
            Leave(nested);
        }
    }

    /// <summary>The async twin of <see cref="StreamQuery{T}"/>.</summary>
    internal async IAsyncEnumerable<T> StreamQueryAsync<T>(Type entityType, Expression expression, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        RefuseRemote("AsAsyncEnumerable");
        var nested = Enter(CallKind.Read, "AsAsyncEnumerable");
        StreamPlan? plan = null;
        var count = 0;
        List<string>? keys = null;
        try
        {
            RefuseNestedStream(nested);
            var ct = BeginCall(nested, cancellationToken, true, "AsAsyncEnumerable");
            await EnsureOpenAsync(true, ct).ConfigureAwait(false);
            plan = PlanStream(entityType, expression);
            var auditReads = model.AuditReadTable is not null && model.ResolveAuditLevel(plan.Info.Metadata) >= Frelis.SPO.Abstractions.Audit.SpoAuditLevel.Reads;
            var cap = model.AuditOptions.ReadKeyCapValue;
            await foreach (var read in connection.StreamAsync(plan.Query, ct).ConfigureAwait(false))
            {
                Checkpoint(ct);
                if (TryMakeStreamed<T>(plan, read, out var item))
                {
                    count++;
                    if (auditReads && plan.Projection is null && plan.Project is null && item is not null && (keys?.Count ?? 0) <= cap
                        && Audit.AuditEntryBuilder.KeyTextOf(plan.Info, item) is { } k)
                        (keys ??= []).Add(k);
                    yield return item;
                }
            }
            if (auditReads && count > 0)
                await RecordReadAuditAsync(true, plan.Info, "stream", plan.Query.Where, count, keys, ct).ConfigureAwait(false);
            if (count > 0)
                await RecordJoinedReadAuditAsync(true, plan.Projection, plan.Query, "stream", count, ct).ConfigureAwait(false);
        }
        finally
        {
            Leave(nested);
        }
    }
}
