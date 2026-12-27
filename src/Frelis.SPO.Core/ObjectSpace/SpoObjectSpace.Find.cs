using System.Linq.Expressions;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Core.ObjectSpace;

// FindObject and FindObjectAsync (P1.F5.1b, D-80): the first object that matches a predicate or a SpoFilter (card P1.F18.5b), by key order, or null.
internal sealed partial class SpoObjectSpace
{
    public T? FindObject<T>(Expression<Func<T, bool>> predicate) where T : class =>
        FindCoreAsync(false, predicate, null, default).GetAwaiter().GetResult();

    public Task<T?> FindObjectAsync<T>(Expression<Func<T, bool>> predicate, CancellationToken cancellationToken = default) where T : class
    {
        ArgumentNullException.ThrowIfNull(predicate);
        cancellationToken.ThrowIfCancellationRequested();
        return FindCoreAsync(true, predicate, null, cancellationToken);
    }

    public T? FindObject<T>(SpoFilter filter) where T : class
    {
        CheckFilter<T>(filter);
        return FindCoreAsync<T>(false, null, filter, default).GetAwaiter().GetResult();
    }

    public Task<T?> FindObjectAsync<T>(SpoFilter filter, CancellationToken cancellationToken = default) where T : class
    {
        CheckFilter<T>(filter);
        cancellationToken.ThrowIfCancellationRequested();
        return FindCoreAsync<T>(true, null, filter, cancellationToken);
    }

    /// <summary>Refuses a filter built for a class that <typeparamref name="T"/> is not: its fields are matched by name.</summary>
    internal static void CheckFilter<T>(SpoFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        if (filter.EntityType is { } type && !type.IsAssignableFrom(typeof(T)))
            throw new ArgumentException(Abstractions.Resources.AbstractionsMessages.FilterOtherEntity(type.Name, typeof(T).Name), nameof(filter));
    }

    internal SpoPredicate FilterPredicate(SpoFilter filter, EntityInfo info, List<SpoReferenceJoin>? joins = null) =>
        FilterPredicate(filter, info, joins, out _);

    internal SpoPredicate RenderFilter(SpoFilter filter, EntityInfo info, List<FindSlot>? slots, List<SpoReferenceJoin>? joins) =>
        FilterRenderer.Render(filter, info, Context, Dialect, model.Provider.Name, slots, joins, model.FindEntity, this);

    // Saved filters bind through the same renderer on a miss and after a refusal to cache.
    private SpoPredicate FilterPredicate(SpoFilter filter, EntityInfo info, List<SpoReferenceJoin>? joins, out SpoRenderSlot? render)
    {
        render = null;
        if (model.StatementCache is not { } cache)
            return RenderFilter(filter, info, null, joins);
        if (FilterRenderer.Scan(filter, info, Dialect, model.FindEntity, allowReferences: joins is not null) is not { } shape
            || !TryPlanKey("filter:", shape.Key, info, out var key))
        {
            cache.NoteUncacheable();
            return RenderFilter(filter, info, null, joins);
        }

        var known = cache.TryGet(StatementPartition.Queries, key)?.Binding as FindPlan;
        openedTrace?.NoteCache(known is not null);
        if (known is { } plan)
        {
            var built = plan.Build(shape.Values);
            if (cache.Verify)
            {
                List<SpoReferenceJoin>? verificationJoins = joins is null ? null : [];
                var cold = RenderFilter(filter, info, null, verificationJoins);
                if (!PredicateEquality.Same(built, cold) || !PredicateEquality.SameReferences(plan.References, verificationJoins))
                    throw new StatementCacheMismatchException();
            }
            AddFilterJoins(joins, plan.References);
            render = plan.Render;
            return built;
        }

        var slots = new List<FindSlot>(shape.Values.Count);
        List<SpoReferenceJoin>? added = joins is null ? null : [];
        var predicate = RenderFilter(filter, info, slots, added);
        AddFilterJoins(joins, added);
        if (Agree(slots, shape.Values)
            && FindPlan.TryCreate(predicate, slots, added, NewRenderSlot(cache)) is { } made)
        {
            render = made.Render;
            cache.Add(StatementPartition.Queries, key, new StatementCacheEntry(string.Empty, [], made));
        }
        else
            cache.NoteUncacheable();
        return predicate;
    }

    private static void AddFilterJoins(List<SpoReferenceJoin>? joins, IReadOnlyList<SpoReferenceJoin>? added)
    {
        if (joins is null || added is null)
            return;
        foreach (var join in added)
            if (!joins.Exists(current => current.Path == join.Path))
                joins.Add(join);
    }

    /// <summary>
    /// One statement: <c>WHERE predicate</c>, ordered by the key, limited to one row; the result is tracked as a query result is.
    /// </summary>
    /// <remarks>
    /// The predicate is translated once per expression shape (the Queries partition of the layer's statement cache, card P1.F6b.3): a scan builds the shape key and reads the
    /// values, and a known shape only takes the new values, with the translator's value checks run again. A shape the scan cannot
    /// key is translated each time, so everything the translator refuses is refused the same way (SPO1013, never client-side
    /// evaluation). A predicate that is only <c>x.Id == value</c> looks in the identity map first and runs no statement on a hit.
    /// Objects that are only pending in memory are not searched: like every query, this reads the database.
    /// </remarks>
    private Task<T?> FindCoreAsync<T>(bool async, Expression<Func<T, bool>>? predicate, SpoFilter? filter, CancellationToken ct) where T : class =>
        CanRetryRead ? FindRetryingAsync(async, predicate, filter, ct) : FindCoreOnceAsync(async, predicate, filter, ct);

    private Task<T?> FindRetryingAsync<T>(bool async, Expression<Func<T, bool>>? predicate, SpoFilter? filter, CancellationToken ct) where T : class =>
        RetryReadAsync(async, "find", ct, () => FindCoreOnceAsync(async, predicate, filter, ct));

    private async Task<T?> FindCoreOnceAsync<T>(bool async, Expression<Func<T, bool>>? predicate, SpoFilter? filter, CancellationToken ct) where T : class
    {
        if (filter is null)
            ArgumentNullException.ThrowIfNull(predicate);
        var nested = Enter(CallKind.Read, "FindObject");
        try
        {
            ct = await BeginReadCallAsync(nested, ct, async, "FindObjectAsync").ConfigureAwait(false);
            if (model.FindEntity(typeof(T)) is { } sourced && SourceOf(sourced) is { } source)
                return await SourceFindObjectAsync(async, sourced, source, predicate, filter, ct);
            await EnsureOpenAsync(async, ct);
            var info = QueryableInfo(typeof(T));
            if (remote is not null)
            {
                var answered = await FindRemoteAsync<T>(async, info, predicate, filter, ct);
                // D-180: as below. A tracked object found in the identity map has its references loaded already, so this costs it nothing.
                if (answered is not null && Fills(info))
                    await FillAtLoadAsync(async, [answered], ct);
                return answered;
            }
            CheckReadGranted(info); // D-178 (1): before the identity map and any statement
            SpoPredicate where;
            SpoRenderSlot? render = null;
            List<SpoReferenceJoin> joins = []; // card P1.F18.27: a reference path in the predicate joins as it does in Where
            if (filter is not null)
            {
                // Only Id == value: the identity map first, as for a lambda.
                if (filter.Root is SpoFilterComparison { Field: "Id", Operator: SpoComparisonOperator.Equal, Value: SpoFilterLiteral { Value: var keyValue } }
                    && TrackedByKey<T>(info, keyValue, out var hit))
                    return hit;
                where = FilterPredicate(filter, info, joins, out render);
            }
            else if (FindShape.TryScan(predicate!, info, out var shape, model.FindEntity, Dialect)) // Safe: without a filter the predicate was checked above.
            {
                if (shape.KeyValue is { } keyValue && TrackedByKey<T>(info, keyValue, out var hit))
                    return hit;

                where = FindPredicate(predicate!, info, shape, joins, out render); // Safe: as above.
            }
            else
            {
                // The scan read some values before it gave up: the translator takes them from its tape, so nothing is evaluated twice (card P1.F6.5).
                model.StatementCache?.NoteUncacheable();
                where = QueryTranslator.TranslatePredicate(predicate!, info, Dialect, [], model.FindEntity, shape.Tape.ForTranslator, joins, this); // Safe: as above.
            }

            // Only an entity that keeps soft delete filters deleted rows (D-50, D-52).
            if (info.HasSoftDelete)
                where = new SpoAndPredicate(where, info.DeletedRows(false));
            // Entities pending delete are dropped after the read, so one row more is read for each of them.
            var pendingDeletes = PendingDeletesOf(info);
            var query = new SpoQuery(info.Table, where, [new SpoOrdering(info.Table.PrimaryKey[0], false)], null, 1 + pendingDeletes) { Render = render };
            if (joins.Count > 0)
                query = query with { Alias = QueryTranslator.PathAlias, References = [.. joins] };
            TraceAs(Diagnostics.SpoTraceOperation.Query, info);
            var found = await LoadEntitiesAsync<T>(async, info, query, ct);
            if (found.Count == 0)
                return null;
            if (model.AuditReadTable is not null)
                await RecordEntityListReadAuditAsync(async, info, "page", query.Where, found, ct);
            // One object, returned on its own: it batches with no list any more (D-83).
            if (grouped && found[0] is SPOLiteObject alone)
                Ungroup(TrackedOf(alone));
            // D-180: the backing-field references of the object found (one keyed load per reference for this one owner).
            if (Fills(info))
                await FillAtLoadAsync(async, [found[0]], ct);
            return found[0];
        }
        catch (Exception failure) when (LockError(failure) is { } locked)
        {
            throw locked; // D-86: the provider's lock error as the typed one, with the provider's exception inside
        }
        finally
        {
            Leave(nested);
        }
    }

    // A tracked object for the key: found (true, including a new object; null when the tracked object is hidden), or not tracked (false).
    private bool TrackedByKey<T>(EntityInfo info, object keyValue, out T? found) where T : class
    {
        var key = new SpoKeyValue(keyValue);
        if (info.Fits(key) && map.TryGetValue((info.Identity, key), out var tracked))
        {
            // What a query would leave out is not found here either: a pending delete, and a row loaded as soft-deleted.
            var hidden = tracked.PendingDelete || (info.HasSoftDelete && tracked.Entity.SpoHasSystemFields && tracked.Entity.SystemIsDeleted);
            // The key is shared by the classes of a hierarchy: an object of another class is not one of this class.
            found = hidden ? null : tracked.Entity as T;
            return true;
        }
        found = null;
        return false;
    }

    private static bool Agree(List<FindSlot> slots, List<object?> values)
    {
        if (slots.Count != values.Count)
            return false;
        for (var i = 0; i < slots.Count; i++)
            if (!ReferenceEquals(slots[i].Raw, values[i]) && !Equals(slots[i].Raw, values[i]))
                return false;
        return true;
    }
}
