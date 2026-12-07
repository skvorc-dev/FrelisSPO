using System.Linq.Expressions;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.ObjectSpace;

// Queries and key lookups on a non-persistent class through the source the application registered (D-184 (1), card P1.F5b.11). The source runs
// in the ObjectSpace's own process, on the side whose model registered it; nothing of it goes over the wire or to a database.
internal sealed partial class SpoObjectSpace
{
    // A path that would send a statement or a request for a class that is never stored: cursor pages, streams, SQL text, whatever else a source
    // is not asked for (SPO1318). Lists, single results, counts and lookups ask the source before they come here.
    internal static void RefuseNonPersistentStatement(EntityInfo info)
    {
        if (info.IsNonPersistent)
            throw new SpoObjectSpaceException(SpoObjectSpaceException.NonPersistentNotQueryable, CoreMessages.ObjectSpaceNonPersistentNotQueryable(info.Metadata.ClrName));
    }

    private NonPersistentSource? SourceOf(EntityInfo? info) =>
        info is { IsNonPersistent: true } && model.NonPersistentSources.TryGetValue(info.Metadata.ClrName, out var source) ? source : null;

    private NonPersistentSource? SourceFor(Type type) => SourceOf(model.FindEntity(type));

    // What the library would have to enforce on rows it does not hold fails closed: it cannot filter, mask or withhold what a source returns.
    // The class declares none (SPO1325 at activation); what a data layer registers answers per context, so it is asked here.
    private void CheckSourceRead(EntityInfo info)
    {
        CheckReadGranted(info);
        if ((!IsSystem && rowScope.Seam?.For(info, SpoOperation.Read) is not null) || rowScope.Grants?.Of(info) is { WithholdsReads: true })
            throw new SpoObjectSpaceException(SpoObjectSpaceException.SourceRestricted, CoreMessages.ObjectSpaceSourceRestricted(info.Metadata.ClrName));
    }

    private async Task<List<T>> SourceListAsync<T>(bool async, EntityInfo info, NonPersistentSource source, Expression expression, CancellationToken ct)
    {
        var query = SourceQuery.Read(expression, info, scalar: false);
        CheckSourceRead(info);
        var items = await source.LoadAsync(async, info, model, Context, query.Filter, query.Sort, query.Skip, query.Take, ct);
        return Attach<T>(info, items, query.Take);
    }

    private async Task<TResult> SourceScalarAsync<TResult>(bool async, EntityInfo info, NonPersistentSource source, Expression expression, CancellationToken ct)
    {
        var query = SourceQuery.Read(expression, info, scalar: true);
        CheckSourceRead(info);
        if (query.Terminal is QueryTerminal.Count or QueryTerminal.LongCount or QueryTerminal.Any)
        {
            var count = await source.CountAsync(async, info, model, Context, query.Filter, ct);
            object counted = query.Terminal switch
            {
                QueryTerminal.Count => checked((int)count),
                QueryTerminal.LongCount => count,
                _ => count > 0,
            };
            return (TResult)counted;
        }
        var wanted = query.Terminal is QueryTerminal.Single or QueryTerminal.SingleOrDefault ? 2 : 1;
        var take = query.Take is { } asked ? Math.Min(asked, wanted) : wanted;
        var found = Attach<object>(info, await source.LoadAsync(async, info, model, Context, query.Filter, query.Sort, query.Skip, take, ct), take);
        object? result = found.Count switch
        {
            0 => query.Terminal is QueryTerminal.First or QueryTerminal.Single
                ? throw new InvalidOperationException(CoreMessages.QuerySequenceEmpty)
                : null,
            > 1 when wanted == 2 => throw new InvalidOperationException(CoreMessages.QuerySequenceMoreThanOne),
            _ => found[0],
        };
        return (TResult)result!;
    }

    private async ValueTask<SPOLiteObject?> SourceFindAsync(bool async, EntityInfo info, NonPersistentSource source, SpoKeyValue key, CancellationToken ct)
    {
        CheckSourceRead(info);
        if (await source.FindAsync(async, info, Context, key, ct) is not { } item)
            return null;
        var attached = Attach<object>(info, [item], null);
        if (attached.Count == 0)
            return null;
        var entity = (SPOLiteObject)attached[0];
        // A source that answers another object than the one asked for is a broken source, not a result.
        return info.KeyOf(entity) == key ? entity : throw SourceUnusable(info);
    }

    private async Task<T?> SourceFindObjectAsync<T>(bool async, EntityInfo info, NonPersistentSource source, Expression<Func<T, bool>>? predicate, SpoFilter? filter, CancellationToken ct)
        where T : class
    {
        filter ??= FilterBuilder.Build(predicate!); // Safe: without a filter the predicate was checked by the caller.
        CheckSourceRead(info);
        // As for a stored class, only Id == value looks in the identity map first.
        if (filter.Root is SpoFilterComparison { Field: "Id", Operator: SpoComparisonOperator.Equal, Value: SpoFilterLiteral { Value: { } keyValue } }
            && TrackedByKey<T>(info, keyValue, out var hit))
            return hit;
        // Otherwise one object is asked for. One that is marked for delete here is not a result, and no more are asked for.
        var attached = Attach<T>(info, await source.LoadAsync(async, info, model, Context, filter, [], null, 1, ct), 1);
        return attached.Count == 0 ? null : attached[0];
    }

    // The objects of a source join this ObjectSpace as loaded objects. The identity map comes first: what this ObjectSpace holds for a key, then
    // what an ancestor holds (copied), then the object the source gave. An object marked for delete is not a result.
    private List<T> Attach<T>(EntityInfo info, IReadOnlyList<SPOLiteObject> items, int? take)
    {
        // The library never trims: a source that answers more than it was asked for is broken.
        if (take is { } most && items.Count > most)
            throw SourceUnusable(info);
        var results = new List<T>(items.Count);
        // One answer holds a key once: the library never drops or merges what a source returns.
        var answered = items.Count > 1 ? new HashSet<SpoKeyValue>(items.Count) : null;
        foreach (var item in items)
        {
            if (item is null || model.FindEntity(item.GetType()) != info)
                throw SourceUnusable(info);
            if (info.HasEmptyStringKey(item) || !info.TryKeyOf(item, out var key) || (info.HasGuidKey && key == (SpoKeyValue)Guid.Empty))
                throw SourceUnusable(info);
            if (answered is not null && !answered.Add(key!))
                throw SourceUnusable(info);
            if (map.TryGetValue((info.Identity, key!), out var held))
            {
                if (!held.PendingDelete)
                    results.Add((T)(object)held.Entity);
                continue;
            }
            if (parent is not null)
            {
                if (ChainHides(info.Identity, key!))
                    continue;
                if (CopyFromChain(info, key!, includeNew: true, out var from) is { } copy)
                {
                    results.Add((T)(object)TrackLoaded(info, copy, key!, from));
                    continue;
                }
            }
            // An object of another ObjectSpace, and one that refers to such an object, never joins.
            if (item.SpoOwner is not null || item.SpoIsReadOnly || RefersToForeignObject(info, item))
                throw SourceUnusable(info);
            Join(item, SlotCountOf(info, item), readOnly: false);
            item.SpoBeginLoading();
            item.SpoEndLoading(); // what the source set is the loaded state: nothing is pending
            results.Add((T)(object)TrackLoaded(info, item, key!));
        }
        return results;
    }

    private bool RefersToForeignObject(EntityInfo info, SPOLiteObject item)
    {
        foreach (var association in info.Metadata.Associations)
            if (association.Kind == AssociationKind.Reference && association.GetValue(item) is SPOLiteObject target && target.SpoOwner is { } owner
                && !ReferenceEquals(owner, this))
                return true;
        return false;
    }

    private static SpoObjectSpaceException SourceUnusable(EntityInfo info) =>
        new(SpoObjectSpaceException.SourceResultUnusable, CoreMessages.ObjectSpaceSourceResultUnusable(info.Metadata.ClrName));
}
