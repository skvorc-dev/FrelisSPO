using Frelis.SPO.Abstractions.Entities;

namespace Frelis.SPO.Core.ObjectSpace;

// The backing-field reference (D-180, card P1.F5c.12): a hand-written reference that keeps its target in a field of the class has no getter
// that could load lazily, so the field is filled when the owner loads. After a call materialized its owners (and loaded their Includes), the
// targets of each such property are loaded through the one keyed-load path (LoadAssociationAsync), as one batched keyed load per property
// and class, chunked by the parameter limit as every keyed load is. The generated association setter writes the stored reference and the
// field together, so no change bit and no event is involved. The rules:
// - Only owners that still need it: a reference that is loaded (Include, a tracked instance returned again, a target the user set) or has
//   no key is left as it is. A tracked instance keeps its in-memory state: only an unloaded stored key is filled.
// - The identity map first: a key whose target this ObjectSpace tracks (and has not marked for delete, and is of the declared class, D-84)
//   costs no statement. The rest go to the keyed load, which applies the row restrictions, the tenant and company scope and the field
//   grants: a target the caller may not read is not loaded and the field stays null, as a lazy read of the generated form leaves it.
// - One level per batch, breadth first: the targets a batch loaded are the owners of the next level, filled by the same rule. Only targets
//   a statement read can be in the next level (a tracked one is resolved from the map and was filled when it was loaded), and an object is
//   read by a statement once per ObjectSpace (afterwards the map has it), so the walk ends after at most the depth of the chain of
//   references not yet tracked: one statement per property and class per level. A cycle (A -> B -> A) ends where it meets a tracked object.
// - Strict mode (UseExplicitLoading) and read-only rows fill nothing: the field reads null until Include or Load loads the reference.
// - The fill runs inside the call that materialized the owners (its busy guard, its transaction, its async flag), so an async call loads
//   async and a sync call on an async-only host was refused when it began. Load hooks (OnLoaded, ObjectLoaded) run before the fill.
internal sealed partial class SpoObjectSpace
{
    // Whether the objects a read of info returns are filled now: the class or one below it has a backing-field reference, and the call
    // is neither strict nor read-only. A class without one never gets past the first test.
    private bool Fills(EntityInfo info) => info.FillsAtLoad && !ExplicitLoading && readOnlyRows is null;

    // Whether the related objects an Include or Load returns may need a fill: some class of the model has a backing-field reference.
    private bool FillsRelated => model.FillsAtLoad && !ExplicitLoading && readOnlyRows is null;

    // The objects one call materialized: the roots, and what its includes loaded.
    private Task FillLoadedAsync<T>(bool async, IReadOnlyList<T> roots, List<object>? included, CancellationToken ct)
    {
        var owners = new List<object>(roots.Count + (included?.Count ?? 0));
        foreach (var root in roots)
            if (root is SPOLiteObject entity)
                owners.Add(entity);
        if (included is not null)
            owners.AddRange(included);
        return FillAtLoadAsync(async, owners, ct);
    }

    /// <summary>Fills the backing-field references of <paramref name="owners"/>, level by level (see the rules above).</summary>
    private async Task FillAtLoadAsync(bool async, IReadOnlyList<object> owners, CancellationToken ct)
    {
        if (ExplicitLoading || readOnlyRows is not null)
            return;
        // The loads of the fill are no include of the calling query: what they read is the next level here, not a root there.
        var collecting = includedForFill;
        includedForFill = null;
        try
        {
            var level = owners;
            while (level.Count > 0 && FillGroups(level) is { } groups)
            {
                List<object>? next = null;
                foreach (var (info, members) in groups)
                    foreach (var reference in info.FillReferences)
                        if (await FillReferenceAsync(async, info, reference, members, ct) is { Count: > 0 } loaded)
                            (next ??= []).AddRange(loaded);
                level = next ?? (IReadOnlyList<object>)[];
            }
        }
        finally
        {
            includedForFill = collecting;
        }
    }

    // The objects of the level that belong to this ObjectSpace, by class, for the classes with a backing-field reference; null for none.
    private Dictionary<EntityInfo, List<object>>? FillGroups(IReadOnlyList<object> level)
    {
        Dictionary<EntityInfo, List<object>>? groups = null;
        EntityInfo? lastInfo = null;
        List<object>? last = null;
        Type? lastType = null;
        foreach (var item in level)
        {
            if (item is not SPOLiteObject entity || !ReferenceEquals(entity.SpoOwner, this))
                continue;
            var type = entity.GetType();
            if (type != lastType)
            {
                lastType = type;
                lastInfo = model.FindEntity(type);
                last = null;
                if (lastInfo is null || lastInfo.FillReferences.Length == 0)
                    continue;
                groups ??= [];
                if (!groups.TryGetValue(lastInfo, out last))
                    groups[lastInfo] = last = [];
            }
            last?.Add(entity);
        }
        return groups;
    }

    // One property for the owners of one class: the identity map answers what it can, one keyed load reads the rest. Returns what the
    // keyed load read (the next level), or null when no statement was needed.
    private async Task<List<object>?> FillReferenceAsync(bool async, EntityInfo info, EntityInfo.FillReference reference, List<object> owners, CancellationToken ct)
    {
        var association = reference.Association;
        var declared = InfoFor(association.TargetClrType);
        var target = KeyedLoad.RowType(declared);
        List<object>? pending = null;
        foreach (var owner in owners)
        {
            if (association.GetIsLoaded(owner) || reference.StoredKey(owner) is not { } key)
                continue;
            // As a keyed load treats a tracked row: the tracked instance wins; one marked for delete, or of another class of the hierarchy
            // (D-84), is left to the keyed load, which hides the first and refuses the second as a lazy read does.
            if (map.TryGetValue(new MapKey(target.Identity, IdKey.OfBoxed(key)), out var tracked) && !tracked.PendingDelete
                && association.TargetClrType.IsInstanceOfType(tracked.Entity))
                association.SetValue(owner, tracked.Entity);
            else
                (pending ??= []).Add(owner);
        }
        return pending is null ? null : await LoadAssociationAsync(async, info, association, declared, pending, includeDeleted: false, ct, auditRead: true);
    }

    // Set while the includes of a call load (and only when something of the model fills): every object a node loads, for the fill after them.
    private List<object>? includedForFill;

    // Streaming (D-180): an open reader cannot take the statements of the fill on every provider, and a streamed object is handed out before
    // the next row is read. So a stream of objects that have a backing-field reference runs as chunked streaming (card P1.F18.6b) with its
    // default chunk of 100 objects: each chunk is a buffered read, filled before its objects are handed out (one keyed load per property
    // and chunk), and the ObjectSpace is idle between chunks. A query shape chunked streaming refuses (paging, projections) is refused the
    // same way (SPO1013), as a stream with Include is. A class without the form, a read-only stream and strict mode stream as before.
    // A remote ObjectSpace refuses both kinds of stream, so it keeps the plain refusal.
    internal bool StreamFills(Type elementType, System.Linq.Expressions.Expression expression) =>
        model.FillsAtLoad && remote is null && !ExplicitLoading && model.FindEntity(elementType) is { FillsAtLoad: true }
        && !Frelis.SPO.Core.Query.ChunkedStreaming.IsReadOnly(expression);

    // What a call that loaded related objects adds to the fill: called by LoadAssociationAsync for the loads of an include tree.
    private void NoteIncluded(List<object> loaded)
    {
        if (includedForFill is { } collected)
            collected.AddRange(loaded);
    }
}
