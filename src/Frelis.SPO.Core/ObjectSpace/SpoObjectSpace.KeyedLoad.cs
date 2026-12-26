using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Resources;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Core.ObjectSpace;

// The one path that reads related rows (D-83, card P1.F5c.2): "the targets of association A for these owners". Include, ThenInclude,
// Load and LoadAsync call it and nothing else reads related rows, so the identity map and, from later steps, the row restrictions and
// the hierarchy cover every load.
internal sealed partial class SpoObjectSpace
{
    /// <summary>The places later steps fill in; a test replaces them with a double.</summary>
    internal KeyedLoadSeams KeyedLoad { get; set; } = KeyedLoadSeams.None;

    // The tracked objects whose reference changed since the last commit or rollback: their rows no longer say which object they refer
    // to, so a collection load asks them instead of trusting the key list (a moved child appears only under its new owner).
    private HashSet<SPOLiteObject>? movedReferences;

    void ISpoObjectOwner.OnReferenceChanged(SPOLiteObject entity) =>
        (movedReferences ??= new HashSet<SPOLiteObject>(ReferenceEqualityComparer.Instance)).Add(entity);

    // After a commit, a rollback or a reload: an object without changes is what its row says again, and one that left the space is not asked.
    private void PruneMovedReferences()
    {
        if (movedReferences is null)
            return;
        movedReferences.RemoveWhere(static entity => !entity.SpoHasChanges || entity.SpoOwner is null);
        if (movedReferences.Count == 0)
            movedReferences = null;
    }

    /// <summary>
    /// Loads the targets of <paramref name="association"/> for <paramref name="owners"/>: one keyed query per chunk of keys, rows through
    /// the identity map (a tracked instance wins with its values, a row marked for delete stays hidden), both ends fixed up, and the
    /// association marked loaded for every owner. Returns the loaded targets, for the next level of an include path.
    /// The targets of one call form one load group (card P1.F5c.4b), so their own lazy loads batch too.
    /// </summary>
    private async Task<List<object>> LoadAssociationAsync(
        bool async, EntityInfo ownerInfo, AssociationMetadata association, EntityInfo declaredTarget, IReadOnlyList<object> owners, bool includeDeleted, CancellationToken ct, bool cacheRender = false, bool auditRead = false)
    {
        if (owners.Count == 0)
            return [];
        var target = KeyedLoad.RowType(declaredTarget);
        var loaded = association.Kind == AssociationKind.Reference
            ? await LoadReferenceTargetsAsync(async, ownerInfo, association, target, owners, ct, cacheRender, auditRead)
            : await LoadCollectionItemsAsync(async, ownerInfo, association, target, owners, includeDeleted, ct, cacheRender, auditRead);
        NoteIncluded(loaded); // D-180: the objects an include tree loads are filled after it
        return loaded;
    }

    private async Task<List<object>> LoadReferenceTargetsAsync(
        bool async, EntityInfo ownerInfo, AssociationMetadata association, EntityInfo target, IReadOnlyList<object> owners, CancellationToken ct, bool cacheRender, bool auditRead)
    {
        // The key each owner's reference holds in memory, through the generated delegate of the reference's field; null when it is empty.
        var number = association.ForeignKeyFieldNumbers[0];
        var storedKey = ownerInfo.Metadata.Properties.First(p => p.Number == number).GetValue!;
        var keys = owners.Select(o => storedKey(o)).OfType<object>().Distinct().ToList();
        // A soft-deleted target is loaded: a reference that loads as null would look like a broken row (D-63).
        // One target is an object loaded on its own; more are the list their own lazy loads batch over.
        var group = keys.Count > 1 ? GroupFor(target, keys.Count) : null;
        // Which marked rows this read brings; a hook of a loaded row may load references of its own, so the outer set is kept.
        var outer = droppedForMark;
        droppedForMark = null;
        List<object?> rows;
        HashSet<Tracked>? dropped;
        try
        {
            rows = await ReadTargetsAsync(async, target, keys, ct, group,
                new StatementCause(false, ownerInfo.Metadata.ClrName + "." + association.Name), cacheRender);
            dropped = droppedForMark;
        }
        finally
        {
            droppedForMark = outer;
        }
        group?.Close();
        var found = rows.OfType<object>().ToDictionary(e => target.KeyOf(e).ValueAt(0));
        // D-84: a reference declared as a class below a root reads only that class's rows; a key that found none may point at a row of
        // another class, which is inconsistent data, never an empty reference.
        if (target.Metadata.Hierarchy is { } hierarchy && found.Count < keys.Count
            && keys.Where(k => !found.ContainsKey(k) && !(map.TryGetValue((target.Identity, new SpoKeyValue(k)), out var known) && known.IsNew)).ToList() is { Count: > 0 } missing)
            await RefuseMistypedTargetsAsync(async, ownerInfo, association, target, hierarchy, missing, ct);
        if (auditRead && AuditsReads(target) && found.Count > 0)
            await RecordEntityListReadAuditAsync(async, target, "load", null, found.Values.ToList(), ct);
        if (group is null && grouped && readOnlyRows is null)
            foreach (var alone in found.Values)
                Ungroup(TrackedOf((SPOLiteObject)alone));
        // A nested ObjectSpace: a target that is new in an ancestor has no row either, so it is copied from the chain (D-82).
        if (parent is not null && readOnlyRows is null)
            foreach (var key in keys)
                if (!found.ContainsKey(key))
                    CopyNewTarget(target, new SpoKeyValue(key));
        foreach (var owner in owners)
        {
            object? match = null;
            if (storedKey(owner) is { } key && !found.TryGetValue(key, out match)
                // A target that is new in this ObjectSpace has no row yet; the identity map knows it. The map holds every class of a
                // hierarchy under the root's identity, so the class is checked before the setter casts (D-84).
                && readOnlyRows is null && map.TryGetValue((target.Identity, new SpoKeyValue(key)), out var tracked) && HasNoRow(tracked) && !tracked.PendingDelete
                && association.TargetClrType.IsInstanceOfType(tracked.Entity))
                match = tracked.Entity;
            association.SetValue(owner, match);
            if (match is null && dropped is not null && readOnlyRows is null && storedKey(owner) is { } hidden
                && map.TryGetValue((target.Identity, new SpoKeyValue(hidden)), out var marked) && dropped.Contains(marked))
                NoteHiddenByMark((SPOLiteObject)owner, association);
        }
        return [.. found.Values];
    }

    // The rows a reference points at, by key. A class the context has no read grant for gives none: locally the read filter does that. On a remote
    // ObjectSpace the request is the one a direct read by keys sends, which the server refuses; the refusal of a reference's load is the empty
    // reference (security-seams.md). Only this path reads it so: a direct read of the class still throws, and the server answers both alike.
    private async Task<List<object?>> ReadTargetsAsync(
        bool async, EntityInfo target, List<object> keys, CancellationToken ct, LoadGroup? group, StatementCause? cause, bool cacheRender)
    {
        try
        {
            return await ReadByKeysAsync(async, target, target.Table.Columns[target.KeyColumns[0]].Name, keys, hideDeleted: false, ct, group,
                cause: cause, cacheRender: cacheRender);
        }
        catch (SpoAccessDeniedException denied) when (remote is not null && denied.ReasonCode == SpoAccessDeniedException.TypeNotGranted)
        {
            prefetched = null;
            return [];
        }
    }

    // The keys a derived-typed reference did not find, read again at the root: a row there is of another class (SPO1191).
    private async Task RefuseMistypedTargetsAsync(
        bool async, EntityInfo ownerInfo, AssociationMetadata association, EntityInfo target, HierarchyMetadata hierarchy, List<object> missing, CancellationToken ct)
    {
        if (model.FindEntity(hierarchy.RootId.Value) is not { } root)
            return;
        var rows = await ReadTargetsAsync(async, root, missing, ct, null, null, cacheRender: false);
        if (rows.OfType<object>().FirstOrDefault(e => !association.TargetClrType.IsInstanceOfType(e)) is not { } stored)
            return;
        // On a server a row of another class is no business of a caller who may not read that class: the error would tell it exists (SPO1191).
        if (RunningSide == SpoHookSide.Server && (model.FindEntity(stored.GetType()) is not { } storedInfo || RevealsRowsOf?.Invoke(storedInfo.Metadata.Id.Value) != true))
            return;
        throw new SpoObjectSpaceException(SpoObjectSpaceException.ReferenceTypeMismatch, CoreMessages.ObjectSpaceReferenceTypeMismatch(
                ownerInfo.Metadata.ClrName, association.Name, target.Metadata.ClrName, model.FindEntity(stored.GetType())?.Metadata.ClrName ?? stored.GetType().Name),
                root.KeyOf(stored));
    }

    private async Task<List<object>> LoadCollectionItemsAsync(
        bool async, EntityInfo ownerInfo, AssociationMetadata association, EntityInfo target, IReadOnlyList<object> owners, bool includeDeleted, CancellationToken ct, bool cacheRender, bool auditRead)
    {
        // A collection whose other end is a collection (many-to-many) loads through its link table.
        if (association.ForeignKeyFieldNumbers.Count == 0)
            return await LoadLinkedItemsAsync(async, ownerInfo, association, target, owners, includeDeleted, ct, auditRead);
        var wantedKeys = owners.Select(o => ownerInfo.KeyOf(o).ValueAt(0)).Distinct().ToList();
        // A nested ObjectSpace takes the collection of an owner its parent holds loaded from there, with no statement (card P1.F5b.7).
        var answered = CollectionsFromParent(ownerInfo, association, owners, includeDeleted);
        var ownerKeys = answered is null ? wantedKeys : wantedKeys.Where(k => !answered.ContainsKey(k)).ToList();
        var number = association.ForeignKeyFieldNumbers[0];
        var reference = target.Metadata.Properties.First(p => p.Number == number);
        var column = target.Table.Columns[target.FindColumn(reference.ClrName)].Name;
        // Children are found by the key their reference stores and are hidden when soft-deleted unless the query includes deleted rows (D-63).
        var loaded = GroupFor(target, owners.Count == 1 ? 4 : DefaultLoadCapacity);
        var rows = ownerKeys.Count == 0
            ? []
            : await ReadByKeysAsync(async, target, column, ownerKeys, hideDeleted: !includeDeleted, ct, loaded, ownerInfo, association, cacheRender: cacheRender);
        // The rows read from the database are distinct from objects added or copied from an ancestor in memory.
        if (auditRead && AuditsReads(target) && rows.Count > 0)
            await RecordEntityListReadAuditAsync(async, target, "load", null, rows.OfType<object>().ToList(), ct);

        // Membership is decided by the key each child's reference holds in memory, not by the row: a child that was moved to another
        // owner and not yet committed appears only under its new owner. Row order (primary key) first, then the children the rows did
        // not bring: the ones moved or created in memory.
        var byOwner = new Dictionary<object, List<object>>();
        var children = new List<object>(rows.Count);
        HashSet<object>? seen = movedReferences is null || readOnlyRows is not null ? null : new HashSet<object>(ReferenceEqualityComparer.Instance);
        foreach (var row in rows)
        {
            if (row is null)
                continue;
            children.Add(row);
            seen?.Add(row);
            Place(row);
        }
        if (answered is not null)
            foreach (var item in answered.Values.SelectMany(static list => list))
            {
                // Under the owner its reference names now: one that moved to an owner read from the database is placed by that read.
                if (reference.GetValue!(item) is { } owner && answered.ContainsKey(owner))
                {
                    children.Add(item);
                    seen?.Add(item);
                    Place(item);
                }
            }
        if (seen is not null)
        {
            var wanted = new HashSet<object>(wantedKeys);
            foreach (var moved in movedReferences!)
            {
                // The moved objects are of every class: the generated getters cast, so the class is checked before any is read. An object
                // of a class below the item class belongs to the collection too (D-84).
                if (seen.Contains(moved) || !association.TargetClrType.IsInstanceOfType(moved) || reference.GetValue!(moved) is not { } key || !wanted.Contains(key)
                    || RefersToPending(target, association, moved, owners)
                    || !TryRecord(target, moved, out var tracked) || tracked.PendingDelete
                    || (!includeDeleted && target.HasSoftDelete && moved.SystemIsDeleted))
                    continue;
                children.Add(moved);
                Place(moved);
                if (loaded is not null)
                    Regroup(tracked, loaded);
            }
        }
        loaded?.Close();
        // Both ends: every child's reference now knows its owner object (it held only the key), so reading it needs no load, and a
        // later change of it finds the collection to leave.
        var back = target.Metadata.Associations.FirstOrDefault(a => a.Kind == AssociationKind.Reference && a.AssociationName == association.AssociationName);
        foreach (var owner in owners)
        {
            var group = byOwner.GetValueOrDefault(ownerInfo.KeyOf(owner).ValueAt(0));
            association.SetValue(owner, group);
            if (back is not null && group is not null)
                foreach (var child in group)
                    if (!ReferenceEquals(back.GetValue(child), owner))
                        back.SetValue(child, owner);
        }
        return children;

        void Place(object child)
        {
            if (reference.GetValue!(child) is not { } owner)
                return;
            if (!byOwner.TryGetValue(owner, out var group))
                byOwner[owner] = group = [];
            group.Add(child);
        }
    }

    /// <summary>
    /// One statement per chunk of keys: all keys at once where the provider sends a key list as one array parameter, else as many as
    /// fit the provider's parameter limit beside the soft-delete parameter. Returns the entities, tracked (the tracked instance wins;
    /// pending deletes are left out); with a group, the entities of all statements join it. The trace sees the statements as
    /// <paramref name="traceAs"/>: a load, or the get by key of a server ObjectSpace (card P1.F26.24b).
    /// </summary>
    private async Task<List<object?>> ReadByKeysAsync(
        bool async, EntityInfo target, string column, IReadOnlyList<object> keys, bool hideDeleted, CancellationToken ct, LoadGroup? group,
        EntityInfo? ownerInfo = null, AssociationMetadata? association = null, Diagnostics.SpoTraceOperation traceAs = Diagnostics.SpoTraceOperation.Load, StatementCause? cause = null, bool cacheRender = false)
    {
        if (remote is not null)
            return await ReadByKeysRemoteAsync(async, target, keys, hideDeleted, ct, group, ownerInfo, association);
        var rows = new List<object?>();
        var restriction = KeyedLoad.RowPredicate(target);
        SpoPredicate? rest = hideDeleted && target.HasSoftDelete
            ? target.DeletedRows(false)
            : null;
        if (restriction is not null)
            rest = rest is null ? restriction : new SpoAndPredicate(rest, restriction);
        // A server answer's related load reads at most one row past its budget (card P1.F26.19), so its statement also binds the page size.
        var perBatch = KeysPerStatement(new SpoQuery(target.Table, rest, [], null, serverRowBudget?.Take));
        for (var start = 0; start < keys.Count; start += Math.Min(perBatch, keys.Count))
        {
            Checkpoint(ct); // a statement boundary (D-81)
            // Card P1.F5e.3: a repeated statement of a load names the association it serves.
            TraceAs(traceAs, target, cause ?? (association is null || ownerInfo is null ? null : new StatementCause(false, ownerInfo.Metadata.ClrName + "." + association.Name)));
            var membership = new SpoKeyInPredicate([column], [.. keys.Skip(start).Take(perBatch).Select(k => (IReadOnlyList<object>)[k])]);
            SpoPredicate where = rest is null ? membership : new SpoAndPredicate(membership, rest);
            // A local load has no budget.
            var query = new SpoQuery(target.Table, where, [new SpoOrdering(target.Table.PrimaryKey[0], false)], null, serverRowBudget?.Take);
            if (cacheRender)
                query = CacheIncludeLoad(query, target, column, membership.Keys.Count, hideDeleted);
            var loaded = await LoadEntitiesAsync(async, target, query, ct, group);
            serverRowBudget?.Spend(loaded.Count);
            rows.AddRange(loaded);
        }
        return rows;
    }

    private SpoQuery CacheIncludeLoad(SpoQuery query, EntityInfo target, string column, int count, bool hideDeleted)
    {
        if (model.StatementCache is not { } cache || target.Table.ReadAs is not null || target.Table.Shape is not null)
            return query;
        var schema = target.Table.Columns.First(c => c.Name == column);
        var bucket = KeyListBuckets.Shape(Dialect, schema, count);
        if (!TryPlanKey("include-load:", column + ":" + bucket + ":" + hideDeleted, target, out var key))
            return query;
        // A render slot contains only the structural template. The scope and owner keys belong to this execution.
        var entry = cache.TryGet(StatementPartition.Queries, key)
            ?? cache.Add(StatementPartition.Queries, key, new StatementCacheEntry(string.Empty, [], NewRenderSlot(cache)));
        return query with { Render = (SpoRenderSlot)entry.Binding! };
    }

    /// <summary>
    /// How many keys one statement of a keyed load can take: all where the provider sends a key list as one array parameter, else what
    /// <c>MaxParameters</c> leaves beside the other parameters of the scoped statement, <paramref name="shape"/> without its keys: the
    /// tenant, the companies, the query filters (card P1.F10.7), the query's own conditions and its paging (a server answer's row budget, card
    /// P1.F26.23: SQL Server binds an offset and a row count). Counted generously, never too few.
    /// </summary>
    private int KeysPerStatement(SpoQuery shape)
    {
        if (Dialect?.KeyListsAreArrays == true)
            return int.MaxValue;
        var scoped = rowScope.Query(shape);
        var paging = shape.Skip is null && shape.Take is null ? 0 : 2;
        var available = Math.Max(1, model.MaxParameters - Parameters(scoped.Where) - Parameters(scoped.Join?.Inner.Where) - paging);
        // A full statement is a bucket on a dialect that pads lists (card P1.F6.7), so it needs no padding to go over the limit.
        return Math.Max(1, Dialect is null ? available : Sql.KeyListBuckets.Fit(Dialect, available));
    }

    // An upper bound of the parameters a predicate renders: a comparison of text or bytes may bind its value twice (the length check
    // beside it on SQL Server).
    private static int Parameters(SpoPredicate? predicate) => predicate switch
    {
        null or SpoConstantPredicate or SpoNullCheckPredicate => 0,
        SpoAndPredicate a => Parameters(a.Left) + Parameters(a.Right),
        SpoOrPredicate o => Parameters(o.Left) + Parameters(o.Right),
        SpoNotPredicate n => Parameters(n.Operand),
        SpoKeyInPredicate k => k.Keys.Count * Math.Max(1, k.Columns.Count),
        SpoCompanyScopePredicate c => c.Companies.Count,
        SpoScopePredicate => 1,
        SpoComparisonPredicate { Value: string or byte[] } => 2,
        SpoComparisonPredicate => 1,
        _ => 2,
    };
}
