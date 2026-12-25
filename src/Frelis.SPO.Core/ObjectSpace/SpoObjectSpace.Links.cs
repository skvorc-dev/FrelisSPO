using System.Collections;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Audit;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Schema;

namespace Frelis.SPO.Core.ObjectSpace;

// Many-to-many (D-83, card P1.F5c.6): two collections with one association name, joined by a generated link table. A collection
// loads through the link table with the keyed-load path; Add and Remove are kept as pending link changes and written by the commit.
internal sealed partial class SpoObjectSpace
{
    // The links added and removed since the last commit or rollback.
    private LinkChangeSet? linkChanges;

    // The many-to-many collections that were loaded while an object of the other class was marked for delete: such a load leaves it out.
    private HashSet<(SPOLiteObject Owner, string Association)>? loadedWithout;

    private LinkEnd? LinkOf(SPOLiteObject owner, string propertyName) =>
        model.FindEntity(owner.GetType()) is { } info && info.Metadata.Associations.FirstOrDefault(a => a.Name == propertyName) is { } association
            ? model.FindLink(info, association)
            : null;

    bool ISpoObjectOwner.IsLinkCollection(SPOLiteObject owner, string propertyName) => LinkOf(owner, propertyName) is not null;

    // Add or Remove on a collection whose other end is a collection: nothing is written before the commit.
    void ISpoObjectOwner.OnLinkChanged(SPOLiteObject owner, string propertyName, SPOLiteObject item, bool added)
    {
        // Safe: the collection asked IsLinkCollection first.
        var end = LinkOf(owner, propertyName)!;
        _ = TrackedOf(owner);
        _ = TrackedOf(item); // a link needs two objects of this ObjectSpace (SPO1012)
        var ownerIsFirst = end.OwnerColumn == end.Link.FirstColumn;
        (linkChanges ??= new()).Record(end.Link, ownerIsFirst ? owner : item, ownerIsFirst ? item : owner, added);
        if (Volatile.Read(ref RootSpace.treeBusy) == 0)
            RaiseStateChanges(insideCall: false);
    }

    /// <summary>
    /// The items of a many-to-many collection for <paramref name="owners"/>: the target rows joined to the link rows of the owners,
    /// one statement per chunk of keys, through the identity map like any keyed load. The pending link changes of this ObjectSpace
    /// are applied on top: what was added shows, what was removed does not.
    /// </summary>
    private async Task<List<object>> LoadLinkedItemsAsync(
        bool async, EntityInfo ownerInfo, AssociationMetadata association, EntityInfo target, IReadOnlyList<object> owners, bool includeDeleted, CancellationToken ct, bool auditRead)
    {
        var end = model.FindLink(ownerInfo, association) ?? throw SpoQueryNotSupportedException.ForOperator(association.Name);
        var wantedKeys = owners.Select(o => ownerInfo.KeyOf(o).ValueAt(0)).Distinct().ToList();
        // A nested ObjectSpace takes the collection of an owner its parent holds loaded from there, with no statement (card P1.F5b.7).
        var answered = CollectionsFromParent(ownerInfo, association, owners, includeDeleted);
        var ownerKeys = answered is null ? wantedKeys : wantedKeys.Where(k => !answered.ContainsKey(k)).ToList();
        var hideDeleted = !includeDeleted && target.HasSoftDelete;
        var restriction = KeyedLoad.RowPredicate(target);
        var targetKey = target.Table.PrimaryKey[0];
        // The owner's key follows the target's own columns in every row: for a class of a hierarchy, the columns of its read shape (D-84).
        var ownerAt = (target.Table.ReadAs ?? target.Table).Columns.Count;
        SpoPredicate? rest = hideDeleted
            ? target.DeletedRows(false)
            : null;
        if (restriction is not null)
            rest = rest is null ? restriction : new SpoAndPredicate(rest, restriction);
        var perBatch = remote is not null ? Math.Max(1, RemoteSession!.Limits.MaxInItems) : KeysPerStatement(new SpoQuery(target.Table, rest, [], null, serverRowBudget?.Take) // a server answer's row budget also binds the page size (card P1.F26.27)
        {
            Alias = "t",
            Join = new SpoJoin(new SpoQuery(end.Link.Table, null, [], null, null, [end.OwnerColumn]) { Alias = "l" }, targetKey, end.ItemColumn),
        });
        var loaded = GroupFor(target, owners.Count == 1 ? 4 : DefaultLoadCapacity);
        var byOwner = new Dictionary<object, List<object>>();
        var items = new List<object>();
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        // As the middle tier sends each target once, record the distinct physical targets, before applying memory-only link changes.
        List<object>? auditRows = auditRead && AuditsReads(target) ? [] : null;
        var auditSeen = auditRows is null ? null : new HashSet<object>(ReferenceEqualityComparer.Instance);
        if (answered is not null)
            foreach (var (answeredKey, list) in answered)
                foreach (var item in list)
                    Place(answeredKey, item);

        for (var start = 0; start < ownerKeys.Count; start += Math.Min(perBatch, ownerKeys.Count))
        {
            Checkpoint(ct); // a statement boundary (D-81)
            if (remote is not null)
            {
                foreach (var (item, ownerKey) in await ReadLinkedRemoteAsync(async, ownerInfo, association, target, [.. ownerKeys.Skip(start).Take(perBatch)], hideDeleted, loaded, ct))
                    Place(ownerKey, item);
                continue;
            }
            TraceAs(SpoTraceOperation.Load, target, new StatementCause(false, ownerInfo.Metadata.ClrName + "." + association.Name));
            var where = rest;
            var links = new SpoQuery(end.Link.Table,
                new SpoKeyInPredicate([end.OwnerColumn], [.. ownerKeys.Skip(start).Take(perBatch).Select(k => (IReadOnlyList<object>)[k])]),
                [], null, null, [end.OwnerColumn]) { Alias = "l" };
            var query = new SpoQuery(target.Table, where, [new SpoOrdering(targetKey, false)], null, serverRowBudget?.Take)
            {
                Alias = "t",
                Join = new SpoJoin(links, targetKey, end.ItemColumn),
            };
            var rows = async ? await connection.QueryAsync(rowScope.Query(query), ct) : connection.Query(rowScope.Query(query));
            await OpenRowsAsync(async, target, rows, ct); // D-93, card P1.F16.4
            serverRowBudget?.Spend(rows.Count); // a server answer's budget (card P1.F26.19); null on a local ObjectSpace
            // One object per row, with its row: a target linked to two of the owners comes twice.
            var kept = new List<IReadOnlyList<object?>>(rows.Count);
            var shaped = readOnlyRows is { } scope
                ? ShapeReadOnly<object?>(target, rows, scope, kept)
                : Shape<object?>(target, rows, null, loaded, kept);
            for (var i = 0; i < shaped.Count; i++)
                if (shaped[i] is { } item && kept[i][ownerAt] is { } ownerKey)
                {
                    if (auditSeen?.Add(item) is true)
                        auditRows!.Add(item);
                    Place(ownerKey, item);
                }
        }
        loaded?.Close();
        if (auditRows is { Count: > 0 })
            await RecordEntityListReadAuditAsync(async, target, "load", null, auditRows, ct);

        // What the ancestors of a nested ObjectSpace changed and have not committed, for the owners their collections did not answer for (card P1.F5b.7).
        if (readOnlyRows is null && parent is not null && ownerKeys.Count > 0)
            ApplyAncestorLinks(ownerInfo, end, ownerKeys, includeDeleted, byOwner, Place);

        // What this ObjectSpace changed and has not committed: membership in memory is the rows plus the added minus the removed links.
        if (readOnlyRows is null && linkChanges is { Count: > 0 })
        {
            var ownerIsFirst = end.OwnerColumn == end.Link.FirstColumn;
            foreach (var change in linkChanges.All())
            {
                if (!ReferenceEquals(change.Link, end.Link))
                    continue;
                var (owner, item) = ownerIsFirst ? (change.First, change.Second) : (change.Second, change.First);
                // The owner is checked first: the link is every class's of a hierarchy, and the generated key getter casts (D-84).
                if (!owners.Any(o => ReferenceEquals(o, owner)) || !ownerInfo.TryKeyOf(owner, out var key))
                    continue;
                if (!change.Added)
                    byOwner.GetValueOrDefault(key.ValueAt(0))?.RemoveAll(o => ReferenceEquals(o, item));
                else if (TryTracked(item, out var tracked) && !tracked.PendingDelete
                    && (includeDeleted || !(target.HasSoftDelete && item.SpoHasSystemFields && item.SystemIsDeleted)))
                    Place(key.ValueAt(0), item);
            }
        }

        foreach (var owner in owners)
            association.SetValue(owner, byOwner.GetValueOrDefault(ownerInfo.KeyOf(owner).ValueAt(0)));
        if (readOnlyRows is null && PendingDeletesOf(target) > 0)
            foreach (var owner in owners)
                (loadedWithout ??= []).Add(((SPOLiteObject)owner, association.AssociationName));
        return items;

        void Place(object ownerKey, object item)
        {
            if (!byOwner.TryGetValue(ownerKey, out var list))
                byOwner[ownerKey] = list = [];
            if (!list.Any(o => ReferenceEquals(o, item)))
                list.Add(item);
            if (seen.Add(item))
                items.Add(item);
        }
    }

    // The pending links of the ancestors, oldest first, applied to what the database said: an added link shows the item's copy, a removed one hides it.
    private void ApplyAncestorLinks(
        EntityInfo ownerInfo, LinkEnd end, List<object> ownerKeys, bool includeDeleted, Dictionary<object, List<object>> byOwner, Action<object, object> place)
    {
        var wanted = new HashSet<object>(ownerKeys);
        var chain = new List<SpoObjectSpace>();
        for (var above = parent; above is not null; above = above.parent)
            chain.Insert(0, above);
        var ownerIsFirst = end.OwnerColumn == end.Link.FirstColumn;
        foreach (var space in chain)
        {
            if (space.linkChanges is not { Count: > 0 } pending)
                continue;
            foreach (var change in pending.All())
            {
                if (!ReferenceEquals(change.Link, end.Link))
                    continue;
                var (owner, item) = ownerIsFirst ? (change.First, change.Second) : (change.Second, change.First);
                if (!ownerInfo.TryKeyOf(owner, out var ownerKey) || !wanted.Contains(ownerKey.ValueAt(0))
                    || model.FindEntity(item.GetType()) is not { } itemInfo || !itemInfo.TryKeyOf(item, out var itemKey))
                    continue;
                if (!change.Added)
                {
                    byOwner.GetValueOrDefault(ownerKey.ValueAt(0))?.RemoveAll(o => itemInfo.TryKeyOf((SPOLiteObject)o, out var key) && key.Equals(itemKey));
                    continue;
                }
                if (CopyOfAbove(itemInfo, itemKey) is { } copy && !(!includeDeleted && itemInfo.HasSoftDelete && copy.SpoHasSystemFields && copy.SystemIsDeleted))
                    place(ownerKey.ValueAt(0), copy);
            }
        }
    }

    /// <summary>
    /// The link rows of a commit (D-83), behind the inserts and updates and in front of the real deletes: removed links are
    /// deleted, added links are inserted now that both ends have rows, and every link row of an object whose row is about to go is
    /// deleted, so a link row never blocks a delete. Returns the changes that were written.
    /// </summary>
    private async ValueTask<List<LinkChangeSet.Change>?> WriteLinksAsync(bool async, ISpoTransaction transaction, List<Tracked>? removals, List<AuditWriter.LinkItem>? audited, CancellationToken ct)
    {
        List<LinkChangeSet.Change>? written = null;
        if (linkChanges is { Count: > 0 })
        {
            // Removed links first, so a pair that was removed for one object and added for another never collides.
            foreach (var pass in new[] { false, true })
            {
                // Card P1.F6.9b: added links of one link table that follow each other are sent in multi-row statements.
                List<LinkInsert>? linkRun = null;
                foreach (var change in linkChanges.All().ToList())
                {
                    if (change.Added != pass || !TryTracked(change.First, out var first) || !TryTracked(change.Second, out var second))
                        continue;
                    // An end that this commit leaves out keeps the change for the commit that writes it.
                    if (first.SkipsDatabase || second.SkipsDatabase)
                        continue;
                    Checkpoint(ct); // a statement boundary (D-81)
                    var (firstKey, secondKey) = (first.Key.ValueAt(0), second.Key.ValueAt(0));
                    var company = await LinkCompanyAsync(async, change.Link.Table, first, ct);
                    if (change.Added && LinksBatchable(change.Link.Table))
                    {
                        if (linkRun is not null && !ReferenceEquals(linkRun[0].Change.Link, change.Link))
                        {
                            await InsertLinkRunAsync(async, transaction, linkRun, written ??= [], audited, ct);
                            linkRun = null;
                        }
                        (linkRun ??= []).Add(new LinkInsert(change, firstKey, secondKey, company));
                        continue;
                    }
                    if (linkRun is not null)
                    {
                        await InsertLinkRunAsync(async, transaction, linkRun, written ??= [], audited, ct);
                        linkRun = null;
                    }
                    try
                    {
                        if (change.Added)
                        {
                            trace?.Set(SpoTraceOperation.Insert, change.Link.AssociationName);
                            if (async)
                                await rowScope.InsertAsync(connection, transaction, change.Link.Table, [firstKey, secondKey], company, ct);
                            else
                                rowScope.Insert(connection, transaction, change.Link.Table, [firstKey, secondKey], company);
                        }
                        else
                        {
                            // A link row that is gone already is what was asked for.
                            trace?.Set(SpoTraceOperation.Delete, change.Link.AssociationName);
                            var pair = new SpoKeyValue(firstKey, secondKey);
                            if (async)
                                await rowScope.DeleteAsync(connection, transaction, change.Link.Table, pair, null, null, ct, company);
                            else
                                rowScope.Delete(connection, transaction, change.Link.Table, pair, company: company);
                        }
                    }
                    catch (Exception ex) when (MapViolation(ex, null) is { } violation)
                    {
                        throw violation;
                    }
                    (written ??= []).Add(change);
                    AuditWrittenLink(audited, change, firstKey, secondKey, company);
                }
                if (linkRun is not null)
                    await InsertLinkRunAsync(async, transaction, linkRun, written ??= [], audited, ct);
            }
        }

        // The link rows of the objects whose rows go: read by the object's column, deleted by their key.
        if (removals is null || model.Links.Count == 0)
            return written;
        foreach (var sameClass in removals.GroupBy(r => r.Info))
        {
            foreach (var association in sameClass.Key.Metadata.Associations)
            {
                if (model.FindLink(sameClass.Key, association) is not { } end)
                    continue;
                var keys = sameClass.Select(r => r.Key.ValueAt(0)).ToList();
                var perBatch = Dialect?.KeyListsAreArrays == true ? int.MaxValue : Math.Max(1, model.MaxParameters);
                for (var start = 0; start < keys.Count; start += Math.Min(perBatch, keys.Count))
                {
                    Checkpoint(ct);
                    trace?.Set(SpoTraceOperation.Delete, end.Link.AssociationName);
                    // The two key columns by name: in tenant mode the stored link row starts with the tenant column (D-88). A link row between
                    // company-owned classes has its company in its key too, read with the pair (card P1.F10.5a-2).
                    var company = end.Link.Table.CompanyColumn;
                    var query = new SpoQuery(end.Link.Table,
                        new SpoKeyInPredicate([end.OwnerColumn], [.. keys.Skip(start).Take(perBatch).Select(k => (IReadOnlyList<object>)[k])]), [], null, null,
                        company is null ? [end.Link.FirstColumn, end.Link.SecondColumn] : [end.Link.FirstColumn, end.Link.SecondColumn, company]);
                    foreach (var row in async ? await connection.QueryAsync(rowScope.Query(query), ct) : connection.Query(rowScope.Query(query)))
                    {
                        // Safe: the columns of a link row are part of its key and never null.
                        var pair = new SpoKeyValue(row[0]!, row[1]!);
                        var rowCompany = company is null ? null : (Guid?)row[2];
                        var deleted = async
                            ? await rowScope.DeleteAsync(connection, transaction, end.Link.Table, pair, null, null, ct, rowCompany)
                            : rowScope.Delete(connection, transaction, end.Link.Table, pair, company: rowCompany);
                        if (deleted != 0)
                            AuditRemovedLink(audited, end.Link, row, rowCompany);
                    }
                }
            }
        }
        return written;
    }

    // Behind a commit: the written changes are done, a change about an object that left with the commit is void, and an object
    // that was deleted leaves the loaded collections of the objects it was linked to.
    private void AfterLinksCommitted(List<LinkChangeSet.Change>? written, List<Tracked>? left)
    {
        if (linkChanges is not null)
        {
            if (written is not null)
                linkChanges.RemoveWhere(written.Contains);
            if (left is not null)
                linkChanges.RemoveWhere(change => left.Exists(t => ReferenceEquals(t.Entity, change.First) || ReferenceEquals(t.Entity, change.Second)));
            if (linkChanges.Count == 0)
                linkChanges = null;
        }
        if (left is not null && model.Links.Count > 0)
            foreach (var tracked in left)
                Queue(CollectionNote.LinksLeft, tracked);
    }

    // The object is no longer an item of anybody's many-to-many collection: it leaves every loaded collection of the other end
    // that holds it. Without a reference to follow, the tracked objects of the other class are asked.
    private void LeaveLinkedCollections(Tracked gone, List<Exception>? failures = null)
    {
        if (model.Links.Count == 0)
            return;
        foreach (var association in gone.Info.Metadata.Associations)
        {
            if (model.FindLink(gone.Info, association) is null)
                continue;
            // The objects of the other class and of the classes below it (D-84).
            // A copy: a handler may create an object.
            foreach (var tracked in map.Values.ToList())
                if (association.TargetClrType.IsInstanceOfType(tracked.Entity))
                    Tell(tracked.Entity.SpoFindCollectionCore(association.AssociationName), gone.Entity, joined: false, failures);
        }
    }

    // An object is not marked for delete any more: the collections of the other end that were loaded meanwhile list it again. One that
    // memory knows to be linked (the object's own collection or a pending link says so) gets it at once; any other is unloaded, so the
    // next read asks the database, with the pending links applied as always.
    private void RejoinLinkedCollections(Tracked back)
    {
        if (loadedWithout is null)
            return;
        foreach (var association in back.Info.Metadata.Associations)
        {
            if (model.FindLink(back.Info, association) is not { } end)
                continue;
            var name = association.AssociationName;
            foreach (var entry in loadedWithout.Where(e => e.Association == name && association.TargetClrType.IsInstanceOfType(e.Owner)).ToList())
            {
                var owner = entry.Owner;
                if (!ReferenceEquals(owner.SpoOwner, this) || owner.SpoFindCollectionCore(name) is not { IsLoaded: true } theirs || Lists(theirs, back.Entity))
                    continue;
                var ownerIsFirst = end.OwnerColumn != end.Link.FirstColumn;
                if (linkChanges?.PendingChange(end.Link, ownerIsFirst ? owner : back.Entity, ownerIsFirst ? back.Entity : owner) is true
                    || (back.Entity.SpoFindCollectionCore(name) is { IsLoaded: true } own && Lists(own, owner)))
                {
                    theirs.SpoItemJoined(back.Entity);
                    continue;
                }
                loadedWithout.Remove(entry);
                theirs.SpoMarkLoaded(false);
            }
        }

        static bool Lists(SpoCollection collection, SPOLiteObject item)
        {
            foreach (var listed in (IEnumerable)collection)
                if (ReferenceEquals(listed, item))
                    return true;
            return false;
        }
    }

    // Rollback and Discard: the pending links (all, or those that match) are undone in the loaded collections of both ends, then forgotten.
    private void UndoLinks(Func<LinkChangeSet.Change, bool>? match = null)
    {
        if (linkChanges is null)
            return;
        var undone = match is null ? linkChanges.All().ToList() : linkChanges.All().Where(match).ToList();
        foreach (var change in undone)
        {
            var name = change.Link.AssociationName;
            if (change.Added)
            {
                change.First.SpoFindCollectionCore(name)?.SpoItemLeft(change.Second);
                change.Second.SpoFindCollectionCore(name)?.SpoItemLeft(change.First);
            }
            else if (change.First.SpoFindCollectionCore(name) is { IsLoaded: true } ofFirst && change.Second.SpoFindCollectionCore(name) is var ofSecond)
            {
                ofFirst.SpoItemJoined(change.Second);
                if (ofSecond is { IsLoaded: true })
                    ofSecond.SpoItemJoined(change.First);
            }
            else if (change.Second.SpoFindCollectionCore(name) is { IsLoaded: true } onlySecond)
            {
                onlySecond.SpoItemJoined(change.First);
            }
        }
        if (match is not null)
            linkChanges.RemoveWhere(match.Invoke);
        if (match is null || linkChanges.Count == 0)
            linkChanges = null;
    }

    // An object that leaves the ObjectSpace without a commit (a new object that is deleted, a row that is gone): its pending links
    // are void, and it leaves the loaded collections of the objects it was linked to.
    private void ForgetLinks(Tracked gone)
    {
        if (model.Links.Count == 0)
            return;
        linkChanges?.RemoveWhere(change => ReferenceEquals(change.First, gone.Entity) || ReferenceEquals(change.Second, gone.Entity));
        if (linkChanges is { Count: 0 })
            linkChanges = null;
        foreach (var association in gone.Info.Metadata.Associations)
            if (model.FindLink(gone.Info, association) is not null
                && gone.Entity.SpoFindCollectionCore(association.AssociationName) is { IsLoaded: true } own && own is IEnumerable linked)
                foreach (var item in linked.Cast<SPOLiteObject>().ToList())
                    item.SpoFindCollectionCore(association.AssociationName)?.SpoItemLeft(gone.Entity);
    }
}
