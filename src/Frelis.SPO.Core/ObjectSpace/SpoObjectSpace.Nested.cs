using System.Collections;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.ObjectSpace;

// Nested ObjectSpace (D-82, card P1.F5b.1): a child is the same ObjectSpace with a parent link instead of a connection of its own. It holds
// copies of the objects it touches, made from the parent's instances; its queries run through the root's connection (or the root's remote seam)
// with the same translator, and each row is mapped through the identity maps of the chain, nearest first. Nothing is evaluated on the client.
// The conflicts are found here (card P1.F5b.2a); the child commit is in SpoObjectSpace.NestedCommit.cs (card P1.F5b.2b).
internal sealed partial class SpoObjectSpace
{
    private readonly SpoObjectSpace? parent;

    public ISpoObjectSpace? Parent => inMemorySpace ? null : parent;

    public bool IsNested => parent is not null && !inMemorySpace;

    /// <summary>The options this ObjectSpace was opened with; a child takes its parent's.</summary>
    private SpoObjectSpaceOptions? Options => options;

    /// <summary>The ObjectSpace at the top of the chain: the one with the connection or the remote seam. It is this one for a root.</summary>
    private SpoObjectSpace RootSpace
    {
        get
        {
            var top = this;
            while (top.parent is { } above)
                top = above;
            return top;
        }
    }

    // A child shares its parent's model, context instance (the rules of step F10 stay those of the parent), options and, for a remote one, the seam.
    // It has no connection of its own: NestedOpener hands out the root's, and Dispose leaves that one alone.
    private SpoObjectSpace(SpoObjectSpace parent)
        : this(parent.Model, null, parent.Context, parent.Options, parent.remote is null ? new NestedOpener(parent.RootSpace, parent.InLinkedBranch()) : RemoteOpener.Instance,
            parent.IsSystem, parent.SystemReason)
    {
        this.parent = parent;
        remote = parent.remote;
        RemoteSession = parent.RemoteSession;
        RunningSide = parent.RunningSide;
        RevealsRowsOf = parent.RevealsRowsOf;
        IsBrowserHost = parent.IsBrowserHost;
        KeyedLoad = parent.KeyedLoad;
    }

    /// <summary>The first statement of a member a nested ObjectSpace never runs: throws before the call is entered, so nothing is marked busy.</summary>
    private void RefuseNested(string member)
    {
        if (parent is null && !inMemorySpace)
            return;
        ObjectDisposedException.ThrowIf(disposed, this);
        if (inMemorySpace)
            throw new SpoObjectSpaceException(SpoObjectSpaceException.NonPersistentSpaceRefused, CoreMessages.NonPersistentMemberRefused(member));
        throw new SpoObjectSpaceException(SpoObjectSpaceException.NestedRefused, CoreMessages.NestedMemberRefused(member));
    }

    public ISpoObjectSpace CreateNestedObjectSpace()
    {
        var nested = Enter(CallKind.Read, "CreateNestedObjectSpace");
        try
        {
            var child = new SpoObjectSpace(this);
            MapW.KeepVersions(); // the first child starts the change versions its copies are compared with (card P1.F5b.2a)
            lock (cancelGate)
                (children ??= []).Add(child);
            return child;
        }
        finally
        {
            Leave(nested);
        }
    }

    // The open children (card P1.F5b.3), guarded by cancelGate since Cancel() may come from another thread. A disposed child leaves the list.
    private List<SpoObjectSpace>? children;

    /// <summary>How many children of this ObjectSpace are open; a test reads it.</summary>
    internal int OpenChildren
    {
        get
        {
            lock (cancelGate)
                return children?.Count ?? 0;
        }
    }

    private SpoObjectSpace[] ChildrenNow()
    {
        lock (cancelGate)
            return children is null ? [] : [.. children];
    }

    private bool HasBorrowingChild(ISpoConnection link) =>
        ChildrenNow().Any(child => ReferenceEquals(child.opened, link) || child.HasBorrowingChild(link));

    private bool InLinkedBranch()
    {
        for (var space = this; space.parent is { } above; space = above)
            if (space.inMemorySpace)
                return true;
        return false;
    }

    // Linked non-persistent branches are outside the root's child list, even when a nested descendant does the borrowing.
    private ISpoConnection BorrowConnection()
    {
        var borrowed = connection;
        (rare ??= new()).LinkedConnectionBorrowers++;
        return borrowed;
    }

    // The end of this ObjectSpace, behind the guard of Dispose or of its parent's: the children go with it, and it leaves its parent's list.
    private void Close()
    {
        foreach (var child in ChildrenNow())
            child.Close();
        ReleaseAllStaged(); // staged file content goes with the ObjectSpace (card P1.F5d.3)
        disposed = true;
        if (opened is not null && InLinkedBranch())
        {
            var root = RootSpace;
            if (ReferenceEquals(opened, root.opened) && root.rare is { LinkedConnectionBorrowers: > 0 } state)
                state.LinkedConnectionBorrowers--;
        }
        if (parent is null)
            DiscardReadAuditDebt();
        DropLoadGroups();
        TraceDiscardedChanges();
        ClearEventHandlers();
        if (parent is { } above)
            lock (above.cancelGate)
                above.children?.Remove(this);
    }

    // The root's connection, lent to a child. The child never disposes or releases it.
    private sealed class NestedOpener(SpoObjectSpace root, bool linkedBranch) : ISpoConnectionOpener
    {
        public ISpoConnection Open() => linkedBranch ? root.BorrowConnection() : root.connection;

        public async ValueTask<ISpoConnection> OpenAsync(CancellationToken cancellationToken)
        {
            await root.EnsureOpenAsync(true, cancellationToken);
            return Open();
        }

        public void Release()
        {
        }
    }

    // A child's tracked object: the record of the nearest ancestor's instance it was copied from (null for a new object of the child, and when
    // its row came from the database and no ancestor holds the object), and the stamp, the source's change version at copy time (card
    // P1.F5b.2a). A commit of the child moves the record onto the parent's one (card P1.F5b.2b).
    private sealed class NestedTracked(EntityInfo info, SPOLiteObject entity, IdKey key, bool isNew, Tracked? source) : Tracked(info, entity, key, isNew)
    {
        public Tracked? Source { get; set; } = source;

        public uint Stamp { get; set; }

        // The company chosen here for a copy of an unsaved object, until a commit of the child takes it to the parent.
        public Guid? PendingCompany { get; set; }

        // After a commit of the child: per slot the version of the source the copy has seen, or -1 for a slot it never saw (an ancestor's
        // change that the child's values do not hold).
        public long[]? Seen { get; set; }

        public long SeenOf(int slot) => Seen is null ? Stamp : slot < Seen.Length ? Seen[slot] : 0;
    }

    // What the chain above this ObjectSpace holds for a key: the nearest tracked instance (the object to copy), a new one only when asked for,
    // since a query never returns it; and whether any ancestor marked the object for delete, which hides it in this ObjectSpace.
    private Tracked? ChainSource(string identity, IdKey key, out bool hidden, bool includeNew = false)
    {
        hidden = false;
        Tracked? source = null;
        for (var above = parent; above is not null; above = above.parent)
        {
            if (!above.map.TryGetValue(new MapKey(identity, key), out var held))
                continue;
            if (held.PendingDelete)
                hidden = true;
            if (source is null && (includeNew || !held.IsNew) && !held.Forgotten)
                source = held;
        }
        return source;
    }

    private bool ChainHides(string identity, IdKey key)
    {
        ChainSource(identity, key, out var hidden);
        return hidden;
    }

    private bool CanCopyFromAncestor(EntityInfo info, IdKey key) =>
        parent is not null && ChainSource(info.Identity, key, out _, includeNew: true) is { } source && ReferenceEquals(source.Info, info);

    private SPOLiteObject? CopyFromChain(EntityInfo info, IdKey key) => CopyFromChain(info, key, includeNew: false, out _);

    // The copy of an ancestor's instance, made as a load makes an instance: the generated factory, then the generated slot copy, with no row,
    // no load hook and no event. Its values are those of the ancestor's instance now (changed or not), and they are its baseline.
    private SPOLiteObject? CopyFromChain(EntityInfo info, IdKey key, bool includeNew, out Tracked? from)
    {
        from = null;
        if (ChainSource(info.Identity, key, out _, includeNew) is not { } source || !ReferenceEquals(source.Info, info))
            return null;
        from = source;
        // The copy refers to a new object by its Id, which therefore no longer changes (D-110).
        if (source.IsNew)
            source.Entity.SpoFreezeId();
        // Safe: every model entity derives from SPOLiteObject (D-110), and a tracked object's class has the generated factory.
        var entity = (SPOLiteObject)info.Metadata.CreateInstance!();
        Join(entity, SlotCountOf(info, entity), readOnly: false);
        entity.SpoBeginLoading();
        key.SetOn(entity);
        entity.SpoCopyFrom(source.Entity);
        entity.SpoEndLoading();
        CopyErased(source, entity);
        return entity;
    }

    // The tracked record of a loaded instance: a child's remembers where it was copied from.
    private Tracked NewLoaded(EntityInfo info, SPOLiteObject entity, IdKey key, Tracked? copiedFrom = null)
    {
        if (parent is null)
            return new Tracked(info, entity, key, isNew: false);
        if (copiedFrom is null && ChainSource(info.Identity, key, out _) is { } source && ReferenceEquals(source.Info, info))
            copiedFrom = source;
        return new NestedTracked(info, entity, key, isNew: false, copiedFrom) { Stamp = copiedFrom is null ? 0 : ChangeVersionOf(copiedFrom) };
    }

    // Whether the instance is the one an ancestor holds for the key.
    private bool IsHeldAbove(EntityInfo info, SpoKeyValue key, SPOLiteObject obj)
    {
        for (var above = parent; above is not null; above = above.parent)
            if (above.map.TryGetValue((info.Identity, key), out var held) && ReferenceEquals(held.Entity, obj) && !held.Forgotten)
                return true;
        return false;
    }

    // Tracks the copy of a target that is new in an ancestor, for a reference this ObjectSpace loads: no row will bring it (D-82).
    private void CopyNewTarget(EntityInfo target, SpoKeyValue key)
    {
        if (map.ContainsKey((target.Identity, key)) || ChainSource(target.Identity, key, out _, includeNew: true) is not { IsNew: true } source
            || CopyFromChain(source.Info, key, includeNew: true, out var from) is not { } copy)
            return;
        _ = TrackLoaded(source.Info, copy, key, from);
    }

    // Whether the object has no row to be read yet: new here, or the copy (of a copy) of an object that is new in an ancestor.
    private static bool HasNoRow(Tracked tracked) => tracked.IsNew || tracked is NestedTracked { Source: { } source } && HasNoRow(source);

    // The source object's change version, which a child commit compares with. The source's ObjectSpace has a child, so it counts (card P1.F5b.2a).
    private static uint ChangeVersionOf(Tracked source) => source.Entity.SpoChangeVersion;

    /// <summary>
    /// Whether an ancestor wrote this child's copy since it was made (card P1.F5b.2a), which is a conflict for what the child changed: the
    /// slot, or with no slot any slot, as a delete asks. False for a new object of this child.
    /// </summary>
    /// <remarks>
    /// Every ancestor up to the one the copy was made from counts. Its own record is compared with what the copy has seen of it; any other
    /// record of a nearer ancestor was made after the copy, so every write of it is newer. An object that left its ObjectSpace is
    /// <see cref="IsDeletedAbove(SPOLiteObject)"/>.
    /// </remarks>
    internal bool IsChangedAbove(SPOLiteObject copy, int? slot = null)
    {
        if (TrackedOf(copy) is not NestedTracked { IsNew: false } held)
            return false;
        return slot is { } one ? IsChangedAbove(held, one) : IsAnyChangedAbove(held);
    }

    private bool IsAnyChangedAbove(NestedTracked held)
    {
        foreach (var slot in held.Info.Slots(held.Entity))
            if (slot >= 0 && IsChangedAbove(held, slot))
                return true;
        return false;
    }

    private bool IsChangedAbove(NestedTracked held, int slot)
    {
        var source = held.Source;
        if (source is not null && source.Entity.SpoSlotVersion(slot) > held.SeenOf(slot))
            return true;
        for (var above = parent; above is not null; above = above.parent)
        {
            if (source is not null && ReferenceEquals(above, source.Entity.SpoOwner))
                break; // the source's level, compared above
            if (!above.map.TryGetValue(held.MapKey, out var record))
                continue;
            if (ReferenceEquals(record, source))
                break;
            if (record.Entity.SpoSlotVersion(slot) > 0)
                return true;
        }
        return false;
    }

    /// <summary>
    /// Whether the object this child's copy stands for is deleted above it (card P1.F5b.2a): an ancestor marked it for delete, or the
    /// instance it was copied from left its ObjectSpace (a committed delete, a new object deleted again, or a reload that found no row).
    /// False for a new object of this child.
    /// </summary>
    internal bool IsDeletedAbove(SPOLiteObject copy) => TrackedOf(copy) is NestedTracked { IsNew: false } held && IsDeletedAbove(held);

    private bool IsDeletedAbove(NestedTracked held)
    {
        if (held.Source is { } source && source.Entity.SpoOwner is null)
            return true;
        ChainSource(held.Info.Identity, held.Id, out var marked);
        return marked;
    }

    // Whether the ancestors have a say about this copy when it is reloaded (card P1.F5b.3): true with the record to copy again, or with
    // null when the object is gone above (marked for delete, deleted, or soft-deleted there and not here); false when no ancestor holds
    // it and it never was a copy, so only the database can say.
    private bool HeldAbove(NestedTracked held, out Tracked? from)
    {
        from = ChainSource(held.Info.Identity, held.Id, out var hidden, includeNew: true);
        if (hidden || held.Source is { Entity.SpoOwner: null })
        {
            from = null;
            return true;
        }
        if (from is null)
            return false;
        if (!ReferenceEquals(from.Info, held.Info)
            || (held.Info.HasSoftDelete && held.Entity.SpoHasSystemFields && from.Entity.SystemIsDeleted && !held.Entity.SystemIsDeleted))
            from = null;
        return true;
    }

    // The copy takes the ancestor's current values again, as when it was first made: its changes and marks are dropped, no load hook
    // runs, and it starts from the versions of this moment.
    private List<(SPOLiteObject Entity, List<string> Names)>? CopyAgain(NestedTracked held, Tracked from, List<Tracked>? marked = null)
    {
        var (info, entity) = (held.Info, held.Entity);
        var targets = ReferenceTargets(held);
        entity.SpoBeginLoading();
        NoteReload(info, entity); // written again, for a child of this one
        entity.SpoSetNotGranted(null);
        companyTable?.Remove(entity);
        held.PendingCompany = null; // a company chosen here goes with the other changes; the source's counts again
        entity.SpoCopyFrom(from.Entity);
        CloneArrays(info, entity);
        entity.SpoEndLoading();
        CopyErased(from, entity);
        var undeleted = held.PendingDelete;
        if (undeleted)
            Note(SpoObjectsChangeKind.Undeleted, entity);
        (held.PendingDelete, held.Purge, held.PendingRestore) = (false, false, false);
        ForgetCascadesOf(held);
        (held.Source, held.Stamp, held.Seen) = (from, ChangeVersionOf(from), null);
        var restored = RepairReferencesAfterReload(marked);
        UnloadCollections(held);
        Ungroup(held);
        FollowReloadedReferences(held, targets);
        if (undeleted)
            RejoinUndeleted(held);
        return restored;
    }

    // This ObjectSpace's tracked instance for a key, or a copy of what the chain holds, made as a first touch makes it; null when the object is
    // gone or hidden here or above. A new object of an ancestor has a copy too (card P1.F5b.7).
    private SPOLiteObject? CopyOfAbove(EntityInfo info, SpoKeyValue key)
    {
        if (map.TryGetValue((info.Identity, key), out var held))
            return held.PendingDelete || held.Forgotten ? null : held.Entity;
        if (ChainHides(info.Identity, key))
            return null;
        return CopyFromChain(info, key, includeNew: true, out var from) is { } copy ? TrackLoaded(info, copy, key, from) : null;
    }

    // The collections of the owners that the nearest ancestor holds loaded (card P1.F5b.7): per owner key, this ObjectSpace's copies of the items, in
    // the ancestor's order, with no statement. The ancestor's collection already counts what it has added and removed and has not committed, so
    // the chain rule holds. Null when nothing is answered: no ancestor, a read-only load, or deleted rows asked for (a loaded collection hides them).
    private Dictionary<object, List<object>>? CollectionsFromParent(EntityInfo ownerInfo, AssociationMetadata association, IReadOnlyList<object> owners, bool includeDeleted)
    {
        if (parent is null || readOnlyRows is not null || includeDeleted)
            return null;
        Dictionary<object, List<object>>? answered = null;
        foreach (var owner in owners)
        {
            var entity = (SPOLiteObject)owner;
            if (!ownerInfo.TryKeyOf(entity, out var key) || ChainSource(ownerInfo.Identity, key, out _, includeNew: true) is not { } source
                || !ReferenceEquals(source.Info, ownerInfo) || source.Entity.SpoFindCollectionCore(association.AssociationName) is not { IsLoaded: true } held
                || held is not IEnumerable items)
                continue;
            var list = new List<object>();
            foreach (SPOLiteObject item in items)
                if (model.FindEntity(item.GetType()) is { } itemInfo && itemInfo.TryKeyOf(item, out var itemKey) && CopyOfAbove(itemInfo, itemKey) is { } copy)
                    list.Add(copy);
            (answered ??= [])[ownerInfo.KeyOf(owner).ValueAt(0)] = list;
        }
        return answered;
    }

    // An object copied from the chain was not loaded: its load hooks and ObjectLoaded do not run.
    private bool IsCopy(EntityInfo info, SPOLiteObject entity) =>
        parent is not null && info.TryKeyOf(entity, out var key) && map.TryGetValue((info.Identity, key), out var held)
        && held is NestedTracked { Source: not null } && ReferenceEquals(held.Entity, entity);

    // Rows the chain hides count with this ObjectSpace's own marks when a read must reach past them.
    private int ChainPendingDeletesOf(EntityInfo info)
    {
        var classes = info.Levels is null ? null : model.ClassesOf(info);
        var count = 0;
        for (var above = parent; above is not null; above = above.parent)
            foreach (var tracked in above.map.Values)
                if (tracked.PendingDelete && (tracked.Info == info || (classes is not null && classes.Contains(tracked.Info))))
                    count++;
        return count;
    }
}
