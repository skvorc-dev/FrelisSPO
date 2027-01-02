using Frelis.SPO.Core.Schema;
using System.Diagnostics;
using System.Globalization;
using Frelis.SPO.Abstractions.Data;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Schema;
using System.Linq.Expressions;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Resources;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Core.ObjectSpace;

/// <summary>The ObjectSpace: identity map by entity + key, additions, change detection by the objects' change bits, atomic save.</summary>
/// <remarks>
/// One code path serves sync and async: the sync members run the same method with <c>async: false</c>, which then never awaits,
/// so nothing blocks on a pending task. Changes are noticed in the setters (D-106): an update writes the columns whose change bit is set
/// plus the system columns the save stamps. After a failed save the user's values, change bits and old values stay (D-30, D-81); only
/// values the save itself set (audit times and "by" columns, soft delete) are restored. Change bits are cleared only after a commit.
/// <para>
/// An SPOObject&lt;TKey&gt; entity keeps audit times, soft delete and the version check (D-31). An SPOLiteObject&lt;TKey&gt; entity has none of
/// these, and a switched-off feature is absent too (D-77): a delete without soft delete is a real DELETE and an update without a version
/// is matched by key alone, so an update or delete that changes no row is "row missing" (D-110).
/// </para>
/// </remarks>
internal sealed partial class SpoObjectSpace(SpoModel model, ISpoConnection? initialConnection, ISpoExecutionContext? context = null, SpoObjectSpaceOptions? options = null,
    ISpoConnectionOpener? opener = null, bool isSystem = false, string? systemReason = null)
    : ISpoObjectSpace, ISpoObjectOwner
{
    /// <summary>The model this ObjectSpace runs on; the middle tier names a value error's entity and field from it (card P1.F26.22).</summary>
    internal SpoModel Model => model;

    // Card P1.F23.3: counted open here and closed where the ObjectSpace releases its opener, so the up-down counter is the number of ObjectSpaces alive.
    private readonly bool openCounted = SpoMetrics.ObjectSpaceOpened(model.Provider.Name, model.DataLayerName);

    // P1.F10.1: checked once, when the ObjectSpace is created; the ObjectSpace keeps this one instance for its whole life.
    public ISpoExecutionContext Context { get; } = SpoExecutionContextException.Check(
        isSystem ? context as SpoExecutionContext is { IsSystem: true } system ? system : SpoExecutionContext.CreateSystem()
            : context ?? options?.Context ?? SpoExecutionContext.Empty, model.TenantMode, model.CompanyMode, isSystem);

    // P1.F10.4: the one pipeline that scopes every statement to the ObjectSpace's rows; built from the checked context above.
    // Initializers run in order, so Context above has already refused a missing tenant; a system ObjectSpace has none (P1.F10.10).
    // Card P1.F10.7: with the query filters of the data layer, which render for the dialect of the connection, so the scope is made at
    // its first use, when the connection is open or opens.
    // A row that becomes a tracked object must keep field grants, including within a package projection's elevation.
    private RowScope rowScope => rowElevation > 0 ? RowElevatedScope : elevation > 0 ? ElevatedScope : ignoringScope ?? BaseScope;

    // A system ObjectSpace keeps its tenant (card P1.F10.10); the seam and field access read IsSystem and stay off for it.
    // A remote client has no seam and no grants of its own: every rule is the server's, and a field the server withholds is absent from the row (D-164).
    private RowScope BaseScope => scope ??= remote is not null ? RowScope.For(model, Context, null, null)
        : RowScope.For(model, Context, QueryFilterSeam.For(model, Context, () => OpenedDialect ?? model.Dialect ?? Dialect, this),
        FieldGrants.For(model, Context, IsSystem, this));

    // The scope of the one query that runs, when it leaves out global filters (IgnoreFilter, card P1.F10.7b); set from the translation to
    // the end of its own rows, cleared before its Includes load, so what it loads on the side keeps every filter.
    private RowScope? ignoringScope;

    private void IgnoreFilters(EntityInfo info, IReadOnlyList<string> ignored)
    {
        if (ignored.Count == 0)
            return;
        ignoringScope = BaseScope.Ignoring(info, ignored);
    }

    private RowScope? scope;

    private class Tracked(EntityInfo info, SPOLiteObject entity, IdKey id, bool isNew)
    {
        // There is one record per tracked object, so the yes/no states share one word with its order: the low byte holds the states.
        [Flags]
        private enum Flag : byte
        {
            PendingDelete = 1,
            Purge = 2,
            PendingRestore = 4,
            IsNew = 8,
            Forgotten = 16,
            Excluded = 32,
            Settled = 64,
            Candidate = 128,
        }

        private uint bits = isNew ? (uint)Flag.IsNew : 0;

        private bool Has(Flag flag) => (bits & (uint)flag) != 0;

        private void Set(Flag flag, bool value) => bits = value ? bits | (uint)flag : bits & ~(uint)flag;

        // The place of the record in the identity map's listing (card P1.F6.A13); the map sets it when it takes the record in, 24 bits of it.
        // The candidates of a commit are visited in this order, so a commit writes in the order it did when it walked the map.
        public int Order { get => (int)(bits >> 8); set => bits = (bits & 0xFF) | ((uint)value << 8); }

        // The key as the identity map holds it (card P1.F6.A11); it changes only while the object is new, when its Id is set (D-110).
        // The SpoKeyValue for the public API is made on demand.
        // The SpoKeyValue is built on the first Key access and kept; a re-key (Id set) drops it.
        private IdKey idKey = id;
        private SpoKeyValue? keyValue;
        public IdKey Id { get => idKey; set { idKey = value; keyValue = null; } }
        public SpoKeyValue Key { get => keyValue ??= idKey.ToKeyValue(); set { idKey = value; keyValue = value; } }
        public MapKey MapKey => new(Info.Identity, Id);
        public EntityInfo Info { get; } = info;
        public SPOLiteObject Entity { get; } = entity;
        public bool PendingDelete { get => Has(Flag.PendingDelete); set => Set(Flag.PendingDelete, value); }
        // With PendingDelete: the commit removes the row for real, also of a class with soft delete (P1.F5.6).
        public bool Purge { get => Has(Flag.Purge); set => Set(Flag.Purge, value); }
        // A soft-deleted object the commit makes live again (P1.F5.6).
        public bool PendingRestore { get => Has(Flag.PendingRestore); set => Set(Flag.PendingRestore, value); }
        // Added and not yet committed.
        public bool IsNew { get => Has(Flag.IsNew); set => Set(Flag.IsNew, value); }
        public int SavingAttempt { get; set; } // the commit attempt in which its saving hook last ran (D-78)
        private int deleting; // the attempt below in the upper 31 bits, the state behind it in the lowest: no field of its own per tracked object
        public int DeletingAttempt { get => deleting >> 1; set => deleting = (value << 1) | (deleting & 1); } // the commit attempt in which its deleting hook ran (D-123)
        // Pending delete, and every changed value was set by its own deleting hook: such a change asks for no saving hook.
        public bool ChangedByDeletingOnly { get => (deleting & 1) != 0; set => deleting = value ? deleting | 1 : deleting & ~1; }
        // Untracked again; a hook may forget an object the running pass still lists.
        public bool Forgotten { get => Has(Flag.Forgotten); set => Set(Flag.Forgotten, value); }
        // Left out of the running commit attempt by a Committing handler (P1.F5.7).
        // Also true while Settled: a commit leaves a settled object out exactly as it leaves an excluded one out.
        public bool Excluded { get => (bits & (uint)(Flag.Excluded | Flag.Settled)) != 0; set => Set(Flag.Excluded, value); }
        // Left out of every database phase of a commit: excluded, settled, or an object of a non-persistent class (card P1.F5b.4), which
        // takes part in the saving passes and the hooks behind the commit but never in a statement, a lock, a number or the write gate.
        public bool SkipsDatabase => Excluded || Info.IsNonPersistent;
        // Its pending delete is written by the running transaction block and waits for the block's end (D-86): no later commit of
        // the block writes it again, and the object stays tracked and marked until the block commits.
        public bool Settled { get => Has(Flag.Settled); set => Set(Flag.Settled, value); }
        // In the candidate list of its ObjectSpace (card P1.F6.A13): it may have something for the next commit to write.
        public bool Candidate { get => Has(Flag.Candidate); set => Set(Flag.Candidate, value); }
        public LoadGroup? Group { get; set; } // the objects it was last loaded with: what a lazy load batches over (D-83)
        public int GroupPlace { get; set; } // its place in that group
    }

    private const long FirstVersion = 1;

    // P1.F9.1b: an ObjectSpace of a data layer gets no connection when it is created; it opens one at its first database call, on that
    // call's path: EnsureOpenAsync right after BeginCall on an async call, and the getter below on a sync one (or on any call that reads
    // the connection first). A failed open leaves it unopened, so the next call tries again.
    private ISpoConnection? opened = initialConnection ?? (opener is null ? throw new ArgumentNullException(nameof(opener)) : null);
    private ISpoRowConnection? openedRows = initialConnection as ISpoRowConnection;
    private SpoTraceScope? openedTrace = (initialConnection as ISpoTracedConnection)?.Trace;

    private ISpoConnection connection => opened is not null && !LinkGone ? opened : OpenNow();

    private ISpoConnection OpenNow()
    {
        // Card P1.F14.5: before the connection, so a refused context leaves the ObjectSpace unopened and the next call asks again.
        if (GuardedContext is { } guard)
            RunSynchronously(guard.RefreshAsync(this, model, false, default));
        Adopt((opener ?? SiblingOpener)!.Open()); // A replaced model-owned connection has the original model source.
        return opened!;
    }

    // Card P1.F14.5: the security package's guard of the context, for an ordinary ObjectSpace with a database behind it; null otherwise (no security, a system or remote ObjectSpace).
    private ISpoContextAdmission? GuardedContext => IsSystem || remote is not null || (inMemorySpace && parent is null) ? null : model.ContextAdmission;

    // A synchronous call asks the guard with async: false, which completes without waiting; anything else is a bug of the guard.
    private static void RunSynchronously(ValueTask task)
    {
        if (!task.IsCompletedSuccessfully)
        {
            if (task.IsCompleted)
                task.GetAwaiter().GetResult(); // rethrows its failure
            else
                throw new InvalidOperationException(CoreMessages.ObjectSpaceGuardNotSynchronous);
        }
    }

    // A non-persistent ObjectSpace opens nothing here: what it reads asks for the connection itself, and a local call needs none (card P1.F5b.5).
    private ValueTask EnsureOpenAsync(bool async, CancellationToken ct) =>
        remote is not null || opened is not null || !async || (inMemorySpace && (parent is null || parent.disposed)) ? ValueTask.CompletedTask : OpenLazilyAsync(ct);

    private async ValueTask OpenLazilyAsync(CancellationToken ct)
    {
        if (GuardedContext is { } guard)
            await guard.RefreshAsync(this, model, true, ct);
        Adopt(await (opener ?? SiblingOpener)!.OpenAsync(ct));
    }

    // The root may have replaced its connection since this space last used it. Drop only the borrowed binding;
    // the next database call borrows from the root again, while the objects and their pending changes stay here.
    private void DropStaleBorrow(SpoObjectSpace root)
    {
        if (parent is null || opened is not { } borrowed || ReferenceEquals(borrowed, root.opened))
            return;
        opened = null;
        openedRows = null;
        openedTrace = null;
    }

    private void Adopt(ISpoConnection connection)
    {
        opened = connection;
        openedRows = connection as ISpoRowConnection;
        openedTrace = (connection as ISpoTracedConnection)?.Trace;
        if (rare is not null)
            rare.LinkedConnectionBorrowers = 0;
    }

    /// <summary>Whether the ObjectSpace has opened its connection; one of a data layer opens it at its first database call.</summary>
    internal bool IsOpened => opened is not null;

    /// <summary>True for an ObjectSpace from <c>CreateSystemObjectSpace</c> (P1.F9.1b); steps F10 and F15 read it.</summary>
    internal bool IsSystem { get; } = isSystem;

    /// <summary>Why a system ObjectSpace was created, cleaned; null for an ordinary one.</summary>
    internal string? SystemReason { get; } = systemReason;

    /// <summary>The loading mode of this ObjectSpace: the options' override, else the model's (D-83).</summary>
    internal bool ExplicitLoading { get; } = options?.ExplicitLoading ?? model.ExplicitLoading;

    // D-107: a provider connection with typed row access; entities with generated row code then load and save without boxed rows.
    private ISpoRowConnection? rowConnection
    {
        get
        {
            // A non-persistent ObjectSpace without a link, or whose link is gone, has no typed row access: creating an object there must work,
            // and a read reports the missing link itself (card P1.F5b.5).
            if (inMemorySpace && (parent is null || LinkGone))
                return null;
            if (opened is null && remote is null)
                OpenNow();
            return openedRows;
        }
    }

    internal ISpoRowConnection? RowConnection => rowConnection;

    // P1.F5.9: the connection's trace scope, set by the model when it has a trace; null otherwise, and then nothing below runs.
    private SpoTraceScope? trace
    {
        get
        {
            if (inMemorySpace && (parent is null || LinkGone))
                return null;
            if (opened is null && remote is null) // a remote ObjectSpace has no connection and so no trace scope
                OpenNow();
            return openedTrace;
        }
    }

    // Tells the trace what the next statements are for. The provider adds the SQL text and the parameters.
    private void TraceAs(SpoTraceOperation operation, EntityInfo info, StatementCause? cause = null)
    {
        if (operationSpan is not null)
            TagOperationSpan(info);
        trace?.Set(operation, info.Metadata.ClrName, cause);
    }

    // Card P1.F23.1: the counts per operation of a commit that was written; never a key or a value.
    private static void TraceCommitted(SpoTraceSink sink, List<(Tracked Tracked, long? Version, SpoChangeOperation Operation)> pending, long started)
    {
        int inserted = 0, updated = 0, deleted = 0, restored = 0, purged = 0;
        for (var i = 0; i < pending.Count; i++)
        {
            switch (pending[i].Operation)
            {
                case SpoChangeOperation.Added: inserted++; break;
                case SpoChangeOperation.Updated: updated++; break;
                case SpoChangeOperation.Deleted: deleted++; break;
                case SpoChangeOperation.Restored: restored++; break;
                default: purged++; break;
            }
        }
        sink.Commit(SpoTraceEvent.CommitFinished, new SpoTraceCommit(inserted, updated, deleted, restored, purged, Stopwatch.GetElapsedTime(started)));
    }

    // One line when changes are thrown away by Dispose: how many and of which classes, never a key or a value.
    private void TraceDiscardedChanges()
    {
        // Never opens: an ObjectSpace that never touched its database reports through the model's trace.
        var sink = openedTrace?.Sink ?? model.Trace;
        if (sink is not { IsActive: true })
            return;
        var count = 0;
        SortedSet<string>? names = null;
        for (var i = 0; i < added.Count; i++)
        {
            count++;
            (names ??= new SortedSet<string>(StringComparer.Ordinal)).Add(added[i].Info.Metadata.ClrName);
        }
        foreach (var tracked in map.Values)
        {
            if (tracked.IsNew || !IsPending(tracked))
                continue;
            count++;
            (names ??= new SortedSet<string>(StringComparer.Ordinal)).Add(tracked.Info.Metadata.ClrName);
        }
        if (names is not null)
            sink.Message(SpoTraceEvent.ChangesDiscarded, CoreMessages.TraceChangesDiscarded(count, string.Join(", ", names)));
    }

    // D-96, card P1.F6.A10: a new ObjectSpace per call is the web and middle-tier pattern, so the identity map, the retired keys and the list
    // of new objects are created on the first write. The names below read through a shared empty instance and so need no null check; it is
    // never written to (every write goes through the *W property, which creates the real one first), and the members that run on it
    // (TryGetValue, Remove, RemoveAll, enumeration, Clear of a set or dictionary) change nothing when it is empty. Clear of a List is not
    // one of them: it counts as a change even then, and an ObjectSpace on another thread that enumerates the shared list fails.
    private static readonly IdentityMap NoTracked = new();
    private static readonly Dictionary<MapKey, Tracked> NoRetired = [];
    private static readonly List<Tracked> NoAdded = [];
    private IdentityMap? trackedByKey;
    private List<Tracked>? addedObjects;
    // The keys new objects left when their Id was set; a tracked foreign key that still holds one is SPO1070 at commit (D-110).
    private Dictionary<MapKey, Tracked>? retiredByKey;

    /// <summary>True while the shared empty instances are still empty: a direct write to <c>map</c>, <c>added</c> or <c>retiredKeys</c> would corrupt every ObjectSpace in the process.</summary>
    internal static bool SharedEmptiesAreEmpty => NoTracked.Count == 0 && NoRetired.Count == 0 && NoAdded.Count == 0;

    /// <summary>Starts to enumerate the shared empty instances; the returned action goes on and throws when one was changed in between, as another ObjectSpace would.</summary>
    internal static Action WatchSharedEmpties()
    {
        IEnumerator<Tracked> objects = NoTracked.Values.GetEnumerator(), added = NoAdded.GetEnumerator();
        System.Collections.IEnumerator retired = NoRetired.GetEnumerator();
        return () =>
        {
            objects.MoveNext();
            added.MoveNext();
            retired.MoveNext();
        };
    }

    private IdentityMap map => trackedByKey ?? NoTracked;
    private IdentityMap MapW => trackedByKey ??= new();
    private List<Tracked> added => addedObjects ?? NoAdded;
    private List<Tracked> AddedW => addedObjects ??= [];
    private Dictionary<MapKey, Tracked> retiredKeys => retiredByKey ?? NoRetired;
    private Dictionary<MapKey, Tracked> RetiredW => retiredByKey ??= [];
    private int userCodeDepth; // above zero while a hook or an event handler runs inside a busy call (the root's counts for its tree)
    private int busy; // this ObjectSpace is in a call
    private int treeBusy; // on a root: a call runs somewhere in its tree of nested ObjectSpaces (D-82, card P1.F5b.3)
    private bool disposed;
    private bool discarded; // after an uncertain commit nothing this ObjectSpace holds can be trusted

    public T CreateObject<T>() where T : SPOLiteObject => (T)CreateCore(typeof(T), null);

    public T CreateObject<T>(SpoKeyValue key) where T : SPOLiteObject
    {
        ArgumentNullException.ThrowIfNull(key);
        return (T)CreateCore(typeof(T), key);
    }

    public SPOLiteObject CreateObject(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return CreateCore(type, null);
    }

    // D-78, D-80: the generated factory makes the instance, the key rules are those of AddCore, and AfterConstruction runs last. A given
    // key is checked before the instance exists, so a refused key leaves nothing behind.
    // A server apply (card P1.F26.6) knows the class by its entity id only, so it passes the EntityInfo instead of a type.
    private SPOLiteObject CreateCore(Type? type, SpoKeyValue? key, EntityInfo? known = null, Action<Tracked>? onCreated = null,
        bool deferKeyCollision = false)
    {
        EntityInfo info;
        SPOLiteObject entity;
        Tracked tracked;
        var nested = Enter(CallKind.Change, "CreateObject");
        try
        {
            RefuseAllTenants();
            info = known ?? InfoFor(type!); // Safe: every caller passes a type or the EntityInfo.
            if (info.IsView)
                throw new SpoObjectSpaceException(SpoObjectSpaceException.ViewReadOnly, CoreMessages.ObjectSpaceViewReadOnly(info.Metadata.ClrName, "CreateObject"));
            if (!info.IsUsable)
                throw new SpoObjectSpaceException(SpoObjectSpaceException.EntityNotInModel, CoreMessages.ObjectSpaceEntityNotInModel(type?.Name ?? info.Metadata.ClrName));
            if (info.Metadata.KeyGeneratedByDatabase)
            {
                // D-135: the database gives the key. A pending object may belong to a local or a remote root ObjectSpace.
                if (key is not null)
                    throw new SpoObjectSpaceException(SpoObjectSpaceException.GeneratedKeyAssigned, CoreMessages.ObjectSpaceGeneratedKeyAssigned(info.Metadata.ClrName));
                if (parent is not null)
                    throw new SpoObjectSpaceException(SpoObjectSpaceException.KeyPendingNotSupported, CoreMessages.ObjectSpaceKeyPendingNotSupported(info.Metadata.ClrName));
            }
            if (key is not null)
            {
                if (!info.Fits(key) || key.Count != 1)
                    throw new ArgumentException(CoreMessages.ObjectSpaceKeyMismatch(info.Metadata.ClrName), nameof(key));
                var value = key.ValueAt(0);
                if (value is string { Length: 0 })
                    throw new SpoObjectSpaceException(SpoObjectSpaceException.KeyRequired, CoreMessages.ObjectSpaceKeyRequired(info.Metadata.ClrName));
                // D-130: a key longer than the class declares is refused before the instance exists.
                if (value is string text && info.Table.Columns[info.KeyColumns[0]].MaxLength is { } keyLength && text.Length > keyLength)
                    throw SpoValueException.TextTooLong(info.Table.Name, info.Table.Columns[info.KeyColumns[0]].Name, keyLength).For(info.Metadata.ClrName);
                if (value is Guid guid && guid == Guid.Empty)
                    key = null; // filled below, by AddCore
                else if (!deferKeyCollision && map.ContainsKey((info.Identity, key)))
                    throw new ArgumentException(CoreMessages.ObjectSpaceKeyAlreadyTracked(info.Metadata.ClrName), nameof(key));
            }

            // Safe: every model entity derives from SPOLiteObject (D-110), and IsUsable (checked above) requires the generated factory.
            entity = (SPOLiteObject)info.Metadata.CreateInstance!();
            if (key is not null)
                entity.SystemAssignId(key.ValueAt(0));
            tracked = AddCore(entity, deferKeyCollision);
            onCreated?.Invoke(tracked);
        }
        finally
        {
            Leave(nested);
        }

        // Outside the busy section, so the setters the hook calls behave as they do for the application (an Id it sets re-keys at once).
        if ((HooksOf(info) & SpoHookMask.AfterConstruction) != 0)
        {
            try
            {
                entity.SpoAfterConstruction();
            }
            catch
            {
                var cleanup = Enter(CallKind.Change, "CreateObject");
                try
                {
                    Forget(tracked);
                }
                finally
                {
                    Leave(cleanup);
                }
                throw;
            }
        }

        // The object is complete: announced outside the busy section, like its hook, so a handler may use the ObjectSpace freely.
        Note(SpoObjectsChangeKind.Created, entity);
        RaiseStateChanges(insideCall: false);
        return entity;
    }

    // Starts tracking the instance CreateObject just made. Nothing else reaches this (P1.F5.8): an object made with new, or one of
    // another ObjectSpace, never joins; GetObject brings a row into this ObjectSpace instead.
    private Tracked AddCore(SPOLiteObject entity, bool deferKeyCollision = false)
    {
        var info = InfoFor(entity.GetType());
        // The application assigns every key but a Guid, which is filled here when empty; a null or empty string key identifies nothing (KEY-01).
        if (info.HasEmptyStringKey(entity))
            throw new SpoObjectSpaceException(SpoObjectSpaceException.KeyRequired, CoreMessages.ObjectSpaceKeyRequired(info.Metadata.ClrName));
        // Nothing is set here but an empty Guid key, for every entity and key type (D-50, D-110); the audit fields are set on save, only for SPOObject<TKey>.
        // A generated key is a system write (D-106): no change bit, no event.
        if (info.HasGuidKey && info.KeyOf(entity) == Guid.Empty)
        {
            var generated = SpoGuid.NewVersion7(model.TimeProvider);
            if (entity is SPOLiteObject<Guid> keyed)
                keyed.SystemSetId(generated);
            else
                info.SetKey(entity, generated);
        }
        // D-135: a key the database generates is pending until the insert; its record has a key of its own, so two never collide on 0.
        var key = (info.Identity, info.Metadata.KeyGeneratedByDatabase ? NewPendingKey(entity) : info.KeyOf(entity));
        if (map.ContainsKey(key))
        {
            if (!deferKeyCollision)
                throw new ArgumentException(CoreMessages.ObjectSpaceKeyAlreadyTracked(info.Metadata.ClrName), nameof(entity));
            // Keep the existing identity-map entry. The clone's actual Id is available on the object, and the normal commit key rules
            // promote this placeholder if the key becomes free or refuse the insert attempt when it is still taken.
            var placeholder = new SpoKeyValue(new object());
            (deferredCloneKeys ??= new(ReferenceEqualityComparer.Instance))[entity] = placeholder;
            key = (info.Identity, placeholder);
        }
        entity.SpoAttach(this, SlotCountOf(info, entity));
        var tracked = parent is null ? new Tracked(info, entity, key.Item2, isNew: true) : new NestedTracked(info, entity, key.Item2, isNew: true, source: null);
        MapW[key] = tracked;
        // The key has a holder again: a link to it is a link to this object, not to the new object that left the key earlier.
        retiredKeys.Remove(key);
        AddedW.Add(tracked);
        AddCandidate(tracked);
        return tracked;
    }

    // Untracks a new object as if it had never been added: it leaves the map, the additions and this ObjectSpace.
    private void Forget(Tracked tracked)
    {
        pendingKeys?.Remove(tracked.Entity);
        deferredCloneKeys?.Remove(tracked.Entity);
        if (tracked.IsNew)
        {
            ReleaseStaged(tracked.Entity); // content of a file that will never be written (card P1.F5d.3)
            forgotNew = true; // a reference may still hold it (GuardReferencedInMemory)
        }
        LeaveCollections(tracked); // it is nobody's child any more (D-83)
        ForgetLinks(tracked);
        Ungroup(tracked);
        map.Remove((tracked.Info.Identity, tracked.Key));
        added.Remove(tracked);
        foreach (var retired in retiredKeys.Where(r => ReferenceEquals(r.Value, tracked)).Select(r => r.Key).ToList())
            retiredKeys.Remove(retired);
        tracked.Forgotten = true;
        tracked.Entity.SpoDetach();
    }

    // D-110: the Id setter of a new object re-keys the map at once. A key another tracked object holds is refused before the value is stored.
    // During a commit (a hook, an event handler) nothing is re-keyed here: the key rules behind them see the change; a null or empty
    // string Id makes no key, so the map keeps the last one and the commit refuses the object (SPO1065).
    void ISpoObjectOwner.OnIdChanging(SPOLiteObject entity, object? newId)
    {
        if (disposed || discarded || newId is null or string { Length: 0 })
            return;
        var tree = RootSpace;
        if (Volatile.Read(ref tree.treeBusy) != 0)
        {
            // Inside a hook or an event handler the key rules behind it see the change of an ObjectSpace that is in a call. Any other setter
            // call while a call of the tree runs comes from outside it (another thread, a callback of the provider): it is refused, and the
            // setter stores nothing.
            if (Volatile.Read(ref tree.userCodeDepth) == 0)
                throw new SpoObjectSpaceException(SpoObjectSpaceException.ConcurrentUse, CoreMessages.ObjectSpaceConcurrentUse);
            if (Volatile.Read(ref busy) != 0)
                return;
        }
        var info = InfoFor(entity.GetType());
        var name = info.Metadata.ClrName;
        var identity = info.Identity; // the identity map's name for the class: the root's for a hierarchy
        Tracked? tracked = null;
        if (!info.HasEmptyStringKey(entity) && TryRecord(info, entity, out var byKey))
            tracked = byKey;
        else
            tracked = added.Find(t => ReferenceEquals(t.Entity, entity)); // the map still holds the key it had before an empty Id
        if (tracked is null || !tracked.IsNew)
            return;
        if (IsKeyPending(tracked))
        {
            // D-135: the database gives the key; 0 is what the object already holds.
            if (!IsUnsetKey(newId))
                throw new SpoObjectSpaceException(SpoObjectSpaceException.GeneratedKeyAssigned, CoreMessages.ObjectSpaceGeneratedKeyAssigned(name));
            return;
        }
        var key = new SpoKeyValue(newId);
        if (key == tracked.Key)
            return;
        // The same exception type as CreateObject for a key another tracked object holds.
        if (map.TryGetValue((identity, key), out var holder) && !ReferenceEquals(holder, tracked))
            throw new ArgumentException(CoreMessages.ObjectSpaceKeyAlreadyTracked(name), "value"); // the setter's own parameter
        map.Remove((identity, tracked.Key));
        if (deferredCloneKeys?.Remove(entity) != true)
            RetiredW[(identity, tracked.Key)] = tracked;
        retiredKeys.Remove((identity, key));
        tracked.Key = key;
        MapW[(identity, key)] = tracked;
    }

    // Only an object not yet tracked here reaches this (a tracked Guid Id is never empty, SPO1078), so there is nothing to re-key:
    // the key just takes the model clock, as CreateObject would (D-35, D-44).
    Guid ISpoObjectOwner.NewGuidKey(SPOLiteObject entity) => SpoGuid.NewVersion7(model.TimeProvider);

    public void Delete(SPOLiteObject obj)
    {
        ArgumentNullException.ThrowIfNull(obj);
        var nested = Enter(CallKind.Change, "Delete");
        try
        {
            MarkDeleted(TrackedOf(obj));
            RaiseStateChanges();
        }
        finally
        {
            objectChanges = null;
            Leave(nested);
        }
    }

    // P1.F5.4: all or nothing. Every element is checked before the first one is marked, and the whole list is one call for the busy guard.
    public void Delete(IEnumerable<SPOLiteObject> objects)
    {
        ArgumentNullException.ThrowIfNull(objects);
        var nested = Enter(CallKind.Change, "Delete");
        try
        {
            var all = new List<Tracked>();
            foreach (var obj in objects)
            {
                if (obj is null)
                    throw new ArgumentException(CoreMessages.ObjectSpaceNullInList, nameof(objects));
                all.Add(TrackedOf(obj));
            }
            foreach (var tracked in all)
                MarkDeleted(tracked);
            RaiseStateChanges();
        }
        finally
        {
            objectChanges = null;
            Leave(nested);
        }
    }

    // A new object is untracked at once and gets no hook; a stored one is marked, and marking it again does nothing.
    private void MarkDeleted(Tracked tracked)
    {
        if (tracked.Forgotten)
            return; // twice in one list
        if (tracked.IsNew)
        {
            ForgetOwned(tracked); // while its collections still know what it owns
            Forget(tracked);
            Note(SpoObjectsChangeKind.Removed, tracked.Entity);
            return;
        }
        tracked.PendingRestore = false; // the later call decides
        if (!tracked.PendingDelete)
            Note(SpoObjectsChangeKind.DeleteMarked, tracked.Entity);
        if (!tracked.PendingDelete)
            tracked.ChangedByDeletingOnly = false;
        tracked.PendingDelete = true;
        AddCandidate(tracked);
        Ungroup(tracked); // a batched load never loads for an object that is marked for delete (D-83)
    }

    public void Restore(SPOLiteObject obj)
    {
        var nested = Enter(CallKind.Change, "Restore");
        try
        {
            var tracked = SoftDeleteTarget(obj, "Restore");
            // Only an object that was loaded as deleted has something to restore; a delete that is only marked here is undone by Rollback.
            if (tracked.IsNew || !tracked.Entity.SystemIsDeleted)
                throw NotDeleted(tracked);
            if (tracked.PendingDelete)
                Note(SpoObjectsChangeKind.Undeleted, tracked.Entity);
            var wasMarked = tracked.PendingDelete;
            (tracked.PendingDelete, tracked.Purge) = (false, false);
            tracked.PendingRestore = true;
            AddCandidate(tracked);
            JoinCollections(tracked); // a restored child is back in its owner's loaded collection (D-83)
            if (wasMarked)
            {
                List<(SPOLiteObject Entity, List<string> Names)>? restored = null;
                ResolveReferencesToUnmarked([tracked], ref restored);
                RaisePropertiesChanged(restored);
            }
            RaiseStateChanges();
        }
        finally
        {
            objectChanges = null;
            Leave(nested);
        }
    }

    public void Purge(SPOLiteObject obj)
    {
        RefuseRemote("Purge");
        var nested = Enter(CallKind.Change, "Purge");
        try
        {
            var tracked = SoftDeleteTarget(obj, "Purge");
            // A soft-deleted row, or an object marked for delete in this unit; a live, unmarked object is deleted first.
            if (tracked.IsNew || !(tracked.Entity.SystemIsDeleted || tracked.PendingDelete))
                throw NotDeleted(tracked);
            tracked.PendingRestore = false;
            if (!tracked.PendingDelete)
                Note(SpoObjectsChangeKind.DeleteMarked, tracked.Entity);
            (tracked.PendingDelete, tracked.Purge) = (true, true);
            AddCandidate(tracked);
            RaiseStateChanges();
        }
        finally
        {
            objectChanges = null;
            Leave(nested);
        }
    }

    // Restore and Purge are about soft delete: a class without it (a lite class, or soft delete switched off) has nothing for them.
    private Tracked SoftDeleteTarget(SPOLiteObject obj, string call)
    {
        var tracked = TrackedOf(obj);
        if (!tracked.Info.HasSoftDelete || !tracked.Entity.SpoHasSystemFields)
            throw SpoQueryNotSupportedException.ForNoSoftDelete(call, tracked.Info.Metadata.ClrName);
        return tracked;
    }

    private static SpoObjectSpaceException NotDeleted(Tracked tracked) =>
        new(SpoObjectSpaceException.NotDeleted, CoreMessages.ObjectSpaceNotDeleted(tracked.Info.Metadata.ClrName));

    // With async: false nothing is awaited, so the ValueTask is complete when it comes back and no task is made (card P1.F6.A15b).
    public T? GetObjectByKey<T>(SpoKeyValue key) where T : class =>
        GetCoreAsync<T>(false, key, default).GetAwaiter().GetResult();

    public Task<T?> GetObjectByKeyAsync<T>(SpoKeyValue key, CancellationToken cancellationToken = default) where T : class
    {
        cancellationToken.ThrowIfCancellationRequested();
        // The public contract is a Task; the answer from the identity map is already there, so only that one task is made.
        return GetCoreAsync<T>(true, key, cancellationToken).AsTask();
    }

    // P1.F5.1: any class compiles, the model decides at this call. A type that is not a queryable type of the model fails here (SPO1088),
    // never when the query runs, so views can become queryable later without a break.
    public IQueryable<T> Query<T>() where T : class
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ThrowIfDiscarded();
        // Card P1.F5b.11: a non-persistent class with a registered source is queryable too, through its source.
        if (SourceFor(typeof(T)) is null)
            _ = QueryableInfo(typeof(T));
        return new SpoQueryable<T>(this, typeof(T));
    }

    internal EntityInfo QueryableInfo(Type type)
    {
        var info = model.FindEntity(type);
        if (info is { IsNonPersistent: true })
            throw new SpoObjectSpaceException(SpoObjectSpaceException.NonPersistentNotQueryable, CoreMessages.ObjectSpaceNonPersistentNotQueryable(type.Name));
        if (info is null || !info.IsReadable)
            throw new SpoObjectSpaceException(SpoObjectSpaceException.NotQueryable, CoreMessages.ObjectSpaceNotQueryable(type.Name));
        return info;
    }

    internal Task<List<T>> ExecuteQueryAsync<T>(bool async, Type entityType, Expression expression, CancellationToken ct) =>
        CanRetryRead ? ExecuteQueryRetryingAsync<T>(async, entityType, expression, ct) : ExecuteQueryOnceAsync<T>(async, entityType, expression, ct);

    // The closure is made here, not in the entry point: a lambda that captures the parameters allocates its display class at the start of the method that contains it.
    private Task<List<T>> ExecuteQueryRetryingAsync<T>(bool async, Type entityType, Expression expression, CancellationToken ct) =>
        RetryReadAsync(async, "query", ct, () => ExecuteQueryOnceAsync<T>(async, entityType, expression, ct));

    private async Task<List<T>> ExecuteQueryOnceAsync<T>(bool async, Type entityType, Expression expression, CancellationToken ct)
    {
        var nested = Enter(CallKind.Read, "Query");
        try
        {
            ct = await BeginReadCallAsync(nested, ct, async, "ToListAsync").ConfigureAwait(false);
            // Card P1.F5b.11: a source is asked in this process; no connection is opened and nothing goes over the wire.
            if (model.FindEntity(entityType) is { } sourced && SourceOf(sourced) is { } source)
                return await SourceListAsync<T>(async, sourced, source, expression, ct);
            await EnsureOpenAsync(async, ct);
            // Encoded while the call runs, as the local translator translates: a captured value read here sees the ObjectSpace busy (card P1.F26.24b).
            var remotePlan = RefuseRemoteQuery(expression);
            if (remotePlan is not null)
            {
                // D-180: the rows of the answer are materialized like local rows, so they are filled the same way, through remote reads.
                if (!FillsRelated || remotePlan.Projection is not null)
                    return await RemoteListAsync<T>(async, remotePlan, ct);
                var outer = includedForFill;
                var answeredIncludes = includedForFill = remotePlan.Query.Include is { Count: > 0 } ? [] : null;
                List<T> answered;
                try
                {
                    answered = await RemoteListAsync<T>(async, remotePlan, ct);
                }
                finally
                {
                    includedForFill = outer;
                }
                if (Fills(InfoFor(remotePlan.EntityType)) || answeredIncludes is { Count: > 0 })
                    await FillLoadedAsync(async, answered, answeredIncludes, ct);
                return answered;
            }
            var info = InfoFor(entityType);
            TraceAs(SpoTraceOperation.Query, info);
            (var query, _, var projection, var project, _, var includes, var includeDeleted, var readOnly, var ignored, info) = TranslateQuery(expression, info);
            IgnoreFilters(info, ignored);
            CheckReadGranted(info); // D-178 (1): before any statement
            CheckJoinedReadGranted(projection);
            if (projection is not null)
            {
                return await ProjectAsync<T>(async, info, query, projection, ct);
            }
            if (project is not null)
            {
                var rows = async ? await connection.QueryAsync(rowScope.Query(query), ct) : connection.Query(rowScope.Query(query));
                var grouped = new List<T>(rows.Count);
                foreach (var row in rows)
                    grouped.Add((T)project(row)!);
                if (model.AuditReadTable is not null && grouped.Count > 0)
                    await RecordReadAuditAsync(async, info, "projection", query.Where, grouped.Count, null, ct);
                return grouped;
            }
            if (readOnly)
                readOnlyRows = [];
            // The list this query returns is what a later lazy load batches over (D-83).
            var group = GroupFor(info, Math.Max(1, LoadCapacityOf(query)));
            var shaped = await LoadEntitiesAsync<T>(async, info, query, ct, group);
            group?.Close();
            if (model.AuditReadTable is not null && shaped.Count > 0)
                await RecordEntityListReadAuditAsync(async, info, query.Skip is not null || query.Take is not null ? "page" : "query", query.Where, shaped, ct);
            ignoringScope = null;
            List<object>? included = null;
            if (includes.Count > 0)
            {
                var outer = includedForFill;
                included = includedForFill = FillsRelated ? [] : null;
                try
                {
                    await LoadIncludesAsync(async, shaped.ConvertAll(static e => (object)e!), includes, includeDeleted, ct);
                }
                finally
                {
                    includedForFill = outer;
                }
            }
            // D-180: the backing-field references of what this query materialized, after its includes.
            if (Fills(info) || included is { Count: > 0 })
                await FillLoadedAsync(async, shaped, included, ct);
            return shaped;
        }
        catch (Exception failure) when (LockError(failure) is { } locked)
        {
            throw locked; // D-86: the provider's lock error as the typed one, with the provider's exception inside
        }
        finally
        {
            readOnlyRows = null;
            ignoringScope = null;
            Leave(nested);
        }
    }

    /// <summary>Runs a query that ends in First, Single, Count or Any. Count and Any look at the database only.</summary>
    internal Task<TResult> ExecuteScalarAsync<TResult>(bool async, Type entityType, Expression expression, CancellationToken ct) =>
        CanRetryRead ? ExecuteScalarRetryingAsync<TResult>(async, entityType, expression, ct) : ExecuteScalarOnceAsync<TResult>(async, entityType, expression, ct);

    private Task<TResult> ExecuteScalarRetryingAsync<TResult>(bool async, Type entityType, Expression expression, CancellationToken ct) =>
        RetryReadAsync(async, "query", ct, () => ExecuteScalarOnceAsync<TResult>(async, entityType, expression, ct));

    private async Task<TResult> ExecuteScalarOnceAsync<TResult>(bool async, Type entityType, Expression expression, CancellationToken ct)
    {
        var nested = Enter(CallKind.Read, "Query");
        try
        {
            // The async twin of the terminal the query ends in: First -> FirstAsync, Count -> CountAsync.
            ct = await BeginReadCallAsync(nested, ct, async, ((expression as MethodCallExpression)?.Method.Name ?? "ToList") + "Async").ConfigureAwait(false);
            if (model.FindEntity(entityType) is { } sourced && SourceOf(sourced) is { } source)
                return await SourceScalarAsync<TResult>(async, sourced, source, expression, ct);
            await EnsureOpenAsync(async, ct);
            var terminalName = TerminalOperands.Name(expression);
            var all = terminalName == nameof(Queryable.All);
            var elementAt = terminalName == nameof(Queryable.ElementAt);
            var remotePlan = RefuseRemoteQuery(expression);
            if (remotePlan is not null)
            {
                if (!FillsRelated || remotePlan.Projection is not null)
                    return await RemoteScalarAsync<TResult>(async, remotePlan, ct, all, elementAt);
                var outer = includedForFill;
                var answeredIncludes = includedForFill = remotePlan.Query.Include is { Count: > 0 } ? [] : null;
                TResult answered;
                try
                {
                    answered = await RemoteScalarAsync<TResult>(async, remotePlan, ct, all, elementAt);
                }
                finally
                {
                    includedForFill = outer;
                }
                if (answered is SPOLiteObject one && (Fills(InfoFor(remotePlan.EntityType)) || answeredIncludes is { Count: > 0 }))
                    await FillLoadedAsync(async, [one], answeredIncludes, ct);
                return answered;
            }
            var info = InfoFor(entityType);
            TraceAs(SpoTraceOperation.Query, info);
            (var query, var terminal, var projection, var project, var aggregateColumn, var includes, var includeDeleted, var readOnly, var ignored, info) = TranslateQuery(expression, info);
            IgnoreFilters(info, ignored);
            CheckReadGranted(info); // D-178 (1): before any statement
            // A read-only query reads the database only, like a projection: nothing pending in this ObjectSpace shows in it (P1.F5.1d).
            if (readOnly && projection is null && project is null)
                readOnlyRows = [];
            object? result;
            switch (terminal)
            {
                case QueryTerminal.Count or QueryTerminal.LongCount:
                    var count = async ? await connection.CountAsync(rowScope.Query(query), ct) : connection.Count(rowScope.Query(query));
                    if (model.AuditReadTable is not null)
                        await RecordReadAuditAsync(async, info, "aggregate", query.Where, 1, null, ct);
                    // The conditional operator would unify both branches to long, so box each type on its own.
                    if (terminal == QueryTerminal.Count)
                        result = checked((int)count);
                    else
                        result = count;
                    break;
                case QueryTerminal.Any:
                    result = all != (async ? await connection.AnyAsync(rowScope.Query(query), ct) : connection.Any(rowScope.Query(query)));
                    if (model.AuditReadTable is not null)
                        await RecordReadAuditAsync(async, info, "aggregate", query.Where, 1, null, ct);
                    break;
                case QueryTerminal.Sum or QueryTerminal.Min or QueryTerminal.Max or QueryTerminal.Average:
                {
                    var kind = terminal switch
                    {
                        QueryTerminal.Sum => SpoAggregate.Sum,
                        QueryTerminal.Min => SpoAggregate.Min,
                        QueryTerminal.Max => SpoAggregate.Max,
                        _ => SpoAggregate.Average,
                    };
                    if (query.AggregateExpression is not null)
                    {
                        var storedExpr = async
                            ? await connection.AggregateAsync(rowScope.Query(query), kind, "__v", ct)
                            : connection.Aggregate(rowScope.Query(query), kind, "__v");
                        if (model.AuditReadTable is not null)
                            await RecordReadAuditAsync(async, info, "aggregate", query.Where, 1, null, ct);
                        var resultClr = Nullable.GetUnderlyingType(expression.Type) ?? expression.Type;
                        var resultNullable = Nullable.GetUnderlyingType(expression.Type) is not null || !expression.Type.IsValueType;
                        result = Aggregated(resultClr, resultNullable, terminal, storedExpr);
                        break;
                    }
                    // Safe: the translator sets the aggregate column for every aggregate terminal.
                    var aggregated = info.PropertyAt(aggregateColumn!.Value);
                    var columnName = info.Table.Columns[aggregateColumn.Value].Name;
                    rowScope.Grants?.Refuse(info, columnName); // card P1.F10.9: an aggregate would probe a withheld value
                    var stored = async
                        ? await connection.AggregateAsync(rowScope.Query(query), kind, columnName, ct)
                        : connection.Aggregate(rowScope.Query(query), kind, columnName);
                    if (model.AuditReadTable is not null)
                        await RecordReadAuditAsync(async, info, "aggregate", query.Where, 1, null, ct);
                    result = Aggregated(aggregated, terminal, stored);
                    break;
                }
                case QueryTerminal.List:
                    throw SpoQueryNotSupportedException.ForOperator(nameof(Queryable));
                default:
                    var single = terminal is QueryTerminal.Single or QueryTerminal.SingleOrDefault;
                    // Entities pending delete are dropped after the read, so read one row more for each of them.
                    // A projection reads the database only, like Count, and has nothing to drop.
                    var limit = (single ? 2 : 1) + (project is null && readOnlyRows is null ? PendingDeletesOf(info) : 0);
                    var limited = query with { Take = Math.Min(query.Take ?? limit, limit) };
                    if (projection is not null)
                    {
                        var projected = await ProjectAsync<TResult>(async, info, limited, projection, ct);
                        if (projected.Count == 0)
                            return terminal is QueryTerminal.First or QueryTerminal.Single
                                ? throw EmptyTerminal(elementAt)
                                : default!;
                        if (single && projected.Count > 1)
                            throw new InvalidOperationException(CoreMessages.QuerySequenceMoreThanOne);
                        return projected[0];
                    }
                    var found = project is null
                        ? await LoadEntitiesAsync(async, info, limited, ct)
                        : Shape(info, async ? await connection.QueryAsync(rowScope.Query(limited), ct) : connection.Query(rowScope.Query(limited)), project);
                    if (model.AuditReadTable is not null && found.Count > 0)
                    {
                        if (project is null)
                            await RecordEntityListReadAuditAsync(async, info, "page", query.Where, found, ct);
                        else
                            await RecordReadAuditAsync(async, info, "projection", query.Where, found.Count, null, ct);
                    }
                    if (found.Count == 0)
                        result = terminal is QueryTerminal.First or QueryTerminal.Single
                            ? throw EmptyTerminal(elementAt)
                            : null;
                    else if (single && found.Count > 1)
                        throw new InvalidOperationException(CoreMessages.QuerySequenceMoreThanOne);
                    else
                        result = found[0];
                    // One object, returned on its own: it batches with no list any more (D-83).
                    if (project is null && grouped && readOnlyRows is null && result is SPOLiteObject alone)
                        Ungroup(TrackedOf(alone));
                    ignoringScope = null;
                    List<object>? included = null;
                    if (project is null && includes.Count > 0 && found.Count > 0)
                    {
                        var outer = includedForFill;
                        included = includedForFill = FillsRelated ? [] : null;
                        try
                        {
                            await LoadIncludesAsync(async, [found[0]!], includes, includeDeleted, ct);
                        }
                        finally
                        {
                            includedForFill = outer;
                        }
                    }
                    // D-180: the one object returned, and what its includes loaded.
                    if (project is null && result is SPOLiteObject first && (Fills(info) || included is { Count: > 0 }))
                        await FillLoadedAsync(async, [first], included, ct);
                    break;
            }
            // Safe: for a null result TResult is the entity type of First/SingleOrDefault, a reference type.
            return (TResult)result!;
        }
        catch (Exception failure) when (LockError(failure) is { } locked)
        {
            throw locked; // D-86: the provider's lock error as the typed one, with the provider's exception inside
        }
        finally
        {
            readOnlyRows = null;
            ignoringScope = null;
            Leave(nested);
        }
    }

    /// <summary>Runs a projection query and populates the typed result list directly from <see cref="ISpoRowReader"/> when available (P1.F6a.5).</summary>
    private static Exception EmptyTerminal(bool elementAt) => elementAt
        ? new ArgumentOutOfRangeException("index")
        : new InvalidOperationException(CoreMessages.QuerySequenceEmpty);

    private async Task<List<T>> ProjectAsync<T>(bool async, EntityInfo info, SpoQuery query, Projection projection, CancellationToken ct)
    {
        var scoped = rowScope.Query(query);
        var companies = AddProjectionCompanies(info, projection, ref scoped);
        List<T> results;
        if (companies is null && rowConnection is not null && projection.Reader<T>() is { } read)
        {
            results = [];
            await rowConnection.QueryProjectionAsync(async, scoped, projection.SchemaColumns, projection.Ordinals, reader => results.Add(read(reader)), ct);
        }
        else
        {
            var rows = async ? await connection.QueryAsync(scoped, ct) : connection.Query(scoped);
            results = new List<T>(rows.Count);
            foreach (var row in rows)
            {
                results.Add((T)projection.Build(companies?.Read(row) ?? row)!);
                companies?.Count(row);
            }
        }
        if (results.Count > 0 && model.AuditReadTable is not null)
            await RecordProjectionReadAuditAsync(async, info, projection, query, "projection", results.Count, null, ct, companies);
        return results;
    }

    private const int DefaultLoadCapacity = 100;
    // A query without Take starts small and reserves DefaultLoadCapacity once its reader passes this many rows (card perf-capacity).
    private const int InitialLoadCapacity = 8;

    private static int LoadCapacityOf(SpoQuery query) => query.Take is { } take ? Math.Clamp(take, 0, DefaultLoadCapacity) : InitialLoadCapacity;

    /// <summary>Turns rows into projected results, or into tracked entities (the tracked instance wins; pending deletes are left out).</summary>
    private List<object?> Shape(EntityInfo info, IReadOnlyList<IReadOnlyList<object?>> rows, Func<IReadOnlyList<object?>, object?>? project) =>
        Shape<object?>(info, rows, project);

    // With a group, every returned object joins it (D-83): the list a later lazy load batches over. With kept, the row of every
    // returned object is added to it, for a caller that reads more from a row than the entity's own columns.
    private List<T> Shape<T>(EntityInfo info, IReadOnlyList<IReadOnlyList<object?>> rows, Func<IReadOnlyList<object?>, object?>? project, LoadGroup? group = null,
        List<IReadOnlyList<object?>>? kept = null)
    {
        var results = new List<T>(rows.Count);
        if (project is null && rows.Count > 0)
        {
            MapW.EnsureCapacity(map.Count + rows.Count);
            group?.Reserve(rows.Count);
        }
        // The new instances, when code runs after their rows: OnLoaded and ObjectLoaded run once all rows of the statement are
        // materialized and tracked, as on the typed path, so they may read through this ObjectSpace (D-83).
        var fresh = project is null && (HasAfterLoaded(info, readOnly: false) || info.Levels is not null) ? new List<(IdKey Key, SPOLiteObject Entity)>() : null;
        foreach (var read in rows)
        {
            if (project is not null)
            {
                results.Add((T)project(read)!);
                continue;
            }
            // D-84, card P1.F2b.5: a hierarchy class's row names its class in the type column; the object is created as that class.
            var (rowInfo, row) = read is RemoteBoxedRow remoteRow ? (remoteRow.Info, read) : info.Levels is null ? (info, read) : model.ConcreteRow(info, read, rowScope.Grants);
            var id = rowInfo.IdKeyOf(row);
            if (map.TryGetValue(new MapKey(info.Identity, id), out var existing))
            {
                if (!existing.PendingDelete || cascadeRead) // the tracked instance wins, with its in-memory values
                {
                    results.Add((T)(object)existing.Entity);
                    kept?.Add(read);
                    if (group is not null)
                        Regroup(existing, group);
                }
                else
                    (droppedForMark ??= []).Add(new(info.Identity, id));
                continue;
            }
            if (parent is not null && ChainHides(info.Identity, id)) // marked for delete in an ancestor: hidden here too (D-82)
            {
                (droppedForMark ??= []).Add(new(info.Identity, id));
                continue;
            }
            var entity = Materialize(rowInfo, row, deferLoaded: true);
            var loaded = NewLoaded(rowInfo, entity, id);
            MapW[new MapKey(info.Identity, id)] = loaded;
            if (group is not null)
                Regroup(loaded, group);
            fresh?.Add((id, entity));
            results.Add((T)(object)entity);
            kept?.Add(read);
        }
        if (fresh is null)
            return results;
        try
        {
            foreach (var (id, entity) in fresh)
                AfterLoaded(map[new MapKey(info.Identity, id)].Info, entity, readOnly: false);
        }
        catch
        {
            // A hook that throws fails the load of the statement: none of its new instances stays tracked.
            group?.Drop();
            foreach (var (id, entity) in fresh)
                if (map.TryGetValue(new MapKey(info.Identity, id), out var tracked) && ReferenceEquals(tracked.Entity, entity))
                {
                    map.Remove(new MapKey(info.Identity, id));
                    entity.SpoDetach();
                }
            throw;
        }
        return results;
    }

    // A new instance joins this ObjectSpace and takes the row's values while loading: the setters only store, so loading sets no change bit,
    // keeps no old value and raises no event (D-106); the loaded values are the baseline and the Id is fixed from here on (D-110).
    // With deferLoaded the caller runs AfterLoaded once every row of its statement is materialized, as on the typed path.
    private SPOLiteObject Materialize(EntityInfo info, IReadOnlyList<object?> row, bool readOnly = false, bool deferLoaded = false)
    {
        RefuseAllTenants();
        // A child copies what an ancestor holds, and reads the row only for an object no ancestor holds (D-82).
        if (parent is not null && !readOnly && CopyFromChain(info, info.KeyOf(row)) is { } copied)
            return copied;
        // Safe: every model entity derives from SPOLiteObject (D-110), and info is a usable class here: a hierarchy row is dispatched to its concrete class first (ConcreteRow).
        var entity = (SPOLiteObject)info.Metadata.CreateInstance!();
        Join(entity, SlotCountOf(info, entity), readOnly);
        entity.SpoBeginLoading();
        var hooks = HooksOf(info) & (SpoHookMask.OnLoading | SpoHookMask.OnLoaded);
        if (hooks != 0)
            RunLoadHook(entity, hooks & SpoHookMask.OnLoading);
        WriteRow(info, entity, row);
        entity.SpoEndLoading();
        if (!deferLoaded)
            AfterLoaded(info, entity, readOnly);
        return entity;
    }

    // Applies a boxed row while loading: a column not granted for read (card P1.F10.9) arrived as NULL and is not applied; its slot is marked.
    private void WriteRow(EntityInfo info, SPOLiteObject entity, IReadOnlyList<object?> row)
    {
        if (row is RemoteBoxedRow remoteRow)
        {
            WriteRemoteRow(info, entity, remoteRow);
            return;
        }
        if (rowScope.Grants?.Of(info) is not { WithholdsReads: true } answer)
        {
            if (info.HasProtected)
                RequireOpened(info, row, null);
            info.WriteValues(entity, row, info.Delayed.Length == 0 ? null : info.SkippedColumns(null));
            if (info.HasProtected || info.ProtectedFileNameColumn >= 0)
                NoteProtectedRow(info, entity, row);
            entity.SpoSetNotGranted(null);
            entity.SpoSetDelayedUnloaded(info.DelayedBitsOf(entity));
            return;
        }
        if (info.HasProtected)
            RequireOpened(info, row, answer.ReadDenied);
        info.WriteValues(entity, row, info.Delayed.Length == 0 ? answer.ReadDenied : info.SkippedColumns(answer.ReadDenied));
        if (info.HasProtected || info.ProtectedFileNameColumn >= 0)
            NoteProtectedRow(info, entity, row);
        entity.SpoSetNotGranted(answer.Mask(info, entity));
        entity.SpoSetDelayedUnloaded(info.DelayedBitsOf(entity));
    }

    // The typed twin of Materialize (D-107): the generated ReadBase/ReadOwn read the row by slot, under the same loading hooks.
    // The key already read by ReadKey is stored first so ReadBase does not read slot 0 a second time (P1.F6a.4).
    // With deferLoaded the caller runs AfterLoaded once its reader is closed: OnLoaded and ObjectLoaded may read through this
    // ObjectSpace (a lazy load, D-83), which needs the connection free.
    private SPOLiteObject Materialize(EntityInfo info, ISpoRowReader reader, IdKey key, int slotCount, bool readOnly = false, bool deferLoaded = false)
    {
        RefuseAllTenants();
        if (parent is not null && !readOnly && CopyFromChain(info, key) is { } copied)
            return copied;
        // Safe: as above; HasRowAccess implies generated metadata, so Rows is set.
        var entity = (SPOLiteObject)info.Metadata.CreateInstance!();
        Join(entity, slotCount, readOnly);
        entity.SpoBeginLoading();
        var hooks = HooksOf(info) & (SpoHookMask.OnLoading | SpoHookMask.OnLoaded);
        if (hooks != 0)
            RunLoadHook(entity, hooks & SpoHookMask.OnLoading);
        key.SetOn(entity);
        // Card P1.F6.3b: a column not granted for read arrived as NULL; it stays unread at its default and its slot is marked, as on the boxed path.
        // Card P1.F5e.1: a delayed column was selected as NULL too; its slot stays at the default and is marked not loaded.
        if (rowScope.Grants?.Of(info) is { WithholdsReads: true } answer)
        {
            info.Metadata.Rows!.Read(entity, (deniedReader ??= new()).Read(reader, info.Delayed.Length == 0 ? answer.DeniedSlots(info) : info.SkippedSlots(answer.DeniedSlots(info))));
            entity.SpoSetNotGranted(answer.Mask(info, entity));
            if (info.Delayed.Length != 0)
                entity.SpoSetDelayedUnloaded(info.DelayedBitsOf(entity));
        }
        else if (info.Delayed.Length != 0)
        {
            info.Metadata.Rows!.Read(entity, (deniedReader ??= new()).Read(reader, info.SkippedSlots(null)));
            entity.SpoSetDelayedUnloaded(info.DelayedBitsOf(entity));
        }
        else
        {
            info.Metadata.Rows!.Read(entity, reader);
        }
        entity.SpoEndLoading();
        if (!deferLoaded)
            AfterLoaded(info, entity, readOnly);
        return entity;
    }

    private DeniedSlotReader? deniedReader;

    // What follows a row once it is read: OnLoaded, then ObjectLoaded (never for a read-only object).
    private void AfterLoaded(EntityInfo info, SPOLiteObject entity, bool readOnly)
    {
        if (!readOnly && IsCopy(info, entity))
            return; // a copy of an ancestor's instance was not loaded here (D-82)
        var hook = HooksOf(info) & SpoHookMask.OnLoaded;
        if (hook != 0)
            RunLoadHook(entity, hook);
        if (!readOnly)
            RaiseObjectLoaded(entity);
    }

    // Whether any code runs after a row of this entity is read; when none does, the rows of a statement are not collected for it.
    private bool HasAfterLoaded(EntityInfo info, bool readOnly) =>
        (HooksOf(info) & SpoHookMask.OnLoaded) != 0 || (!readOnly && ObjectLoaded is not null);

    // A loaded instance joins this ObjectSpace. A read-only one joins none (D-118): it is marked before its row is applied, so the first
    // moment a setter could change it (OnLoaded) is already refused, and it has no owner to register a change with.
    private void Join(SPOLiteObject entity, int slotCount, bool readOnly)
    {
        if (!readOnly)
        {
            entity.SpoAttach(this, slotCount);
            return;
        }
        entity.SpoMarkReadOnly();
        entity.SpoSetSlotCount(slotCount);
    }

    // D-78: OnLoading runs while loading, before the row is read; OnLoaded after loading ended, so what it assigns is a tracked change.
    // The mask decides whether a hook runs; a class without these hooks pays one bit test per row. A hook that throws fails the load:
    // the instance leaves this ObjectSpace again, and the callers track it only after Materialize returned.
    private void RunLoadHook(SPOLiteObject entity, SpoHookMask hook, bool detachOnFailure = true)
    {
        if (hook == 0)
            return;
        var outer = hook == SpoHookMask.OnLoading ? BeginUserCode(UserCode.Loading, "OnLoading") : BeginUserCode(UserCode.Loaded, "OnLoaded");
        try
        {
            if (hook == SpoHookMask.OnLoading)
                entity.SpoOnLoading();
            else
                entity.SpoOnLoaded();
        }
        catch when (detachOnFailure)
        {
            // A new instance that failed to load leaves again; an object that is reloaded stays tracked.
            entity.SpoDetach();
            throw;
        }
        finally
        {
            EndUserCode(outer);
        }
    }

    private int SlotCountOf(EntityInfo info, SPOLiteObject entity)
    {
        if (TypedRowsOf(info) is not null)
            return info.SlotCount;
        var slots = info.Slots(entity);
        var max = -1;
        for (var i = 0; i < slots.Length; i++)
            if (slots[i] > max)
                max = slots[i];
        return max + 1;
    }

    /// <summary>The table bound for typed row access of an update or a delete, or null when the connection or the entity has none and boxed rows are used.</summary>
    /// <remarks>
    /// A class a query filter restricts for an update or a delete has none (card P1.F10.7): its keyed statement carries the restriction behind the key with the
    /// values of the scope, which the shared statement plans of the row tables do not hold, so those writes go the boxed way, which renders it. A filter that
    /// restricts reads only, or a withheld field, does not change the statement of a write: the changed columns are the same, and the write gate has refused a
    /// field the context may not write before any statement (card P1.F6.3c). An insert has no condition behind a key and uses <see cref="TypedRowsOf"/>.
    /// </remarks>
    private SpoRowTable? WriteRowsOf(EntityInfo info, SpoWriteOperation? exactWrite = null) =>
        // D-135: the values of a legacy marker are the commit's to give, which the boxed way does.
        rowConnection is not null && info.HasRowAccess && info.ProtectedFileNameColumn < 0 && !info.WritesRowByRow && !rowScope.RestrictsWrites(info, exactWrite) ? info.RowsFor(rowConnection) : null;

    /// <summary>The table bound for typed row access of a read or an insert (cards P1.F6.3b, P1.F6.3c), or null when the connection or the entity has none and boxed rows are used.</summary>
    /// <remarks>
    /// A class under a query filter or with a withheld field reads typed too: a list's filter is part of the query, a keyed read renders it behind the
    /// key, and a withheld column is selected as NULL and left unread (<see cref="Materialize(EntityInfo, ISpoRowReader, IdKey, int, bool, bool)"/>).
    /// An insert is never filtered by the database (the write gate asked the filters in memory before it), so it is typed for every such class, in batches too.
    /// </remarks>
    private SpoRowTable? TypedRowsOf(EntityInfo info) =>
        rowConnection is not null && info.HasRowAccess && info.ProtectedFileNameColumn < 0 ? info.RowsFor(rowConnection) : null;

    private Task<List<object?>> LoadEntitiesAsync(bool async, EntityInfo info, SpoQuery query, CancellationToken ct, LoadGroup? group = null) =>
        LoadEntitiesAsync<object?>(async, info, query, ct, group);

    /// <summary>
    /// Runs a query for whole entities and returns them tracked, like <see cref="Shape"/> without a projection: the tracked instance wins and
    /// pending deletes are left out. With typed row access each row's key is read first, so only a new instance reads the rest (D-107).
    /// With a group, every returned object joins it (D-83); the caller closes the group when its load ended.
    /// </summary>
    private async Task<List<T>> LoadEntitiesAsync<T>(bool async, EntityInfo info, SpoQuery query, CancellationToken ct, LoadGroup? group = null)
    {
        if (info.IsView)
            return await LoadViewsAsync<T>(async, info, query, ct);
        if (readOnlyRows is { } scope)
            return await LoadReadOnlyAsync<T>(async, info, query, scope, ct);
        var withCompany = NeedsRowCompanyForReadAudit(info) && query.Columns is null && query.Grouping is null;
        if (!withCompany && info.Levels is not null && query.Columns is null && query.Grouping is null && HierarchyRowsOf(info) is { } hierarchy)
            return await LoadHierarchyAsync<T>(async, info, hierarchy.Query, query, null, ct, group);
        if (withCompany || TypedRowsOf(info) is not { } rows || query.Columns is not null || query.Grouping is not null)
        {
            var scoped = withCompany ? rowScope.QueryWithCompany(query) : rowScope.Query(query);
            var found = async ? await connection.QueryAsync(scoped, ct) : connection.Query(scoped);
            await OpenRowsAsync(async, info, found, ct); // D-93, card P1.F16.4
            if (!withCompany)
                return Shape<T>(info, found, null, group);
            var kept = new List<IReadOnlyList<object?>>(found.Count);
            var shaped = Shape<T>(info, found, null, group, kept);
            for (var i = 0; i < shaped.Count; i++)
                if (shaped[i] is { } item && kept[i][^1] is Guid company)
                    CompaniesW.AddOrUpdate(item, company);
            return shaped;
        }

        var capacity = LoadCapacityOf(query);
        var results = new List<T>(capacity);
        var wasEmpty = map.Count == 0;
        var ensuredCapacity = false;
        var grown = query.Take is not null; // a Take already sized everything; without one, the 9th row reserves the default once
        // When map already holds entries before the read, newly added keys are recorded so a failed read leaves nothing new tracked.
        List<IdKey>? newKeys = null;
        var name = info.Identity;
        var slotCount = info.SlotCount;
        var keyKind = info.KeyKind;
        // The new instances, when code runs after their rows: it runs behind the reader, so it may read through this ObjectSpace.
        var fresh = HasAfterLoaded(info, readOnly: false) ? new List<SPOLiteObject>() : null;
        try
        {
            await rowConnection!.QueryAsync(async, rows, rowScope.Rows(query), reader =>
            {
                if (!grown && results.Count >= InitialLoadCapacity)
                {
                    grown = true;
                    results.Capacity = DefaultLoadCapacity;
                    MapW.EnsureCapacity(map.Count + DefaultLoadCapacity);
                    capacity = DefaultLoadCapacity;
                }
                // The key is read typed and stays a struct: no boxed value and no SpoKeyValue per row (card P1.F6.A11).
                var key = IdKey.Read(keyKind, reader);
                if (map.TryGetValue(new MapKey(name, key), out var existing))
                {
                    if (!existing.PendingDelete || cascadeRead) // the tracked instance wins, with its in-memory values
                    {
                        results.Add((T)(object)existing.Entity);
                        if (group is not null)
                            Regroup(existing, group);
                    }
                    else
                        (droppedForMark ??= []).Add(new(name, key));
                    return;
                }
                if (parent is not null && ChainHides(name, key))
                {
                    (droppedForMark ??= []).Add(new(name, key));
                    return;
                }
                if (!ensuredCapacity)
                {
                    ensuredCapacity = true;
                    MapW.EnsureCapacity(map.Count + capacity);
                }
                var entity = Materialize(info, reader, key, slotCount, deferLoaded: true);
                var loaded = NewLoaded(info, entity, key);
                MapW[new MapKey(name, key)] = loaded;
                if (group is not null)
                    Regroup(loaded, group);
                if (!wasEmpty)
                    (newKeys ??= new List<IdKey>(capacity)).Add(key);
                fresh?.Add(entity);
                results.Add((T)(object)entity);
            }, ct);
            if (fresh is not null)
                foreach (var entity in fresh)
                    AfterLoaded(info, entity, readOnly: false);
        }
        catch
        {
            group?.Drop(); // its new objects are not tracked: the list batches nothing
            if (wasEmpty)
            {
                foreach (var tracked in map.Values)
                    tracked.Entity.SpoDetach();
                map.Clear();
            }
            else if (newKeys is not null)
            {
                foreach (var key in newKeys)
                    if (map.Remove(new MapKey(name, key), out var tracked))
                        tracked.Entity.SpoDetach();
            }
            throw;
        }
        return results;
    }

    // The tracked objects pending delete that a read of info can return, which it drops after the read: of the class itself or, for a class of a
    // hierarchy, of any class below it (card P1.F2b.10), since a query over a base class returns its derived objects too.
    private int PendingDeletesOf(EntityInfo info)
    {
        var classes = info.Levels is null ? null : model.ClassesOf(info);
        var count = 0;
        foreach (var tracked in map.Values)
            if (tracked.PendingDelete && (tracked.Info == info || (classes is not null && classes.Contains(tracked.Info))))
                count++;
        return parent is null ? count : count + ChainPendingDeletesOf(info);
    }

    /// <summary>The typed read of a hierarchy class (card P1.F2b.6b), or null when its rows are read boxed.</summary>
    /// <remarks>
    /// Query filters keep the boxed way, as outside a hierarchy; so do field grants that withhold a field of any class a statement of the
    /// class can return (card P1.F2b.10: one statement returns rows of several classes, whose withheld columns differ). So does a model with
    /// a class of a hierarchy the generated row code does not cover (hand-written metadata).
    /// </remarks>
    private (SpoRowTable Query, SpoRowTable Keyed)? HierarchyRowsOf(EntityInfo info) =>
        rowConnection is not null && info.HasHierarchyRows && info.ProtectedFileNameColumn < 0 && model.HasHierarchyRows && !rowScope.Filters(info)
        && (rowScope.Grants is not { } grants || !model.ClassesOf(info).Any(grants.Withholds))
            ? info.HierarchyRowsFor(rowConnection) : null;

    // Card P1.F2b.6b: points the reader at the row as an object of the class its type column names, and checks the columns of that class
    // whose property cannot take the NULL a nullable column holds (as ConcreteRow does on the boxed way). The type decides, never which
    // columns hold values.
    private EntityInfo Dispatch(EntityInfo asked, ISpoRowReader row, SlotMapReader reader)
    {
        var position = asked.TypePosition;
        if ((row.IsNull(position) ? null : model.ClassOfType(row.GetGuid(position))) is not { } concrete)
        {
            var key = asked.Metadata.Rows!.ReadKey(reader.Read(row, model.SlotsOf(asked, asked).Positions), out _); // Safe: HasHierarchyRows
            throw new SpoObjectSpaceException(SpoObjectSpaceException.UnknownStoredType, CoreMessages.ObjectSpaceUnknownStoredType(asked.Levels![0].Table.Name),
                new SpoKeyValue(key)) { EntityName = asked.Metadata.ClrName };
        }
        var slots = model.SlotsOf(asked, concrete);
        foreach (var (at, table, column) in slots.Required)
            if (row.IsNull(at))
                throw Data.SpoValueException.NullInNotNull(table, column);
        reader.Read(row, slots.Positions);
        return concrete;
    }

    /// <summary>
    /// The typed twin of <see cref="Shape{T}"/> and <see cref="ShapeReadOnly{T}"/> for a class of a hierarchy (card P1.F2b.6b): each row's
    /// type column names its class, whose generated code reads the key and, for a new instance only, its own slots from the select list.
    /// With <paramref name="readOnlyScope"/> every row becomes a read-only object of that scope; otherwise the identity map is used by root.
    /// </summary>
    private async Task<List<T>> LoadHierarchyAsync<T>(bool async, EntityInfo info, SpoRowTable rows, SpoQuery query,
        Dictionary<(string Entity, SpoKeyValue Key), SPOLiteObject>? readOnlyScope, CancellationToken ct, LoadGroup? group)
    {
        var capacity = LoadCapacityOf(query);
        var results = new List<T>(capacity);
        var grown = query.Take is not null;
        var name = info.Identity;
        var readOnly = readOnlyScope is not null;
        var reader = new SlotMapReader();
        // Every new instance: the code after its row is its own class's, and a failed read leaves none of them tracked.
        var fresh = new List<(EntityInfo Info, SPOLiteObject Entity, IdKey Key)>();
        try
        {
            await rowConnection!.QueryAsync(async, rows, rowScope.Rows(query), row =>
            {
                if (!grown && results.Count >= InitialLoadCapacity)
                {
                    grown = true;
                    results.Capacity = DefaultLoadCapacity;
                    if (!readOnly)
                        MapW.EnsureCapacity(map.Count + DefaultLoadCapacity);
                }
                var concrete = Dispatch(info, row, reader);
                var key = IdKey.Read(concrete.KeyKind, reader); // HasHierarchyRows implies generated row code
                if (readOnlyScope is not null)
                {
                    var scopeKey = (name, key.ToKeyValue());
                    if (!readOnlyScope.TryGetValue(scopeKey, out var shared))
                    {
                        readOnlyScope[scopeKey] = shared = Materialize(concrete, reader, key, concrete.SlotCount, readOnly: true, deferLoaded: true);
                        fresh.Add((concrete, shared, key));
                    }
                    results.Add((T)(object)shared);
                    return;
                }
                if (map.TryGetValue(new MapKey(name, key), out var existing))
                {
                    if (!existing.PendingDelete || cascadeRead) // the tracked instance wins, with its in-memory values
                    {
                        results.Add((T)(object)existing.Entity);
                        if (group is not null)
                            Regroup(existing, group);
                    }
                    else
                        (droppedForMark ??= []).Add(new(name, key));
                    return;
                }
                if (parent is not null && ChainHides(name, key))
                {
                    (droppedForMark ??= []).Add(new(name, key));
                    return;
                }
                if (fresh.Count == 0)
                    MapW.EnsureCapacity(map.Count + capacity);
                var entity = Materialize(concrete, reader, key, concrete.SlotCount, deferLoaded: true);
                var loaded = NewLoaded(concrete, entity, key);
                MapW[new MapKey(name, key)] = loaded;
                if (group is not null)
                    Regroup(loaded, group);
                fresh.Add((concrete, entity, key));
                results.Add((T)(object)entity);
            }, ct);
            foreach (var (concrete, entity, _) in fresh)
                AfterLoaded(concrete, entity, readOnly);
        }
        catch when (!readOnly)
        {
            group?.Drop(); // its new objects are not tracked: the list batches nothing
            foreach (var (_, entity, key) in fresh)
                if (map.TryGetValue(new MapKey(name, key), out var tracked) && ReferenceEquals(tracked.Entity, entity))
                {
                    map.Remove(new MapKey(name, key));
                    entity.SpoDetach();
                }
            throw;
        }
        return results;
    }

    // Card P1.F2b.6b: the typed read by key of a hierarchy class, with its type condition; null when there is no row of the class or it is
    // soft-deleted. The row's type column names the class the object is created as.
    private async ValueTask<SPOLiteObject?> ReadHierarchyByKeyAsync(bool async, EntityInfo info, SpoRowTable rows, SpoKeyValue key, CancellationToken ct, bool exactClass = false)
    {
        var reader = new SlotMapReader();
        var scoped = rowScope.Key(info.Table, key);
        // Card P1.F5e.5: with a delayed column in the hierarchy the statement selects it as NULL, from the keyed table of the scope (the same columns).
        var keyed = info.ReadDelayedColumnNames is null ? null : rowScope.KeyedTable(info.Table);
        var (entity, concrete) = await rowConnection!.ReadRowAsync(async, rows, scoped, (Space: this, Info: info, Reader: reader, Exact: exactClass),
            static (state, row) =>
            {
                var of = state.Space.Dispatch(state.Info, row, state.Reader);
                if (state.Exact && !ReferenceEquals(state.Info, of))
                    return ((SPOLiteObject?)null, (EntityInfo?)null);
                return (state.Space.MaterializeKeyed(of, state.Reader), of);
            }, ct, CachedReadByKey(info, rows, scoped, keyed), keyed);
        return entity is null ? null : TrackLoaded(concrete!, entity, key); // Safe: set together with entity
    }

    // Set while a read-only query runs (P1.F5.1d): the rows it has read so far, by entity and key. Within one query (its includes too) a
    // row has one instance; the identity map is neither read nor written. Calls do not nest here: a load hook may not call its ObjectSpace.
    private Dictionary<(string Entity, SpoKeyValue Key), SPOLiteObject>? readOnlyRows;

    /// <summary>The read-only twin of <see cref="LoadEntitiesAsync{T}"/>: every row becomes a read-only object that belongs to no ObjectSpace.</summary>
    /// <remarks>Nothing tracked is looked at, so there is nothing to undo when the read fails: the instances are simply dropped.</remarks>
    private async Task<List<T>> LoadReadOnlyAsync<T>(bool async, EntityInfo info, SpoQuery query,
        Dictionary<(string Entity, SpoKeyValue Key), SPOLiteObject> scope, CancellationToken ct)
    {
        var name = info.Identity;
        var withCompany = NeedsRowCompanyForReadAudit(info) && query.Columns is null && query.Grouping is null;
        if (!withCompany && info.Levels is not null && query.Columns is null && query.Grouping is null && HierarchyRowsOf(info) is { } hierarchy)
            return await LoadHierarchyAsync<T>(async, info, hierarchy.Query, query, scope, ct, null);
        if (withCompany || TypedRowsOf(info) is not { } rows || query.Columns is not null || query.Grouping is not null)
        {
            var scoped = withCompany ? rowScope.QueryWithCompany(query) : rowScope.Query(query);
            var found = async ? await connection.QueryAsync(scoped, ct) : connection.Query(scoped);
            await OpenRowsAsync(async, info, found, ct); // D-93, card P1.F16.4
            if (!withCompany)
                return ShapeReadOnly<T>(info, found, scope);
            var kept = new List<IReadOnlyList<object?>>(found.Count);
            var shaped = ShapeReadOnly<T>(info, found, scope, kept);
            for (var i = 0; i < shaped.Count; i++)
                if (shaped[i] is { } item && kept[i][^1] is Guid company)
                    CompaniesW.AddOrUpdate(item, company);
            return shaped;
        }

        var results = new List<T>(LoadCapacityOf(query));
        var grown = query.Take is not null;
        var slotCount = info.SlotCount;
        var keyKind = info.KeyKind;
        var fresh = HasAfterLoaded(info, readOnly: true) ? new List<SPOLiteObject>() : null;
        await rowConnection!.QueryAsync(async, rows, rowScope.Rows(query), reader =>
        {
            if (!grown && results.Count >= InitialLoadCapacity)
            {
                grown = true;
                results.Capacity = DefaultLoadCapacity;
            }
            var key = IdKey.Read(keyKind, reader);
            var scopeKey = (name, key.ToKeyValue());
            if (!scope.TryGetValue(scopeKey, out var entity))
            {
                scope[scopeKey] = entity = Materialize(info, reader, key, slotCount, readOnly: true, deferLoaded: true);
                fresh?.Add(entity);
            }
            results.Add((T)(object)entity);
        }, ct);
        if (fresh is not null)
            foreach (var entity in fresh)
                AfterLoaded(info, entity, readOnly: true);
        return results;
    }

    // Boxed rows of a read-only query: one read-only object per row, the same instance for the same key within the query.
    private List<T> ShapeReadOnly<T>(EntityInfo info, IReadOnlyList<IReadOnlyList<object?>> boxed,
        Dictionary<(string Entity, SpoKeyValue Key), SPOLiteObject> scope, List<IReadOnlyList<object?>>? kept = null)
    {
        var name = info.Identity;
        var list = new List<T>(boxed.Count);
        var created = HasAfterLoaded(info, readOnly: true) || info.Levels is not null ? new List<SPOLiteObject>() : null;
        foreach (var read in boxed)
        {
            var (rowInfo, row) = read is RemoteBoxedRow remoteRow ? (remoteRow.Info, read) : info.Levels is null ? (info, read) : model.ConcreteRow(info, read, rowScope.Grants);
            var id = rowInfo.KeyOf(row);
            if (!scope.TryGetValue((name, id), out var entity))
            {
                scope[(name, id)] = entity = Materialize(rowInfo, row, readOnly: true, deferLoaded: true);
                created?.Add(entity);
            }
            list.Add((T)(object)entity);
            kept?.Add(read);
        }
        if (created is not null)
            foreach (var entity in created)
                AfterLoaded(info.Levels is null ? info : InfoFor(entity.GetType()), entity, readOnly: true); // a hierarchy row's own class's hooks
        return list;
    }

    public SpoCommitResult CommitChanges() => SaveCoreAsync(false, default).GetAwaiter().GetResult();

    public Task<SpoCommitResult> CommitChangesAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return SaveCoreAsync(true, cancellationToken);
    }

    public void Dispose()
    {
        if (disposed)
            return;
        System.Diagnostics.Debug.Assert(SharedEmptiesAreEmpty, "A write reached the shared empty identity map or new-object list.");
        // Never nested: a hook's Dispose is refused (D-123).
        var nested = Enter(CallKind.Commit, "Dispose", allowDiscarded: true);
        try
        {
            Close();
            if (parent is null && !LeaveConnectionOpen) // a child borrowed its root's connection
                opened?.Dispose();
        }
        finally
        {
            if (disposed)
            {
                if (parent is null && opened is { } ended)
                    model.ForgetKeysOf(ended);
                opener?.Release();
                SpoMetrics.ObjectSpaceClosed(model.Provider.Name, model.DataLayerName);
            }
            Leave(nested);
        }
    }

    // P1.F5.1: the connection closes through its own async path (Npgsql returns the connection to its pool without blocking). Changes that
    // were not committed are discarded, as by Dispose.
    public async ValueTask DisposeAsync()
    {
        if (disposed)
            return;
        var nested = Enter(CallKind.Commit, "Dispose", allowDiscarded: true);
        try
        {
            Close();
            if (opened is not null && parent is null && !LeaveConnectionOpen)
                await opened.DisposeAsync();
        }
        finally
        {
            if (disposed)
            {
                if (parent is null && opened is { } ended)
                    model.ForgetKeysOf(ended);
                opener?.Release();
                SpoMetrics.ObjectSpaceClosed(model.Provider.Name, model.DataLayerName);
            }
            Leave(nested);
        }
    }

    private ValueTask<T?> GetCoreAsync<T>(bool async, SpoKeyValue key, CancellationToken ct, EntityInfo? handleInfo = null) where T : class =>
        CanRetryRead ? GetRetryingAsync<T>(async, key, ct, handleInfo) : GetCoreOnceAsync<T>(async, key, ct, handleInfo);

    private ValueTask<T?> GetRetryingAsync<T>(bool async, SpoKeyValue key, CancellationToken ct, EntityInfo? handleInfo) where T : class =>
        new(RetryReadAsync(async, "get", ct, () => GetCoreOnceAsync<T>(async, key, ct, handleInfo).AsTask()));

    private async ValueTask<T?> GetCoreOnceAsync<T>(bool async, SpoKeyValue key, CancellationToken ct, EntityInfo? handleInfo) where T : class
    {
        ArgumentNullException.ThrowIfNull(key);
        var nested = Enter(CallKind.Read, "GetObjectByKey");
        try
        {
            ct = await BeginReadCallAsync(nested, ct, async, handleInfo is null ? "GetObjectByKeyAsync" : "GetObjectByHandleAsync").ConfigureAwait(false);
            if (handleInfo is not null || SourceFor(typeof(T)) is null)
                await EnsureOpenAsync(async, ct);
            var info = handleInfo ?? InfoFor(typeof(T));
            if (!info.Fits(key))
                throw new ArgumentException(CoreMessages.ObjectSpaceKeyMismatch(info.Metadata.ClrName), nameof(key));
            CheckReadGranted(info); // D-178 (1): before the identity map and any statement
            if (info.IsView)
                return await ReadViewByKeyAsync<T>(async, info, key, ct);
            // D-135: 0 is the unset value of a generated key, never a row to find.
            if (info.Metadata.KeyGeneratedByDatabase && IsUnsetKey(key.ValueAt(0)))
                return null;
            // D-84, card P1.F2b.5: a tracked object of another class of the hierarchy under this key is "not found" for this class.
            if (map.TryGetValue((info.Identity, key), out var existing))
            {
                if (existing.PendingDelete || (handleInfo is not null && !ReferenceEquals(info, existing.Info)))
                    return null;
                if (handleInfo is null)
                    return existing.Entity as T;
                // A tracked row may have been included while deleted or may no longer pass the read filter.
                if (!await HandleRowIsVisibleAsync(async, info, key, existing, ct))
                    return null;
                if (model.AuditReadTable is not null && Audit.AuditEntryBuilder.KeyTextOf(info, existing.Entity) is { } existingKeyText)
                    await RecordSingleRowReadAuditAsync(async, info, "get-by-key", existingKeyText, KnownRowCompany(info, existing.Entity), ct);
                return existing.Entity as T;
            }
            // A lookup by handle uses the stored-row path. A normal lookup may be served by an ancestor's identity map.
            var copied = model.AuditReadTable is not null && handleInfo is null && CanCopyFromAncestor(info, key);
            var read = await ReadByKeyAsync(async, info, key, ct, storedHandleRead: handleInfo is not null);
            if (!copied && read is not null && model.AuditReadTable is not null && Audit.AuditEntryBuilder.KeyTextOf(info, read) is { } readKeyText)
                await RecordSingleRowReadAuditAsync(async, info, "get-by-key", readKeyText, KnownRowCompany(info, read), ct);
            // D-180: a tracked object was filled when it was loaded; the one read now is filled here.
            if (read is not null && Fills(info))
                await FillAtLoadAsync(async, [read], ct);
            return read as T;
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

    public T GetObject<T>(T obj) where T : SPOLiteObject => GetObjectCoreAsync(false, obj, default).GetAwaiter().GetResult();

    public Task<T> GetObjectAsync<T>(T obj, CancellationToken cancellationToken = default) where T : SPOLiteObject
    {
        ArgumentNullException.ThrowIfNull(obj);
        cancellationToken.ThrowIfCancellationRequested();
        return GetObjectCoreAsync(true, obj, cancellationToken);
    }

    /// <summary>The object of this ObjectSpace for the row of <paramref name="obj"/> (P1.F5.1d, D-118).</summary>
    /// <remarks>
    /// An object this ObjectSpace tracks is returned as it is. For a read-only object, an object of another ObjectSpace or one that
    /// left its ObjectSpace, the row is found by key: the identity map first, then the database. A row that is gone or soft-deleted
    /// is "row missing" (SPO1021). An object that was never saved has no row: SPO1090.
    /// </remarks>
    private async Task<T> GetObjectCoreAsync<T>(bool async, T obj, CancellationToken ct) where T : SPOLiteObject
    {
        ArgumentNullException.ThrowIfNull(obj);
        var nested = Enter(CallKind.Read, "GetObject");
        try
        {
            ct = await BeginReadCallAsync(nested, ct, async, "GetObjectAsync").ConfigureAwait(false);
            await EnsureOpenAsync(async, ct);
            var info = InfoFor(obj.GetType());
            var name = info.Metadata.ClrName;
            CheckReadGranted(info); // D-178 (1): before the identity map and any statement
            // D-135: a key-pending object of this ObjectSpace is returned as it is; one of another ObjectSpace has no row (SPO1090 below).
            if ((IsKeyPending(obj) || deferredCloneKeys?.ContainsKey(obj) == true) && TryRecord(info, obj, out _))
                return obj;
            var hasKey = info.TryKeyOf(obj, out var key);
            // An object that is new in an ancestor of this nested ObjectSpace has a copy here, although it has no row (D-82).
            var above = hasKey && !obj.SpoIsCommitted && IsHeldAbove(info, key!, obj);
            if (hasKey && map.TryGetValue((info.Identity, key!), out var tracked))
            {
                if (ReferenceEquals(tracked.Entity, obj) || obj.SpoIsCommitted || above)
                    return (T)tracked.Entity;
            }
            // Never loaded and never committed: made with new, or still new in its own ObjectSpace. There is no row to find.
            if (!hasKey || (!obj.SpoIsCommitted && !above))
                throw new SpoObjectSpaceException(SpoObjectSpaceException.NotSaved, CoreMessages.ObjectSpaceNotSaved(name));
            // Asked before the read, which tracks the copy it makes.
            var copied = CanCopyFromAncestor(info, key!);
            var read = await ReadByKeyAsync(async, info, key!, ct)
                ?? throw new SpoObjectSpaceException(SpoObjectSpaceException.RowMissing, CoreMessages.ObjectSpaceRowMissing(name), key);
            // A row read from the database is a read by key like GetObjectByKey's; a copy of an ancestor's object, or a non-persistent object,
            // read nothing.
            if (!copied && !info.IsNonPersistent && AuditsReads(info) && Audit.AuditEntryBuilder.KeyTextOf(info, read) is { } readKeyText)
                await RecordReadAuditAsync(async, info, "get-by-key", null, 1, [readKeyText], ct);
            if (Fills(info))
                await FillAtLoadAsync(async, [read], ct); // D-180
            return (T)read;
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

    // The cached select-by-key statement of the typed path (card P1.F6b.2, D-118 (2)): the text depends on the entity and the shape of the
    // scope only, never on a value, so a hit renders no SQL. In verify mode a hit is also rendered cold and compared.
    private StatementCacheEntry? CachedReadByKey(EntityInfo info, SpoRowTable rows, SpoKeyValue scoped, SchemaTable? keyed = null)
    {
        if (model.StatementCache is not { } cache || rowConnection?.RowBindingIdentity is ExistingColumnMap { NeedsCustomStatements: true })
            return null;
        // Card P1.F6.3b: a keyed read behind a query filter renders it cold each time. The shape key lifts the filter's constants, but the cached
        // entry binds only the key's values, so another scope's constants would be missing; the read is typed all the same.
        if (rowScope.FiltersReads(info))
        {
            cache.NoteUncacheable();
            return null;
        }
        if (model.GetByKeyShape(info, rowScope) is not { } shape)
        {
            cache.NoteUncacheable();
            return null;
        }
        var entry = cache.GetOrAdd(StatementPartition.Statements, shape, (Rows: rowConnection!, Table: rows, Key: scoped, Keyed: keyed),
            static state => state.Rows.RenderReadByKey(state.Table, state.Key, state.Keyed), out var found);
        openedTrace?.NoteCache(found); // card P1.F6.11
        return entry;
    }

    // Card P1.F6.3: the keyed table of a typed write statement of a company-owned class, the stored table with the active companies behind the key
    // (the same copy the boxed way sends, without the query filter, which a system write does not apply); null for any other class. The read by key
    // asks the row scope for its table itself (card P1.F6.3b).
    private SchemaTable? KeyedRows(EntityInfo info) => info.CompanySlot >= 0 ? rowScope.KeyedTable(info.Table, null) : null;

    // Reads one row by key past the identity map and tracks the new instance; null when there is no row or it is soft-deleted.
    private async ValueTask<SPOLiteObject?> ReadByKeyAsync(bool async, EntityInfo info, SpoKeyValue key, CancellationToken ct, bool storedHandleRead = false)
    {
        SPOLiteObject? entity;
        CheckLink();
        // A non-persistent ObjectSpace without a link holds only what was created in it (card P1.F5b.5).
        if (inMemorySpace && parent is null && SourceOf(info) is null)
            return null;
        // A child asks its ancestors first: what one holds is copied, with no statement; what one marked for delete is not there (D-82).
        if (parent is not null)
        {
            if (ChainHides(info.Identity, key))
                return null;
            if (!storedHandleRead && CopyFromChain(info, key, includeNew: true, out var from) is { } copied)
                return TrackLoaded(info, copied, key, from);
        }
        // Card P1.F5b.4: nothing of a non-persistent class is stored; only an object some ObjectSpace of the chain holds can be found, or one
        // its registered source gives (card P1.F5b.11).
        if (info.IsNonPersistent)
            return SourceOf(info) is { } source ? await SourceFindAsync(async, info, source, key, ct) : null;
        TraceAs(SpoTraceOperation.Get, info);
        if (remote is not null)
            return await ReadByKeyRemoteAsync(async, info, key, ct, exactClass: storedHandleRead);
        var withCompany = NeedsRowCompanyForReadAudit(info);
        if (!withCompany && info.Levels is not null && HierarchyRowsOf(info) is { } hierarchy)
            return await ReadHierarchyByKeyAsync(async, info, hierarchy.Keyed, key, ct, exactClass: storedHandleRead);
        if (!withCompany && TypedRowsOf(info) is { } rows)
        {
            var scoped = rowScope.Key(info.Table, key);
            // The statement carries the query filter behind the key and selects the withheld columns as NULL: the keyed table of the scope, which
            // has the shared binding's columns (card P1.F6.3b). Without either it is the shared table itself.
            SchemaTable? keyed = rowScope.KeyedTable(info.Table);
            if (ReferenceEquals(keyed, rows.Table))
                keyed = null;
            entity = await rowConnection!.ReadRowAsync(async, rows, scoped, (Space: this, Info: info),
                static (state, reader) => state.Space.MaterializeKeyed(state.Info, reader),
                ct, CachedReadByKey(info, rows, scoped, keyed), keyed);
            if (entity is null)
                return null;
        }
        else
        {
            model.StatementCache?.NoteUncacheable(); // boxed rows: a filter, a withheld field or a connection without typed rows (card P1.F6b.2)
            IReadOnlyList<object?>? read;
            Guid? loadedCompany = null;
            if (withCompany)
                (read, loadedCompany) = async ? await rowScope.ReadRowWithCompanyAsync(connection, info.Table, key, ct) : rowScope.ReadRowWithCompany(connection, info.Table, key);
            else
                read = async ? await rowScope.ReadRowAsync(connection, info.Table, key, ct) : rowScope.ReadRow(connection, info.Table, key);
            await OpenRowAsync(async, info, read, ct); // D-93, card P1.F16.4
            // D-84, card P1.F2b.5: the row's type column names the class the object is created as.
            var (concrete, row) = Concrete(info, read);
            if (storedHandleRead && !ReferenceEquals(info, concrete))
                return null;
            info = concrete;
            // Only an entity that keeps soft delete has the flag; without it a row is found whenever it exists (D-50, D-52).
            if (row is null || (info.HasSoftDelete && row[info.IsDeletedColumn] is true))
                return null;
            entity = Materialize(info, row, deferLoaded: true);
            if (loadedCompany is { } company)
                CompaniesW.AddOrUpdate(entity, company);
        }

        return TrackLoaded(info, entity, key);
    }

    // D-107: the actual row key and soft-delete flag are read before constructing an entity. Keep the key typed, just as in list materialization.
    private SPOLiteObject? MaterializeKeyed(EntityInfo info, ISpoRowReader reader)
    {
        var deleteSlot = info.HasSoftDelete ? info.RowSlot(info.IsDeletedColumn) : -1;
        var isDeleted = deleteSlot >= 0 && reader.IsPresent(deleteSlot) && reader.GetBoolean(deleteSlot);
        var key = IdKey.Read(info.KeyKind, reader);
        return isDeleted ? null : Materialize(info, reader, key, info.SlotCount, deferLoaded: true);
    }

    // D-84, card P1.F2b.5: the class and the view row of a row a hierarchy class's read returned (its root table's row); null stays null.
    private (EntityInfo Info, IReadOnlyList<object?>? Row) Concrete(EntityInfo info, IReadOnlyList<object?>? row) =>
        row is null || info.Levels is null ? (info, row) : model.ConcreteRow(info, row, rowScope.Grants);

    // The same for a tracked object, whose class is fixed: a row of another class is not its row (null, as a row that is gone).
    private IReadOnlyList<object?>? RowOf(EntityInfo info, IReadOnlyList<object?>? row)
    {
        if (row is null || info.Levels is null)
            return row;
        var (concrete, values) = model.ConcreteRow(info, row, rowScope.Grants);
        return ReferenceEquals(concrete, info) ? values : null;
    }

    // Behind the reader, and tracked first, so that OnLoaded and ObjectLoaded may read through this ObjectSpace (D-83). A hook
    // that throws fails the load: the instance leaves again and nothing stays tracked.
    private SPOLiteObject TrackLoaded(EntityInfo info, SPOLiteObject entity, SpoKeyValue key, Tracked? copiedFrom = null)
    {
        var loaded = NewLoaded(info, entity, key, copiedFrom);
        MapW[(info.Identity, key)] = loaded;
        try
        {
            AfterLoaded(info, entity, readOnly: false);
        }
        catch
        {
            if (map.TryGetValue((info.Identity, key), out var current) && ReferenceEquals(current, loaded))
                map.Remove((info.Identity, key));
            entity.SpoDetach();
            throw;
        }
        return entity;
    }

    [Flags]
    private enum StampedColumns : byte
    {
        None = 0,
        ModifiedAt = 1 << 0,
        IsDeleted = 1 << 1,
        DeletedAt = 1 << 2,
        ModifiedBy = 1 << 3,
        DeletedBy = 1 << 4,
        ModifiedById = 1 << 5,
        DeletedById = 1 << 6,
    }

    private readonly struct SystemFieldRestore(SPOLiteObject entity)
    {
        public SPOLiteObject Entity => entity;

        private readonly DateTime createdAt = entity.SystemCreatedAt;
        private readonly DateTime modifiedAt = entity.SystemModifiedAt;
        private readonly bool isDeleted = entity.SystemIsDeleted;
        private readonly DateTime? deletedAt = entity.SystemDeletedAt;
        private readonly string? createdBy = entity.SystemCreatedBy;
        private readonly string? modifiedBy = entity.SystemModifiedBy;
        private readonly string? deletedBy = entity.SystemDeletedBy;
        private readonly Guid? createdById = entity.SpoHasSystemFields ? entity.SystemCreatedById : null;
        private readonly Guid? modifiedById = entity.SpoHasSystemFields ? entity.SystemModifiedById : null;
        private readonly Guid? deletedById = entity.SpoHasSystemFields ? entity.SystemDeletedById : null;

        public void Restore()
        {
            entity.SystemCreatedAt = createdAt;
            entity.SystemModifiedAt = modifiedAt;
            entity.SystemIsDeleted = isDeleted;
            entity.SystemDeletedAt = deletedAt;
            entity.SystemCreatedBy = createdBy;
            entity.SystemModifiedBy = modifiedBy;
            entity.SystemDeletedBy = deletedBy;
            entity.SystemCreatedById = createdById;
            entity.SystemModifiedById = modifiedById;
            entity.SystemDeletedById = deletedById;
        }
    }

    private Action<ISpoRowWriter>? insertWriter;
    private Action<ISpoRowWriter>? updateWriter;
    private EntityInfo? writeInfo;
    private SPOLiteObject? writeEntity;
    private StampedColumns writeMoved;
    private long? writeExpectedVersion;

    private async Task<SpoCommitResult> SaveCoreAsync(bool async, CancellationToken ct)
    {
        if (inMemorySpace)
            return await CommitInMemoryAsync(async, ct); // a non-persistent ObjectSpace keeps everything in memory (card P1.F5b.5)
        if (parent is not null)
            return await CommitNestedAsync(async, ct); // a child merges into its parent and writes nothing (D-82)
        var nested = Enter(CallKind.Commit, "CommitChanges");
        if (rowScope.AllTenants)
        {
            Leave(nested);
            throw SpoObjectSpaceException.AllTenantsReadOnlyError();
        }
        List<SystemFieldRestore>? restore = null;
        List<DatabaseRead>? databaseReads = null;
        List<(SPOLiteObject Entity, string Property)>? restoredReads = null; // read-back values put back after a failure, announced behind Leave
        List<AssignedNumber>? numbers = null; // the sequential numbers this commit set, to take them off again when it fails (D-87)
        var committed = false;
        var uncertain = false;
        var phase = SpoCommitPhase.Preparing;
        var result = SpoCommitResult.Empty;
        LastCommitWasCancelled = false;
        // Card P1.F23.1: no clock is read and nothing is built unless the model's trace is listening.
        var traceSink = model.Trace is { IsActive: true } active ? active : null;
        var traceStarted = traceSink is null && !SpoMetrics.CommitDuration.Enabled && !SpoMetrics.CommitObjects.Enabled ? 0 : Stopwatch.GetTimestamp();
        var retries = 0; // card P1.F23.6: the attempts this commit tried again after a transient error
        long retryStarted = 0;
        try
        {
            ct = await BeginCommitCallAsync(nested, ct, async, "CommitChangesAsync").ConfigureAwait(false);
            if (model.TransientRetry is not null)
                retryStarted = model.TimeProvider.GetTimestamp(); // the per-call timeout covers all attempts together
            await EnsureOpenAsync(async, ct);
            // Fail closed before anything is written: a saved Id never changes, and a new object's changed Id re-keys the map (D-110).
            ApplyKeyRules();

            // Phase 1 (D-83): what a deleted, purged or restored owner owns goes the same way, so it is part of the pending set.
            await CascadeAsync(async, ct);

            // Phase 1 (D-79): the pending set is fixed and Committing sees it, also when it is empty. A handler may have set a new
            // object's Id, so the key rules run once more behind it.
            if (Committing is not null)
            {
                RaiseCommitting();
                ApplyKeyRules();
                await CascadeAsync(async, ct); // for what a handler deleted
            }

            stagedSecurityEvents = null;
            // D-78, phase 2: the saving hooks run before the transaction exists. A hook may have set a new object's Id while the
            // ObjectSpace was busy, where the setter does not re-key, so the key rules run once more behind the hooks.
            phase = SpoCommitPhase.Saving;
            if (await RunSavingPassesAsync(async, ct))
                ApplyKeyRules();
            if (readAuditState?.Owed is not null)
                await PayOwedReadAuditAsync(async, ct).ConfigureAwait(false);
            // A hook of the last pass may have cancelled: seen here, before a transaction exists.
            Checkpoint(ct);

            // D-123: the objects that get OnSavingServer are known before the transaction starts, and so is an override the commit cannot call.
            var serverTargets = ServerHookTargets(async);
            // D-124: the same for the hooks behind the commit, while refusing still writes nothing.
            if (!async)
                RefuseAsyncOnlyAfterCommitHooks();
            // D-83: a row that goes for good must not be referred to by an object that stays; asked in memory first.
            GuardReferencedInMemory();
            // D-130: a text longer than its declared length fails here, before a transaction exists and a statement runs.
            CheckDeclaredLengths();
            // And a text that is not valid Unicode, here too in front of a remote send, which would replace the character.
            CheckUnicodeText();
            // D-135: what a key-pending object cannot take part in yet, before any statement.
            CheckKeyPending();
            // D-84: a required property of a derived class stored in a nullable parent-table column, also before any statement.
            if (model.HasHierarchy)
                CheckRequiredInNullable();
            // D-87: a sequential number the application set or changed, or a changed series field of an assigned number. A client model has no
            // counters, but its objects hold the numbers the server assigned, so the rules hold in memory there too (card P1.F26.24b).
            if (model.SequenceCounters is not null || remote is not null)
                CheckSequentialRules(null);

            var now = model.UtcNow();
            var pending = new List<(Tracked Tracked, long? Version, SpoChangeOperation Operation)>(added.Count); // the version each saved row has after the commit
            // Set when an insert of a soft-delete entity hits a unique violation on its key: after the rollback one probe tells
            // whether a soft-deleted row holds that key (D-110). Nothing is read before an insert, so a normal save runs no extra statement.
            var probe = new InsertProbe();
            List<LinkChangeSet.Change>? writtenLinks = null; // the link changes of many-to-many associations this commit wrote (D-83)
            HashSet<Tracked>? hidden = null; // remote: saved objects that now fail the caller's read filter and leave this ObjectSpace

            // A commit with nothing to write opens no transaction and runs no statement: not when nothing was pending, and not when
            // Committing excluded everything there was (D-79, D-80). It returns the shared empty result.
            phase = SpoCommitPhase.Server;
            if (remote is not null)
            {
                // Card P1.F26.5: the server stamps, numbers, locks, runs its hooks and the write gate; this side sends what it tracked.
                if (HasWork())
                {
                    RefuseSystemFieldChanges();
                    phase = SpoCommitPhase.Writing;
                    try
                    {
                        (writtenLinks, hidden) = await CommitRemoteAsync(async, pending, ct);
                    }
                    catch (SpoCommitUncertainException)
                    {
                        uncertain = true; // the answer is lost: nothing in memory can be trusted any more (D-29)
                        throw;
                    }
                    result = BuildResult(pending, writtenLinks, false);
                }
            }
            else if (HasWork() || Core.Audit.AuditCustomEntries.HasPending(this))
            for (;;) // card P1.F23.6: an attempt that certainly committed nothing runs again from here, with the same pending set
            try
            {
                await DropMovedContentAsync(async); // of the attempt before
                if (retries > 0)
                    await EnsureOpenAsync(async, ct); // a new connection; an open that fails transiently is one more attempt
                if (readAuditState?.Owed is not null)
                    await PayOwedReadAuditAsync(async, ct).ConfigureAwait(false);
                // D-90, card P1.F5d.5a: "stage out", behind the saving passes and in front of the transaction.
                if (StagedFiles is not null)
                {
                    await WriteStagedFilesAsync(async, ct);
                }
                // D-86: inside a block the commit writes into the block's transaction, behind a savepoint of its own, so a failure
                // undoes this commit's statements only and the block stays usable.
                var running = block;
                var kept = false;
                var auditCommitted = false;
                var keyMark = running?.Keys?.Count ?? 0; // the keys made after this point go with the savepoint if it is undone (card P1.F16.4)
                SpoSavepoint savepoint = default;
                ISpoTransaction transaction;
                if (running is null)
                    transaction = await BeginOwnAsync(async, new SpoTransactionStart(model.LockWait), ct);
                else
                {
                    transaction = running.Transaction;
                    savepoint = await OpenSavepointAsync(async, running, ct);
                }
                try
                {
                    if (model.AuditReadTable is not null)
                        (readAuditState ??= new ReadAuditState()).CommitTransaction = transaction;
                    // D-80: the baseline of the server changes; from here on every real slot write of the commit's objects is recorded.
                    BeginServerCapture();
                    // The server phase (D-123): inside the transaction, in front of the first statement. A server
                    // hook may have set its own new object's Id, so the key rules run once more; nothing is written yet.
                    // D-86: the rows of the objects whose server hook asks for a lock, before any server hook runs.
                    if (serverTargets is not null && model.HasServerHookLocks)
                        await LockForServerHooksAsync(async, serverTargets, ct);
                    // D-87: the sequential numbers, behind the row locks and in front of the server hooks, so a server hook can
                    // read the number and a hook that refuses rolls the counter back with the transaction.
                    if (model.SequenceCounters is not null)
                        await AssignNumbersAsync(async, transaction, numbers = [], ct);
                    if (serverTargets is not null)
                    {
                        await RunServerHooksAsync(async, serverTargets, ct);
                        ApplyKeyRules();
                        CheckUnicodeText(); // a server hook may have set a text; nothing is written yet
                        // A server hook reads the number; it does not change it, or the series it was taken for.
                        if (model.SequenceCounters is not null)
                            CheckSequentialRules(numbers);
                        Checkpoint(ct);
                    }

                    if (readAuditState?.Owed is not null)
                        await PayOwedReadAuditAsync(async, ct).ConfigureAwait(false);
                    // Behind every hook and before the first statement: the system fields only a save sets (D-110).
                    RefuseSystemFieldChanges();
                    if (serverTargets is not null)
                        CheckKeyPending();
                    // D-90, card P1.F5d.1b: the owners of the files, checked and stamped before anything is written.
                    var fileOwners = await StampFileOwnersAsync(async, ct);
                    // D-88, D-78: the write gate and the built-in write rules, behind OnSavingServer and before the first statement.
                    await CheckWritesAsync(async, transaction, ct);
                    // D-93, card P1.F16.4: protected values are encrypted in front of the first statement, which also makes the subject check before it.
                    await SealProtectedAsync(async, transaction, ct);
                    // Card P1.F5d.11: so is the content of new files of encrypted file properties, written to a store outside the database here.
                    await SealFileContentAsync(async, transaction, ct);
                    await SealRenamedFilesAsync(async, ct);
                    phase = SpoCommitPhase.Writing;

                    // Targets before the rows that refer to them; a row without a relation keeps its place (D-63).
                    var orderedAdded = OrderedInserts(excluded is null && model.NonPersistentEntities.Count == 0 ? added : added.FindAll(static t => !t.SkipsDatabase), out var firstInCycle);
                    // D-83: in a cycle of references, an optional reference to a row that is inserted later is left empty by the
                    // insert and set by one UPDATE behind the inserts.
                    HashSet<Tracked>? notInserted = null;
                    List<(Tracked Tracked, int Column, object Value)>? deferred = null;
                    if (firstInCycle < orderedAdded.Count)
                    {
                        notInserted = [];
                        for (var a = firstInCycle; a < orderedAdded.Count; a++)
                            notInserted.Add(orderedAdded[a]);
                    }
                    // Card P1.F6.9: consecutive new rows of one stored table are sent in multi-row statements; a row of a cycle, or any
                    // row without typed row access, is written alone as before.
                    var batching = notInserted is null && rowConnection is not null && BatchSize > 1;
                    List<Tracked>? run = null;
                    EntityInfo? runInfo = null;
                    for (var a = 0; a < orderedAdded.Count; a++)
                    {
                        var tracked = orderedAdded[a];
                        var (entity, info) = (tracked.Entity, tracked.Info);
                        // System writes (D-106): they never set a change bit or raise an event, so a commit never dirties its own object.
                        if (entity.SpoHasSystemFields)
                        {
                            (restore ??= new List<SystemFieldRestore>(orderedAdded.Count)).Add(new SystemFieldRestore(entity));
                            if (info.HasAuditTimes)
                            {
                                var (created, modified) = (entity.SystemCreatedAt, entity.SystemModifiedAt);
                                // AUD-01: with the model's opt-in a supplied non-default time is kept; a default is stamped, as before.
                                if (!info.KeepsSuppliedAuditTimes || created == default)
                                    entity.SystemCreatedAt = now;
                                if (!info.KeepsSuppliedAuditTimes || modified == default)
                                    entity.SystemModifiedAt = now;
                            }
                            var (createdBy, modifiedBy) = (entity.SystemCreatedBy, entity.SystemModifiedBy);
                            // Like the times, a supplied "by" is kept only with the model's opt-in; no user means NULL.
                            if (info.CreatedByColumn >= 0 && !(info.KeepsSuppliedAuditTimes && createdBy is not null))
                                entity.SystemCreatedBy = Context.UserId;
                            if (info.ModifiedByColumn >= 0 && !(info.KeepsSuppliedAuditTimes && modifiedBy is not null))
                                entity.SystemModifiedBy = Context.UserId;
                            StampActorIdsOnInsert(info, entity, createdBy, modifiedBy);
                        }

                        CheckByLengths(info, entity);
                        // D-135: a generated key is read back row by row, and a legacy column is written the boxed way: neither is batched.
                        if (batching && !info.Metadata.KeyGeneratedByDatabase && !info.WritesRowByRow && (ReferenceEquals(runInfo, info) || TypedRowsOf(info) is not null || LevelsBatchable(info)))
                        {
                            if (run is not null && !ReferenceEquals(runInfo, info))
                            {
                                await InsertRunAsync(async, transaction, runInfo!, run, pending, probe, ct);
                                run = null;
                            }
                            (run ??= []).Add(tracked);
                            runInfo = info;
                            continue;
                        }
                        if (run is not null)
                        {
                            await InsertRunAsync(async, transaction, runInfo!, run, pending, probe, ct);
                            run = null;
                            runInfo = null;
                        }
                        if (batching)
                            SpoMetrics.NoteBatchFallback(model.Provider.Name, model.DataLayerName, info.Metadata.ClrName, Diagnostics.SpoTraceOperation.Insert);
                        Checkpoint(ct); // a statement boundary (D-81)
                        var emptied = notInserted is null && !info.Metadata.KeyGeneratedByDatabase ? null : ReferencesToLaterRows(tracked, notInserted);
                        try
                        {
                            TraceAs(SpoTraceOperation.Insert, info);
                            if (emptied is null)
                                await InsertRowAsync(async, transaction, info, entity, ct);
                            else
                                await InsertRowBoxedAsync(async, transaction, info, entity, ct, emptied);
                            if (info.DatabaseColumns.Length > 0)
                                await ReadDatabaseValuesAsync(async, info, tracked, inserted: true, databaseReads ??= [], ct);
                        }
                        catch (Exception ex) when (MapViolation(ex, info) is { } violation)
                        {
                            // A generated key was never a deleted row's to hold, and a pending one has nothing to look for.
                            if (info.HasSoftDelete && !info.Metadata.KeyGeneratedByDatabase && violation is SpoUniqueViolationException unique && IsKeyViolation(info, unique))
                                probe.Set(info, [tracked.Key], unique);
                            throw violation;
                        }
                        pending.Add((tracked, info.HasVersion ? info.FirstVersion : null, SpoChangeOperation.Added));
                        notInserted?.Remove(tracked);
                        if (emptied is not null)
                            foreach (var (column, value) in emptied)
                                (deferred ??= []).Add((tracked, column, value));
                    }
                    if (run is not null)
                        await InsertRunAsync(async, transaction, runInfo!, run, pending, probe, ct);

                    // The references the inserts left empty: a system write, so no version step and no modified stamp (D-83).
                    if (deferred is not null)
                    {
                        foreach (var (tracked, column, value) in deferred)
                        {
                            Checkpoint(ct); // a statement boundary (D-81)
                            var info = tracked.Info;
                            int affected;
                            try
                            {
                                TraceAs(SpoTraceOperation.Update, info);
                                // D-84: the reference's column is in one table of a hierarchy class's chain.
                                var (stored, name) = info.StoredColumn(column);
                                // D-135: a target whose key the database gave is held as the object; its Id exists now.
                                SpoColumnValue[] change = [new(name, value is SPOLiteObject held ? IdOf(InfoFor(held.GetType()), held) : value)];
                                affected = async
                                    ? await rowScope.UpdateAsync(connection, transaction, stored, tracked.Key, change, null, null, ct, operation: null)
                                    : rowScope.Update(connection, transaction, stored, tracked.Key, change, null, null, operation: null);
                            }
                            catch (Exception ex) when (MapViolation(ex, info) is { } violation)
                            {
                                throw violation;
                            }
                            if (affected == 0)
                                throw new SpoObjectSpaceException(
                                    SpoObjectSpaceException.RowMissing, CoreMessages.ObjectSpaceRowMissing(info.Metadata.ClrName), tracked.Key);
                            if (info.DatabaseColumns.Length > 0)
                                await ReadDatabaseValuesAsync(async, info, tracked, inserted: false, databaseReads ??= [], ct);
                        }
                    }

                    // Updates (a soft delete is one) before real deletes, so a child can be moved off a parent that is deleted in the same save;
                    // targets before their referrers when writing, referrers before their target when deleting.
                    List<Tracked>? writes = null;
                    List<Tracked>? removals = null;
                    foreach (var tracked in PendingSnapshot())
                    {
                        if (tracked.IsNew || tracked.SkipsDatabase)
                            continue;
                        if (tracked.PendingDelete && (!tracked.Info.HasSoftDelete || tracked.Purge))
                            (removals ??= []).Add(tracked);
                        else if (tracked.PendingDelete || tracked.PendingRestore || tracked.Entity.SpoHasChanges)
                            (writes ??= []).Add(tracked);
                    }
                    // The counts are known now: one growth to the final size instead of a doubling for every few rows (card P1.F6.A15b).
                    pending.EnsureCapacity(pending.Count + (writes?.Count ?? 0) + (removals?.Count ?? 0));

                    List<int>? columns = null;
                    // Card P1.F6.10: consecutive updates of one shape are sent as a batch of single-row statements, one row count each.
                    var batchesWrites = BatchesWrites;
                    WriteRun? writeRun = null;
                    if (writes is not null)
                    {
                        var orderedWrites = Ordered(writes, targetsFirst: true);
                        for (var w = 0; w < orderedWrites.Count; w++)
                        {
                            var tracked = orderedWrites[w];
                            var (entity, info) = (tracked.Entity, tracked.Info);
                            // The change bits decide (D-106): an object no setter changed since load or the last commit writes nothing.
                            if (!tracked.PendingDelete && !tracked.PendingRestore && !entity.SpoHasChanges)
                                continue;
                            // The version the row must still have is the one this entity was loaded or last saved with (D-31); none without versioning.
                            long? expectedVersion = info.HasVersion ? (long)info.OriginalValue(entity, info.VersionColumn)! : null;
                            string? versionColumn = info.HasVersion ? info.Table.Columns[info.VersionColumn].Name : null;

                            // The system columns this save stamps are written when their value moved; the others only by their change bit.
                            var moved = StampedColumns.None;
                            if (entity.SpoHasSystemFields)
                            {
                                (restore ??= new List<SystemFieldRestore>(orderedWrites.Count)).Add(new SystemFieldRestore(entity));
                                var (modified, isDeleted, deletedAt) = (entity.SystemModifiedAt, entity.SystemIsDeleted, entity.SystemDeletedAt);
                                var (modifiedBy, deletedBy) = (entity.SystemModifiedBy, entity.SystemDeletedBy);
                                var softDeleting = tracked.PendingDelete && info.HasSoftDelete;

                                // Compared as the exact comparers of D-45 do: a DateTime by ticks and kind, text ordinally.
                                if (info.HasAuditTimes && !KeepsSupplied(info, entity, info.ModifiedColumn, modified != default))
                                {
                                    if (!SameInstant(modified, now))
                                        moved |= StampedColumns.ModifiedAt;
                                    entity.SystemModifiedAt = now;
                                }
                                if (softDeleting)
                                {
                                    if (!isDeleted)
                                        moved |= StampedColumns.IsDeleted;
                                    if (info.DeletedAtColumn >= 0 && !(deletedAt is { } at && SameInstant(at, now)))
                                        moved |= StampedColumns.DeletedAt;
                                    // D-135: a legacy marker stores no time, and the property says what the row says.
                                    (entity.SystemIsDeleted, entity.SystemDeletedAt) = (true, info.DeletedAtColumn >= 0 ? now : null);
                                }
                                else if (tracked.PendingRestore && info.HasSoftDelete)
                                {
                                    // Restore (P1.F5.6): the deleted columns are cleared; the modified stamp above and the version below make it a normal update.
                                    if (isDeleted)
                                        moved |= StampedColumns.IsDeleted;
                                    if (info.DeletedAtColumn >= 0 && deletedAt is not null)
                                        moved |= StampedColumns.DeletedAt;
                                    if (info.DeletedByColumn >= 0 && deletedBy is not null)
                                        moved |= StampedColumns.DeletedBy;
                                    (entity.SystemIsDeleted, entity.SystemDeletedAt, entity.SystemDeletedBy) = (false, null, null);
                                }
                                moved |= StampActorIdsOnUpdate(info, entity, modifiedBy, deletedBy, softDeleting, tracked.PendingRestore && info.HasSoftDelete);
                                if (info.ModifiedByColumn >= 0 && !KeepsSupplied(info, entity, info.ModifiedByColumn, modifiedBy is not null))
                                {
                                    if (!string.Equals(modifiedBy, Context.UserId, StringComparison.Ordinal))
                                        moved |= StampedColumns.ModifiedBy;
                                    entity.SystemModifiedBy = Context.UserId;
                                }
                                if (softDeleting && info.DeletedByColumn >= 0 && !(info.KeepsSuppliedAuditTimes && deletedBy is not null))
                                {
                                    if (!string.Equals(deletedBy, Context.UserId, StringComparison.Ordinal))
                                        moved |= StampedColumns.DeletedBy;
                                    entity.SystemDeletedBy = Context.UserId;
                                }
                            }

                            CheckByLengths(info, entity);
                            // D-183 (2), card P1.F5b.9: an update of only [SpoNotVersioned] properties names no version. Decided from the change bits,
                            // so a value a hook set in this commit counts as any other.
                            var unversioned = IsNotVersionedUpdate(tracked);
                            // The columns to set, in schema order: the version, the changed columns and the stamped columns whose value moved.
                            var columnCount = info.Table.Columns.Count;
                            if (columns is null)
                                columns = new List<int>(columnCount);
                            else
                                columns.Clear();
                            for (var i = 0; i < columnCount; i++)
                            {
                                if (info.IsKeyColumn(i) || info.Table.Columns[i].IsDatabaseFilled)
                                    continue;
                                if (i == info.VersionColumn || info.IsChanged(entity, i) || IsStamped(info, moved, i) || IsSealed(entity, i))
                                    columns.Add(i);
                                // A protected value that is sealed again without a change bit is not a [SpoNotVersioned] write.
                                if (unversioned && IsSealed(entity, i) && !info.IsChanged(entity, i))
                                    unversioned = false;
                            }
                            if (unversioned)
                            {
                                columns.Remove(info.VersionColumn);
                                (expectedVersion, versionColumn) = (null, null);
                            }

                            var referenceCheck = expectedVersion is null ? SubjectReferenceCheck(tracked) : null;
                            if (referenceCheck is null && batchesWrites && info.Levels is null && info.CompanySlot < 0 && columns.Count > 0
                                && WriteRowsOf(info, tracked.PendingRestore ? SpoWriteOperation.Restore : null) is { } batchRows)
                            {
                                var kind = KindOf(tracked);
                                if (writeRun is not null && !writeRun.Takes(info, columns, kind))
                                {
                                    await FlushUpdateRunAsync(async, transaction, writeRun, pending, ct);
                                    writeRun = null;
                                }
                                (writeRun ??= new WriteRun(info, batchRows, versionColumn, [.. columns], kind)).Items.Add((tracked, expectedVersion, moved));
                                continue;
                            }
                            if (writeRun is not null)
                            {
                                await FlushUpdateRunAsync(async, transaction, writeRun, pending, ct);
                                writeRun = null;
                            }

                            if (batchesWrites)
                                SpoMetrics.NoteBatchFallback(model.Provider.Name, model.DataLayerName, info.Metadata.ClrName,
                                    tracked.PendingDelete ? Diagnostics.SpoTraceOperation.Delete : Diagnostics.SpoTraceOperation.Update);
                            int affected;
                            Checkpoint(ct); // a statement boundary (D-81)
                            try
                            {
                                // A pending delete on this path is a soft delete: the operation is a delete, the statement an UPDATE.
                                TraceAs(tracked.PendingDelete ? SpoTraceOperation.Delete : SpoTraceOperation.Update, info);
                                affected = await UpdateRowAsync(async, transaction, info, tracked, columns, moved, versionColumn, expectedVersion, ct, referenceCheck);
                            }
                            catch (Exception ex) when (MapViolation(ex, info) is { } violation)
                            {
                                throw violation;
                            }
                            if (affected != 0 && info.DatabaseColumns.Length > 0)
                                await ReadDatabaseValuesAsync(async, info, tracked, inserted: false, databaseReads ??= [], ct);
                            if (affected == 0)
                                throw info.HasVersion || referenceCheck is not null
                                    ? new SpoConcurrencyException(info.Metadata.ClrName, tracked.Key, entity)
                                    : new SpoObjectSpaceException(
                                        SpoObjectSpaceException.RowMissing, CoreMessages.ObjectSpaceRowMissing(info.Metadata.ClrName), tracked.Key);
                            pending.Add((tracked, info.HasVersion ? expectedVersion + 1 : null,
                                tracked.PendingDelete ? SpoChangeOperation.Deleted : tracked.PendingRestore ? SpoChangeOperation.Restored : SpoChangeOperation.Updated));
                        }
                        if (writeRun is not null)
                            await FlushUpdateRunAsync(async, transaction, writeRun, pending, ct);
                    }

                    // D-83: the link rows, now that every end has its row and before any end's row goes.
                    List<Core.Audit.AuditWriter.LinkItem>? auditedLinks = null;
                    if (linkChanges is not null || (removals is not null && model.Links.Count > 0))
                    {
                        if (model.AuditTable is not null)
                            auditedLinks = [];
                        writtenLinks = await WriteLinksAsync(async, transaction, removals, auditedLinks, ct);
                    }

                    if (removals is not null)
                    {
                        var orderedRemovals = Ordered(removals, targetsFirst: false);
                        WriteRun? deleteRun = null;
                        for (var r = 0; r < orderedRemovals.Count; r++)
                        {
                            var tracked = orderedRemovals[r];
                            var (entity, info) = (tracked.Entity, tracked.Info);
                            long? expectedVersion = info.HasVersion ? (long)info.OriginalValue(entity, info.VersionColumn)! : null;
                            string? versionColumn = info.HasVersion ? info.Table.Columns[info.VersionColumn].Name : null;

                            // Card P1.F6.10: a row nothing refers to goes in a batch of single-row DELETEs with the rows before it; a row that is guarded
                            // (its guard asks the database, which must still see the earlier deletes) and a hierarchy row go alone.
                            if (batchesWrites && info.Levels is null && info.CompanySlot < 0 && model.ReferrersOf(info) is not { Count: > 0 } && WriteRowsOf(info, tracked.Purge ? SpoWriteOperation.Purge : null) is { } deleteRows)
                            {
                                if (deleteRun is not null && !deleteRun.Takes(info, null, 3))
                                {
                                    await FlushDeleteRunAsync(async, transaction, deleteRun, pending, ct);
                                    deleteRun = null;
                                }
                                (deleteRun ??= new WriteRun(info, deleteRows, versionColumn, null, 3)).Items.Add((tracked, expectedVersion, StampedColumns.None));
                                continue;
                            }
                            if (deleteRun is not null)
                            {
                                await FlushDeleteRunAsync(async, transaction, deleteRun, pending, ct);
                                deleteRun = null;
                            }
                            // D-83: a row that goes for good must not be referred to; one statement asks every association that refers to its class.
                            if (model.ReferrersOf(info) is { Count: > 0 } referring)
                                await GuardReferencedRowAsync(async, tracked, referring, ct);

                            if (batchesWrites)
                                SpoMetrics.NoteBatchFallback(model.Provider.Name, model.DataLayerName, info.Metadata.ClrName, Diagnostics.SpoTraceOperation.Delete);
                            Checkpoint(ct); // a statement boundary (D-81)
                            await DeleteOneAsync(async, transaction, info, tracked, versionColumn, expectedVersion, ct);
                            pending.Add((tracked, null, tracked.Purge ? SpoChangeOperation.Purged : SpoChangeOperation.Deleted));
                        }
                        if (deleteRun is not null)
                            await FlushDeleteRunAsync(async, transaction, deleteRun, pending, ct);
                    }

                    if (fileOwners is not null)
                        await SetLaterFileOwnersAsync(async, transaction, fileOwners, ct);
                    // D-90, card P1.F5d.4: content kept in the database goes in with the rows, and goes out with a row that goes for good.
                    await WriteDatabaseContentAsync(async, transaction, ct);
                    await ClaimUploadsAsync(async, transaction, ct); // card P1.F5d.10: once, with the rows that use them
                    if (removals is not null && model.FileContents.Count > 0)
                        foreach (var removed in removals)
                            if (removed.Entity is Frelis.SPO.Abstractions.Files.SpoFileBase)
                                await DeleteDatabaseContentAsync(async, transaction, removed, ct);

                    // D-93, card P1.F16.8: re-seal downstream personal-data values whose 2- or 3-hop subject path passes through a changed reference.
                    if (writes is not null)
                    {
                        await ResealDownstreamAsync(async, transaction, writes, ct);
                        await MoveFilesAsync(async, transaction, writes, ct);
                    }

                    // The last point where cancellation is observed; once the commit has started it runs to its end (D-29).
                    Checkpoint(ct);
                    // One transaction id per save: the typed security events written below share it with the change entries above.
                    var saveTransactionId = stagedSecurityEvents is not null && model.AuditTable is not null ? SpoGuid.NewVersion7(model.TimeProvider) : (Guid?)null;
                    List<(SPOLiteObject Entity, Core.Audit.AuditReconstructor.PendingRevert Revert)>? writtenReverts = null;
                    // D-92, cards P1.F15.3/4/6/15: write audit entries (objects, values, many-to-many links, custom entries) in the save's transaction before COMMIT.
                    if (model.AuditTable is not null && (pending.Count > 0 || auditedLinks is { Count: > 0 } || Core.Audit.AuditCustomEntries.HasPending(this)))
                        writtenReverts = await WriteAuditChangesAsync(async, transaction, pending, auditedLinks, running is not null, saveTransactionId, ct);
                    // The typed security events of the changes just written go in the same transaction: a failed write fails the save and
                    // rolls the change back with it, and a rolled-back block leaves no event.
                    if (stagedSecurityEvents is not null)
                        await WriteStagedSecurityEventsAsync(async, transaction, pending, saveTransactionId, ct);
                    // Card P1.F26.6: a server apply builds its answer and runs its pre-commit callback here, inside the transaction.
                    if (serverApply is not null && running is null)
                        await BeforeServerApplyCommitAsync(async, pending, transaction, ct);
                    // D-80: the result is built once, now that the statements are done; the return value, the Committed event and the
                    // errors behind this point all carry this instance.
                    result = BuildResult(pending, writtenLinks, running is not null);
                    if (readAuditState?.Owed is not null)
                        await PayOwedReadAuditAsync(async, ct).ConfigureAwait(false);
                    if (running is not null)
                    {
                        // The block's own commit decides; what this commit wrote is on record for an uncertain outcome (D-29).
                        await ReleaseSavepointAsync(async, running, savepoint);
                        if (writtenReverts is not null)
                        {
                            Core.Audit.AuditReconstructor.ConsumeWrittenReverts(writtenReverts);
                            (running.Top.WrittenReverts ??= []).AddRange(writtenReverts);
                        }
                        Core.Audit.AuditCustomEntries.ClearEntries(this);
                        kept = true;
                    }
                    else
                    try
                    {
                        if (async) await transaction.CommitAsync(CancellationToken.None);
                        else transaction.Commit();
                        auditCommitted = true;
                        if (writtenReverts is not null)
                            Core.Audit.AuditReconstructor.ConsumeWrittenReverts(writtenReverts);
                        PublishCommitKeys(); // the keys the commit made exist now (card P1.F16.4)
                        Core.Audit.AuditCustomEntries.Clear(this);
                    }
                    catch (Exception ex)
                    {
                        if (KnownCommitFailure(ex, checkBeforeSend: model.TransientRetry is not null) is { } known)
                        {
                            if (known is SpoConstraintViolationException { Entity: null, Table: not null } violation)
                            {
                                var match = pending.FirstOrDefault(p => Stores(p.Tracked.Info, violation.Table)).Tracked?.Info.Metadata.ClrName;
                                if (match is not null)
                                    known = violation.With(match);
                            }
                            throw known;
                        }

                        // The commit may or may not have reached the database; nothing in memory can be trusted any more. The ObjectSpace
                        // is discarded behind CommitFailed, which still may read it. The change set is built once, here (D-79).
                        uncertain = true;
                        if (model.SecurityChangeSinks.Count > 0)
                        {
                            List<Exception>? ignored = null;
                            TellSecurityChange(pending, writtenLinks, null, ref ignored);
                        }
                        var summary = new SpoChangeSummary[pending.Count];
                        for (var i = 0; i < pending.Count; i++)
                            summary[i] = new SpoChangeSummary(pending[i].Tracked.Info.Metadata.ClrName, pending[i].Tracked.Key, pending[i].Operation);
                        throw new SpoCommitUncertainException(summary, result, ex);
                    }
                }
                catch (Exception failure) when (running is not null && !kept)
                {
                    var reported = LockError(failure) ?? failure;
                    // Only this commit's statements are undone; the block's transaction stays usable (D-86).
                    await UndoSavepointAsync(async, running, savepoint, reported);
                    running.Keys?.Truncate(keyMark);
                    if (!ReferenceEquals(reported, failure))
                        throw reported;
                    throw;
                }
                finally
                {
                    if (running is null)
                        FinishReadAuditTransaction(transaction, auditCommitted);
                    EndCommitReadAuditTransaction();
                    if (rare is not null)
                    {
                        rare.SubjectPaths = null;
                        rare.SubjectReferenceChecks = null;
                    }
                    ReleaseSealedContent(); // card P1.F5d.11
                    // Without a commit, disposing rolls the transaction back. After a failed commit the driver may fail again; the
                    // uncertain-commit exception is the one that matters.
                    if (running is null)
                        EndCommitKeys();
                    if (running is null)
                    try
                    {
                        if (async) await transaction.DisposeAsync();
                        else transaction.Dispose();
                    }
                    catch when (uncertain)
                    {
                    }
                }
                break;
            }
            // Not inside a block whose transaction can no longer be used: nothing can be read there, and the violation is what matters.
            catch (SpoUniqueViolationException violation) when (probe.Info is not null && ReferenceEquals(probe.Violation, violation) && block?.Failure is null)
            {
                // The transaction is rolled back by now (PostgreSQL cannot read inside an aborted one), so the probe runs on its own.
                if (await HeldByDeletedRowAsync(async, probe.Info, probe.Keys!, ct) is { } held)
                    throw new SpoObjectSpaceException(
                        SpoObjectSpaceException.IdHeldByDeletedRow, CoreMessages.ObjectSpaceIdHeldByDeletedRow(probe.Info.Metadata.ClrName), held, violation);
                throw;
            }
            catch (SpoObjectSpaceException denied) when (denied.NumberAdministrationEntity is not null)
            {
                await RecordNumberDenialAsync(async, denied).ConfigureAwait(false);
                throw;
            }
            catch (SpoAccessDeniedException denied) when (model.AuditTable is not null)
            {
                // D-92, card P1.F15.5: transaction has already rolled back (or is queued on the enclosing block); record Denied without values.
                await RecordDeniedAsync(async, denied).ConfigureAwait(false);
                throw;
            }
            // Outside a block the failure is still the provider's own exception here; it is mapped on its way out of the call.
            catch (Exception failure) when (model.AuditTable is not null && IsLockTimeout(failure))
            {
                // D-92, card P1.F15.5: record LockTimeout outside the rolled-back transaction (or defer to block end).
                if (FindFirstSecurityAuditedPendingEntity() is { } lockedTarget)
                    await RecordSecurityAuditAsync(async, Frelis.SPO.Abstractions.Audit.SpoAuditKind.LockTimeout, lockedTarget.Metadata, null, SpoLockTimeoutException.ErrorCode, lockedTarget.Company).ConfigureAwait(false);
                throw;
            }
            catch (Exception attemptFailure) when (RetryableCommitFailure(attemptFailure, uncertain, ct) is { } transient)
            {
                // Card P1.F23.6: nothing was committed. A retry that does not fit (used up, or past the per-call timeout) fails as today.
                var delay = model.TransientRetry!.DelayFor(retries + 1); // Safe: the filter let it through only with a policy.
                if (!model.TransientRetry.CanRetry(retries, delay, RetryTimeLeft(retryStarted)))
                    throw;
                retries++;
                UndoCommitAttempt(restore, numbers, databaseReads, ref restoredReads);
                (restore, numbers, databaseReads, writtenLinks, result, phase) = (null, null, null, null, SpoCommitResult.Empty, SpoCommitPhase.Server);
                pending.Clear();
                await BeginNextCommitAttemptAsync(async, transient, retries, delay, traceSink, ct);
            }

            // Only after the commit: the saved values become the baseline, change bits and old values are cleared and the Id is fixed
            // (D-106, D-110). No user code runs here; a failed, cancelled or conflicting save never gets here, so it keeps them all (D-30, D-81).
            // Inside a transaction block nothing is committed yet: the objects are written, and accepted when the block commits (D-86).
            List<Tracked>? left = null;
            List<SPOLiteObject>? hiddenKeyed = null;
            // Card P1.F5d.5a: read before the removed objects leave the ObjectSpace. Inside a block nothing is committed yet: the block
            // keeps the list and deletes behind its own commit (card P1.F5d.8).
            var removedContent = model.FileStorage is not null ? WithMovedContent(RemovedContent(pending)) : null;
            if (block is not null && removedContent is not null)
            {
                (block.RemovedContent ??= []).AddRange(removedContent);
                removedContent = null;
            }
            if (block is { } writing)
            {
                NoteWritten(writing, pending, restore, writtenLinks, numbers, databaseReads);
                NoteServerCreated(pending);
            }
            else
            for (var i = 0; i < pending.Count; i++)
            {
                var (tracked, version, _) = pending[i];
                if (version is { } saved)
                    tracked.Entity.SystemVersion = saved; // a system write: the commit never dirties its own object (D-106)
                tracked.Entity.SpoAcceptChanges();
                tracked.IsNew = false;
                ReleaseStaged(tracked.Entity); // stored and committed (card P1.F5d.3)
                tracked.PendingRestore = false;
                if (tracked.PendingDelete || hidden?.Contains(tracked) == true)
                {
                    if (model.Links.Count > 0)
                        (left ??= []).Add(tracked);
                    Queue(CollectionNote.Left, tracked); // a committed delete takes the child out of its owner's loaded collection (D-83)
                    Ungroup(tracked);
                    if (hidden?.Contains(tracked) == true && pendingKeys?.ContainsKey(tracked.Entity) == true)
                        (hiddenKeyed ??= []).Add(tracked.Entity);
                    pendingKeys?.Remove(tracked.Entity); // a read-denied generated key was never sent to this client
                    map.Remove((tracked.Info.Identity, tracked.Key)); // a later GetObjectByKey reads the row and finds it hidden or gone
                    tracked.Entity.SpoDetach();
                }
            }
            if (hiddenKeyed is not null)
                ForgetHiddenReferences(hiddenKeyed);
            // Card P1.F5b.4: the objects of non-persistent classes took part in the saving passes and write nothing; they are accepted here,
            // also inside a transaction block, where there is nothing of them to roll back.
            var inMemory = AcceptNonPersistent();
            // An excluded new object stays new and pending; so does a generated-key insert a remote server left unchanged (its hooks excluded it).
            if (excluded is null && remote is null)
                addedObjects?.Clear();
            else
                added.RemoveAll(static t => !t.IsNew);
            retiredKeys.Clear();
            PruneMovedReferences();
            cascaded = null;
            ReleasedFiles = null;
            PruneCandidates();
            if (block is null && (linkChanges is not null || left is not null))
                AfterLinksCommitted(writtenLinks, left);

            // Phase 5 (D-78, D-124): the commit stands, so nothing below may undo what a failed save undoes.
            committed = true;
            stagedSecurityEvents = null; // written with the save, inside its transaction
            // D-135, card P1.CR.2: the values the database filled are announced now that the commit has accepted its changes.
            // Outside a block they follow the server changes, which are captured from the objects' values first (a handler's change is
            // pending, never part of this commit's entry); inside one nothing is told yet, so they run now and their failures wait.
            // The block keeps the failures: they are reported once the block has committed, never while it can still roll back.
            if (block is not null)
                RaiseReadBackEvents(databaseReads, ref block.AfterCommitFailures);
            if (block is null)
                ClearAuditTexts(); // before the code behind the commit, which may give the next commit its own
            if (removedContent is not null)
                await DeleteRemovedContentAsync(async, KeepForApplication(removedContent));
            // Inside a transaction block nothing is committed yet: the hooks and events behind a commit run once, when the block has
            // committed, and never when it has not (D-86, D-124).
            if (block is null)
                FinishCommitTelemetry(pending, traceStarted);
            if (traceSink is not null && block is null)
                TraceCommitted(traceSink, pending, traceStarted);
            if (block is null)
                await RunAfterCommitHooksAsync(async, pending, writtenLinks, result, inMemory, databaseReads);
            else
            {
                if (inMemory is not null)
                {
                    var before = block.AfterCommitFailures?.Count ?? 0;
                    block.AfterCommitFailures = await RunInMemoryAfterCommitHooksAsync(async, inMemory, block.AfterCommitFailures);
                    for (var i = before; i < (block.AfterCommitFailures?.Count ?? 0); i++)
                        (block.InMemoryFailures ??= []).Add(i);
                }
            }
        }
        catch (Exception raw) when (!committed)
        {
            // D-86: a lock error of the provider is reported and thrown as the typed one.
            var failure = LockError(raw) ?? raw;
            if (block is null)
                EndServerCapture(); // inside a block the capture lives on until the block ends (D-80)
            // Only the cancellation of this call counts as one; any other OperationCanceledException is a failure (D-81).
            LastCommitWasCancelled = IsCancellation(failure);
            if (restore is not null)
                for (var i = restore.Count - 1; i >= 0; i--)
                    restore[i].Restore();
            afterCommitNotes = null; // nothing was committed: there is nothing to announce
            collectionNotes = null;
            // D-135: so did the generated keys. After an uncertain commit nothing in memory is used again, and they stay.
            if (!uncertain)
                RestoreGeneratedKeys();
            if (!uncertain && databaseReads is not null)
                RestoreDatabaseReads(databaseReads, ref restoredReads);
            // D-87: the counter went back with the transaction, so the numbers leave the objects as well.
            if (numbers is { Count: > 0 })
                RestoreNumbers(numbers);
            // CommitCancelled or CommitFailed, never both; with the uncertain commit the handlers run before the ObjectSpace is discarded.
            RaiseCommitOutcome(failure, LastCommitWasCancelled, phase);
            if (!LastCommitWasCancelled)
            {
                FailOperationSpan(failure);
                if (failure is SpoConcurrencyException conflict)
                    SpoMetrics.NoteConcurrencyConflict(model.Provider.Name, model.DataLayerName, conflict.Entity);
            }
            if (traceSink is not null && !LastCommitWasCancelled)
                traceSink.Commit(SpoTraceEvent.CommitFailed, new SpoTraceCommit(0, 0, 0, 0, 0, Stopwatch.GetElapsedTime(traceStarted), phase, SpoErrorCode.Of(failure), failure.GetType()));
            // If this failure also ends the block, the block does not report it a second time.
            if (block is { } inBlock)
                inBlock.Reported = failure;
            if (uncertain)
                discarded = true;
            else
                await DropMovedContentAsync(async).ConfigureAwait(false);
            if (!uncertain && block is null && serverApply is not null)
                await RemoveUncommittedContentAsync(async).ConfigureAwait(false);
            // Keep the pending changes, but let the next call open a fresh connection after a transient save failure. A model-opened space
            // has the model as its source; a connection the caller supplied has none and stays.
            if (failure is SpoTransientException && block is null
                && opened is { } failed && failed is not IApplicationTransactionConnection { InApplicationTransaction: true })
                await GiveBackAsync(async, failed, useModelSource: true).ConfigureAwait(false);
            if (!ReferenceEquals(failure, raw))
                throw failure;
            throw;
        }
        finally
        {
            EndExclusion();
            generatedKeys = null;
            commitMarker = null;
            if (rare is not null)
                rare.SubjectPathRetryFailure = null;
            writeInfo = null;
            writeEntity = null;
            writeMoved = StampedColumns.None;
            writeExpectedVersion = null;
            Leave(nested);
            RaiseRestoredReadBackEvents(restoredReads); // behind Leave: a handler sees a free ObjectSpace
        }
        return result;
    }

    // AUD-01: a ModifiedAt or ModifiedBy the application set since load or the last commit (its change bit) is kept when the model opts in;
    // a default, null or untouched value is stamped.
    private static bool KeepsSupplied(EntityInfo info, SPOLiteObject entity, int column, bool supplied) =>
        info.KeepsSuppliedAuditTimes && supplied && info.IsChanged(entity, column);

    // The exact DateTime comparison of D-45: ticks and kind.
    private static bool SameInstant(DateTime a, DateTime b) => a.Ticks == b.Ticks && a.Kind == b.Kind;

    // Card P1.F26.42: an exception filter that notes on a value error which class's values were being written; it never catches.
    private static bool NoteClass(Exception failure, EntityInfo info)
    {
        if (failure is SpoValueException value)
            value.For(info.Metadata.ClrName);
        return false;
    }

    // D-130: every text that this commit writes into a column with a declared length is counted once, as .NET counts it
    // (string.Length): all such properties of a new object, the changed ones of a loaded object. Nothing was written and nothing
    // in memory changes: the object keeps its value and its change bit. The message names table, column and limit, never the value.
    private void CheckDeclaredLengths()
    {
        foreach (var tracked in PendingSnapshot())
        {
            var bounded = tracked.Info.BoundedColumns;
            if (bounded.Count == 0 || tracked.SkipsDatabase || tracked.Forgotten || RowGoes(tracked))
                continue;
            foreach (var (column, maxLength) in bounded)
            {
                if (!tracked.IsNew && !tracked.Info.IsChanged(tracked.Entity, column))
                    continue;
                if (tracked.Info.ValueOf(tracked.Entity, column) is string { Length: var length } && length > maxLength)
                {
                    var (table, name) = tracked.Info.StoredName(column);
                    throw SpoValueException.TextTooLong(table, name, maxLength).For(tracked.Info.Metadata.ClrName);
                }
            }
        }
    }

    // Every text this commit writes is valid Unicode (SPO1317): all of a new object's, the changed ones of a loaded object. A row written
    // by typed row access is checked by the provider's row writer, which gets the value without a getter; the others are checked here.
    private void CheckUnicodeText()
    {
        foreach (var tracked in PendingSnapshot())
        {
            var texts = tracked.Info.TextColumns;
            if (texts.Length == 0 || tracked.SkipsDatabase || tracked.Forgotten || RowGoes(tracked) || WritesThroughRowWriter(tracked))
                continue;
            foreach (var column in texts)
            {
                if (!tracked.IsNew && !tracked.Info.IsChanged(tracked.Entity, column))
                    continue;
                if (tracked.Info.ValueOf(tracked.Entity, column) is string text && UnicodeText.HasLoneSurrogate(text))
                {
                    var (table, name) = tracked.Info.StoredName(column);
                    throw SpoValueException.TextNotUnicode(table, name).For(tracked.Info.Metadata.ClrName);
                }
            }
        }
    }

    // The conditions of InsertRowAsync and WriteRowsOf; a remote ObjectSpace has no row writer.
    private bool WritesThroughRowWriter(Tracked tracked) =>
        remote is null && (tracked.IsNew
            ? !tracked.Info.Metadata.KeyGeneratedByDatabase && !tracked.Info.WritesRowByRow && TypedRowsOf(tracked.Info) is not null
            : WriteRowsOf(tracked.Info, tracked.PendingRestore ? SpoWriteOperation.Restore : null) is not null);

    // D-84, card P1.F2b.4: a property of a parent-table class that cannot be null has a nullable column (the other classes' rows have no value),
    // so the save checks it: all of a new object's, the changed ones of a loaded object. Nothing was written and nothing in memory changes.
    private void CheckRequiredInNullable()
    {
        foreach (var tracked in PendingSnapshot())
        {
            var required = tracked.Info.RequiredInNullable;
            if (required.Count == 0 || tracked.SkipsDatabase || tracked.Forgotten || RowGoes(tracked))
                continue;
            foreach (var column in required)
            {
                if (!tracked.IsNew && !tracked.Info.IsChanged(tracked.Entity, column))
                    continue;
                if (tracked.Info.ValueOf(tracked.Entity, column) is null)
                {
                    var (table, name) = tracked.Info.StoredName(column);
                    throw SpoValueException.RequiredValueNull(table, name, tracked.Info.Metadata.ClrName, tracked.Info.PropertyAt(column).ClrName)
                        .For(tracked.Info.Metadata.ClrName);
                }
            }
        }
    }

    // Whether a table of the database is one the class is stored in: its own, or one of its hierarchy's levels (D-84).
    private static bool Stores(EntityInfo info, string? table) =>
        info.Levels is { } levels
            ? levels.Any(l => string.Equals(l.Table.Name, table, StringComparison.OrdinalIgnoreCase))
            : string.Equals(info.Table.Name, table, StringComparison.OrdinalIgnoreCase);

    // The "by" columns take at most 250 characters; checked before the statement so nothing is written (SPO1077).
    private static void CheckByLengths(EntityInfo info, SPOLiteObject entity)
    {
        if (!entity.SpoHasSystemFields)
            return;
        CheckByLength(info, info.CreatedByColumn, entity.SystemCreatedBy);
        CheckByLength(info, info.ModifiedByColumn, entity.SystemModifiedBy);
        CheckByLength(info, info.DeletedByColumn, entity.SystemDeletedBy);
    }

    private static void CheckByLength(EntityInfo info, int column, string? value)
    {
        if (column >= 0 && value is { Length: > EntityInfo.MaxByLength })
            throw SpoValueException.TextTooLong(info.Table.Name, info.Table.Columns[column].Name, EntityInfo.MaxByLength).For(info.Metadata.ClrName);
    }

    private static bool IsStamped(EntityInfo info, StampedColumns moved, int column) =>
        moved != StampedColumns.None
        && ((column == info.ModifiedColumn && (moved & StampedColumns.ModifiedAt) != 0)
            || (column == info.IsDeletedColumn && (moved & StampedColumns.IsDeleted) != 0)
            || (column == info.DeletedAtColumn && (moved & StampedColumns.DeletedAt) != 0)
            || (column == info.ModifiedByColumn && (moved & StampedColumns.ModifiedBy) != 0)
            || (column == info.DeletedByColumn && (moved & StampedColumns.DeletedBy) != 0)
            || (column == info.ModifiedByIdColumn && (moved & StampedColumns.ModifiedById) != 0)
            || (column == info.DeletedByIdColumn && (moved & StampedColumns.DeletedById) != 0));

    // Inserts a new object's row. With typed row access the generated code writes every slot (D-107); the version is written as the first
    // one, while the object keeps its in-memory version until the commit.
    private ValueTask InsertRowAsync(bool async, ISpoTransaction transaction, EntityInfo info, SPOLiteObject entity, CancellationToken ct)
    {
        // D-135: a generated key comes back from the insert, and a legacy column is written, the boxed way.
        if (!info.Metadata.KeyGeneratedByDatabase && !info.WritesRowByRow && TypedRowsOf(info) is { } rows)
        {
            if (info.CompanySlot >= 0)
                return InsertCompanyRowAsync(async, transaction, info, entity, rows, ct);
            writeInfo = info;
            writeEntity = entity;
            try
            {
                return rowConnection!.InsertAsync(async, transaction, rows, insertWriter ??= WriteInsertRow, ct);
            }
            catch
            {
                writeInfo = null;
                writeEntity = null;
                throw;
            }
        }

        return InsertRowBoxedAsync(async, transaction, info, entity, ct);
    }

    // Card P1.F6.3: a company-owned row is stamped with the company the ObjectSpace chose for it (its owner's, or the current one), found before
    // the generated code writes the row, as the boxed way finds it before its insert.
    private async ValueTask InsertCompanyRowAsync(bool async, ISpoTransaction transaction, EntityInfo info, SPOLiteObject entity, SpoRowTable rows, CancellationToken ct)
    {
        var company = await StampedCompanyAsync(async, info, entity, ct);
        writeInfo = info;
        writeEntity = entity;
        CompanyStampsW.Row = company;
        try
        {
            await rowConnection!.InsertAsync(async, transaction, rows, insertWriter ??= WriteInsertRow, ct);
        }
        finally
        {
            writeInfo = null;
            writeEntity = null;
            companyStamps!.Row = null; // Safe: set above
        }
    }

    // The companies of the company-owned rows being inserted (card P1.F6.3): the row WriteInsertRow writes, and the rows of a multi-row insert by
    // index in the statement (reused between statements). Created on the first such insert, so other ObjectSpaces pay one reference.
    private sealed class CompanyStamps
    {
        public Guid? Row;
        public Guid?[] Batch = [];
    }

    private CompanyStamps? companyStamps;

    private CompanyStamps CompanyStampsW => companyStamps ??= new();

    // The optional references of a row of a cycle that point at a new row which is inserted later: column and value, or null for none. A
    // reference to a row whose key is still pending, the row itself included, gives the target object as the value (D-135).
    private List<(int Column, object Value)>? ReferencesToLaterRows(Tracked tracked, HashSet<Tracked>? notInserted)
    {
        List<(int Column, object Value)>? later = null;
        var info = tracked.Info;
        foreach (var association in info.Metadata.Associations)
        {
            if (association.Kind != AssociationKind.Reference || association.ForeignKeyFieldNumbers.Count != 1
                || info.Metadata.Properties.FirstOrDefault(p => p.Number == association.ForeignKeyFieldNumbers[0]) is not { IsNullable: true, GetValue: { } read } property)
                continue;
            if (pendingKeys is { Count: > 0 } && HeldTarget(association, tracked.Entity) is { } held && IsKeyPending(held))
            {
                if (ReferenceEquals(held, tracked.Entity) || (notInserted is not null && TryRecord(InfoFor(held.GetType()), held, out var waiting) && notInserted.Contains(waiting)))
                    (later ??= []).Add((info.FindColumn(property.ClrName), held));
                continue;
            }
            if (notInserted is null || read(tracked.Entity) is not { } key || model.FindEntity(association.TargetClrType) is not { } target
                || !map.TryGetValue((target.Identity, new SpoKeyValue(key)), out var other) || ReferenceEquals(other, tracked) || !notInserted.Contains(other))
                continue;
            (later ??= []).Add((info.FindColumn(property.ClrName), key));
        }
        return later;
    }

    // Both boxed insert paths use the same stored values for every row, including encrypted fields and file names.
    private object?[] BoxedInsertValues(EntityInfo info, SPOLiteObject entity)
    {
        object?[] values;
        try
        {
            values = ApplySealed(info, entity, info.ReadValues(entity));
            ApplySealedFileName(info, entity, values);
        }
        catch (Exception ex) when (NoteClass(ex, info))
        {
            throw;
        }
        if (info.HasVersion)
            values[info.VersionColumn] = info.FirstVersion;
        if (info.HasDeleteMarker)
            values[info.IsDeletedColumn] = MarkerValue(values[info.IsDeletedColumn]);
        // D-135: no statement names these; what the object holds for them is not even converted.
        foreach (var column in info.DatabaseColumns)
            values[column] = null;
        return values;
    }

    private async ValueTask InsertRowBoxedAsync(bool async, ISpoTransaction transaction, EntityInfo info, SPOLiteObject entity, CancellationToken ct,
        List<(int Column, object Value)>? emptied = null)
    {
        var values = BoxedInsertValues(info, entity);
        if (emptied is not null)
            foreach (var (column, _) in emptied)
                values[column] = null;
        var company = await StampedCompanyAsync(async, info, entity, ct);
        try
        {
            if (info.Levels is { } levels)
            {
                await InsertLevelsAsync(async, transaction, info, entity, levels, values, company, ct);
                return;
            }
            var generated = async
                ? await rowScope.InsertAsync(connection, transaction, info.Table, values, company, ct)
                : rowScope.Insert(connection, transaction, info.Table, values, company);
            if (info.Metadata.KeyGeneratedByDatabase)
                AcceptGeneratedKey(info, entity, generated);
        }
        catch (Exception ex) when (NoteClass(ex, info))
        {
            throw;
        }
    }

    // D-84, card P1.F2b.4: the root row first, with the concrete class's entity id in spo_type (written here, never by generated code), then the
    // own table of each class down the chain, each with the object's key. One transaction: the caller's. A violation on the root row is mapped
    // by the caller, which knows the root's key and indexes; one on an own table is mapped here against that table.
    private async ValueTask InsertLevelsAsync(bool async, ISpoTransaction transaction, EntityInfo info, SPOLiteObject entity,
        IReadOnlyList<EntityInfo.StorageLevel> levels, object?[] values, Guid? company, CancellationToken ct)
    {
        for (var l = 0; l < levels.Count; l++)
        {
            var level = levels[l];
            var row = new object?[level.Columns.Length];
            for (var j = 0; j < row.Length; j++)
                row[j] = j == level.TypeColumn ? info.TypeValue : level.Columns[j] >= 0 ? values[level.Columns[j]] : null;
            try
            {
                var generated = async
                    ? await rowScope.InsertAsync(connection, transaction, level.Table, row, company, ct)
                    : rowScope.Insert(connection, transaction, level.Table, row, company);
                // D-135: the root's table generates the key; the own tables below it take it.
                if (l == 0 && info.Metadata.KeyGeneratedByDatabase)
                    values[info.KeyColumns[0]] = AcceptGeneratedKey(info, entity, generated);
            }
            catch (Exception ex) when (l > 0 && MapViolation(ex, info, level.Table) is { } violation)
            {
                throw violation;
            }
        }
    }

    // D-84, card P1.F2b.4: the root row first, with the version check, the version step, the modified stamp and "by" (also when only an own
    // table's column changed), then each own table that has a changed column. The root row's count decides a conflict, and nothing else is
    // written then; an own table's row that is missing behind a root row that was found is "row missing". A lite class without a version or
    // a stamp has nothing to write on its root row when only own columns changed, and then the first own table's row decides.
    private async ValueTask<int> UpdateLevelsAsync(bool async, ISpoTransaction transaction, EntityInfo info, IReadOnlyList<EntityInfo.StorageLevel> levels,
        Tracked tracked, List<SpoColumnValue> changes, List<int> columns, string? versionColumn, long? expectedVersion, SpoOperation operation, SpoWriteOperation? exactWrite, CancellationToken ct)
    {
        var result = -1;
        // Card P1.F2b.13: the first statement that runs carries the filters of the class and its ancestors (before anything is written, so it
        // sees the row as it was); the others carry the scope alone.
        var first = true;
        for (var l = 0; l < levels.Count; l++)
        {
            var level = levels[l];
            List<SpoColumnValue>? own = null;
            for (var c = 0; c < columns.Count; c++)
                if (info.LevelOf(columns[c]) == l)
                    (own ??= []).Add(new(level.Table.Columns[Array.IndexOf(level.Columns, columns[c])].Name, changes[c].Value));
            if (own is null)
                continue;
            var (version, expected) = level.IsRoot ? (versionColumn, expectedVersion) : (null, null);
            int affected;
            try
            {
                var (statementOperation, checkedAs) = first ? ((SpoOperation?)operation, info) : (null, null);
                first = false;
                affected = async
                    ? await rowScope.UpdateAsync(connection, transaction, level.Table, tracked.Key, own, version, expected, ct, statementOperation, checkedAs, exactWrite)
                    : rowScope.Update(connection, transaction, level.Table, tracked.Key, own, version, expected, statementOperation, checkedAs, exactWrite);
            }
            catch (Exception ex) when (!level.IsRoot && MapViolation(ex, info, level.Table) is { } violation)
            {
                throw violation;
            }
            if (affected == 0 && result >= 0)
                throw new SpoObjectSpaceException(SpoObjectSpaceException.RowMissing, CoreMessages.ObjectSpaceRowMissing(info.Metadata.ClrName), tracked.Key);
            if (affected == 0)
                return 0;
            result = affected;
        }
        // Nothing to write on any table: the object counts as written, as an update without columns does elsewhere.
        return result < 0 ? 1 : result;
    }

    // D-84, card P1.F2b.4: a hard delete removes the own tables from the bottom of the chain up, then the root row with its version check.
    // The root row's count decides: a conflict there throws in the caller and the transaction takes the own tables' deletes back.
    private async ValueTask<int> DeleteLevelsAsync(bool async, ISpoTransaction transaction, EntityInfo info, IReadOnlyList<EntityInfo.StorageLevel> levels,
        SpoKeyValue key, string? versionColumn, long? expectedVersion, SpoWriteOperation? exactWrite, CancellationToken ct)
    {
        // Card P1.F2b.13: the deepest table's statement runs first, while every table of the object still has its row, and carries the filters of
        // the class and its ancestors; a row they hide is not deleted at all (0). Every other table of the chain has a row too, or the object is
        // not whole: a statement that finds none is "row missing", and the transaction takes the earlier deletes back.
        for (var l = levels.Count - 1; l > 0; l--)
        {
            var first = l == levels.Count - 1;
            int removed;
            try
            {
                removed = async
                    ? await rowScope.DeleteAsync(connection, transaction, levels[l].Table, key, null, null, ct, checkedAs: first ? info : null, scopeOnly: !first, exactWrite: exactWrite)
                    : rowScope.Delete(connection, transaction, levels[l].Table, key, checkedAs: first ? info : null, scopeOnly: !first, exactWrite: exactWrite);
            }
            catch (Exception ex) when (MapViolation(ex, info, levels[l].Table) is { } violation)
            {
                throw violation;
            }
            if (removed == 0)
                return first
                    ? 0
                    : throw new SpoObjectSpaceException(SpoObjectSpaceException.RowMissing, CoreMessages.ObjectSpaceRowMissing(info.Metadata.ClrName), key);
        }
        var root = levels.Count == 1;
        var deleted = async
            ? await rowScope.DeleteAsync(connection, transaction, levels[0].Table, key, versionColumn, expectedVersion, ct, checkedAs: root ? info : null, scopeOnly: !root, exactWrite: exactWrite)
            : rowScope.Delete(connection, transaction, levels[0].Table, key, versionColumn, expectedVersion, checkedAs: root ? info : null, scopeOnly: !root, exactWrite: exactWrite);
        return deleted;
    }

    private void WriteInsertRow(ISpoRowWriter writer)
    {
        var info = writeInfo!;
        var entity = writeEntity!;
        writeInfo = null;
        writeEntity = null;
        try
        {
            info.Metadata.Rows!.Write(entity, writer, false);
        }
        catch (Exception ex) when (NoteClass(ex, info))
        {
            throw;
        }
        if (info.HasVersion)
            writer.WriteInt64(info.RowSlot(info.VersionColumn), FirstVersion);
        // D-88: the tenant is stamped by the row scope, a system value the application never sets.
        if (info.TenantSlot >= 0)
            writer.WriteGuid(info.TenantSlot, rowScope.Tenant ?? throw new SpoObjectSpaceException(SpoObjectSpaceException.UnscopedStatement,
                CoreMessages.UnscopedStatement((info.Table.StoredTable ?? info.Table).Name)));
        // Card P1.F6.3: the company is stamped the same way, never set by the application.
        if (info.CompanySlot >= 0)
            writer.WriteGuid(info.CompanySlot, companyStamps?.Row ?? throw new SpoObjectSpaceException(SpoObjectSpaceException.UnscopedStatement,
                CoreMessages.UnscopedStatement((info.Table.StoredTable ?? info.Table).Name)));
    }

    // A saved object the next write of which is an update of [SpoNotVersioned] properties only (D-183 (2)). A delete, a soft delete and a restore
    // always check and raise the version.
    private static bool IsNotVersionedUpdate(Tracked tracked) =>
        tracked.Info.HasVersion && !tracked.IsNew && !tracked.PendingDelete && !tracked.PendingRestore && tracked.Info.OnlyNotVersionedChanged(tracked.Entity);

    // Updates a saved object's row: the changed slots through the generated code (WriteOwn with changedOnly, D-107), then the system
    // columns this save stamped (they set no change bit, D-106) and the next version. Without typed row access the same columns go as boxed values.
    private ValueTask<int> UpdateRowAsync(bool async, ISpoTransaction transaction, EntityInfo info, Tracked tracked, List<int> columns, StampedColumns moved,
        string? versionColumn, long? expectedVersion, CancellationToken ct, SpoPredicate? referenceCheck = null)
    {
        var entity = tracked.Entity;
        if (referenceCheck is null && WriteRowsOf(info, tracked.PendingRestore ? SpoWriteOperation.Restore : null) is { } rows)
        {
            writeInfo = info;
            writeEntity = entity;
            writeMoved = moved;
            writeExpectedVersion = expectedVersion;
            try
            {
                // D-88: the row table is the stored one, so the key carries the tenant and the columns are its positions there.
                return rowConnection!.UpdateAsync(async, transaction, rows, rowScope.Key(info.Table, tracked.Key), RowScope.StoredColumns(info.Table, columns),
                    updateWriter ??= WriteUpdateRow,
                    versionColumn, expectedVersion, KeyedRows(info), ct);
            }
            catch
            {
                writeInfo = null;
                writeEntity = null;
                throw;
            }
        }

        return UpdateRowBoxedAsync(async, transaction, info, tracked, columns, versionColumn, expectedVersion, referenceCheck, ct);
    }

    private async ValueTask<int> UpdateRowBoxedAsync(bool async, ISpoTransaction transaction, EntityInfo info, Tracked tracked, List<int> columns,
        string? versionColumn, long? expectedVersion, SpoPredicate? referenceCheck, CancellationToken ct)
    {
        var entity = tracked.Entity;
        try
        {
            var changes = new List<SpoColumnValue>(columns.Count);
            foreach (var column in columns)
                changes.Add(new(info.Table.Columns[column].Name,
                    column == info.VersionColumn ? expectedVersion + 1
                    : column == info.IsDeletedColumn && info.HasDeleteMarker ? MarkerValue(entity.SystemIsDeleted)
                    // A sealed value the object does not hold (withheld or not loaded) has no getter to ask.
                    : IsSealed(entity, column) ? SealedOf(entity)[column]
                    : SealedOr(info, entity, column, info.ToStored(column, info.PropertyAt(column).GetValue!(entity)))));
            if (info.HasProtected)
                AddHashChanges(info, entity, changes);
            AddSealedFileNameChanges(info, entity, changes, columns);
            // A pending delete on this path is a soft delete: the query filter of a delete applies (card P1.F10.7).
            var operation = tracked.PendingDelete ? SpoOperation.Delete : SpoOperation.Update;
            var exactWrite = tracked.PendingRestore ? SpoWriteOperation.Restore : (SpoWriteOperation?)null;
            if (info.Levels is { } levels)
            {
                // The model refuses protected fields and file content on a hierarchy.
                if (referenceCheck is not null)
                    throw new InvalidOperationException("An update of a hierarchy row cannot check a protected subject reference.");
                return await UpdateLevelsAsync(async, transaction, info, levels, tracked, changes, columns, versionColumn, expectedVersion, operation, exactWrite, ct);
            }
            return async
                ? await rowScope.UpdateAsync(connection, transaction, info.Table, tracked.Key, changes, versionColumn, expectedVersion, ct,
                    operation, exactWrite: exactWrite, referenceCheck: referenceCheck)
                : rowScope.Update(connection, transaction, info.Table, tracked.Key, changes, versionColumn, expectedVersion,
                    operation, exactWrite: exactWrite, referenceCheck: referenceCheck);

        }
        catch (Exception ex) when (NoteClass(ex, info))
        {
            throw;
        }
    }

    private void WriteUpdateRow(ISpoRowWriter writer)
    {
        var info = writeInfo!;
        var entity = writeEntity!;
        var moved = writeMoved;
        var expectedVersion = writeExpectedVersion;
        writeInfo = null;
        writeEntity = null;
        try
        {
            info.Metadata.Rows!.Write(entity, writer, true);
            if (moved != StampedColumns.None)
                WriteStamped(info, entity, writer, moved);
        }
        catch (Exception ex) when (NoteClass(ex, info))
        {
            throw;
        }
        if (expectedVersion is { } version)
            writer.WriteInt64(info.RowSlot(info.VersionColumn), version + 1);
    }

    // The system columns the save stamped, written by their typed writer from the values the stamp set.
    private static void WriteStamped(EntityInfo info, SPOLiteObject entity, ISpoRowWriter writer, StampedColumns moved)
    {
        if ((moved & StampedColumns.ModifiedAt) != 0)
            writer.WriteDateTime(info.RowSlot(info.ModifiedColumn), entity.SystemModifiedAt);
        if ((moved & StampedColumns.IsDeleted) != 0)
            writer.WriteBoolean(info.RowSlot(info.IsDeletedColumn), entity.SystemIsDeleted);
        if ((moved & StampedColumns.DeletedAt) != 0)
            WriteNullable(writer, info.RowSlot(info.DeletedAtColumn), entity.SystemDeletedAt);
        if ((moved & StampedColumns.ModifiedBy) != 0)
            WriteText(writer, info.RowSlot(info.ModifiedByColumn), entity.SystemModifiedBy);
        if ((moved & StampedColumns.DeletedBy) != 0)
            WriteText(writer, info.RowSlot(info.DeletedByColumn), entity.SystemDeletedBy);
        if ((moved & StampedColumns.ModifiedById) != 0)
            WriteId(writer, info.RowSlot(info.ModifiedByIdColumn), entity.SystemModifiedById);
        if ((moved & StampedColumns.DeletedById) != 0)
            WriteId(writer, info.RowSlot(info.DeletedByIdColumn), entity.SystemDeletedById);
    }

    private static void WriteId(ISpoRowWriter writer, int slot, Guid? value)
    {
        if (value is { } id)
            writer.WriteGuid(slot, id);
        else
            writer.WriteNull(slot);
    }

    private static void WriteNullable(ISpoRowWriter writer, int slot, DateTime? value)
    {
        if (value is { } v)
            writer.WriteDateTime(slot, v);
        else
            writer.WriteNull(slot);
    }

    private static void WriteText(ISpoRowWriter writer, int slot, string? value)
    {
        if (value is null)
            writer.WriteNull(slot);
        else
            writer.WriteString(slot, value);
    }

    // D-110, P1.F3.R2: soft delete goes through Delete only (restore comes with step F5), and what was stamped at the insert stays. A
    // setter can still change these fields, so the commit refuses the change before anything is written. A value set back to its
    // original is no change, and KeepSuppliedAuditTimes keeps supplied created values at the insert only.
    private void RefuseSystemFieldChanges()
    {
        for (var i = 0; i < added.Count; i++)
            if (!added[i].SkipsDatabase)
                RefuseSystemFieldChange(added[i]);
        foreach (var tracked in PendingSnapshot())
            if (!tracked.IsNew && !tracked.SkipsDatabase)
                RefuseSystemFieldChange(tracked);
    }

    private static void RefuseSystemFieldChange(Tracked tracked)
    {
        // A stored file's type is checked against the bytes at intake; an update names it only within the family detected then (card
        // P1.AUD.F10b), and never as a type a browser runs. A row with no detected type (made before the column) takes nothing but the
        // generic type: the check fails closed and a read never depends on it.
        if (!tracked.IsNew && tracked.Entity is Frelis.SPO.Abstractions.Files.SpoFileBase stored && stored.SpoHasChanges
            && tracked.Info.FindColumnByNumber(MimeTypeNumber) is var mime and >= 0 && tracked.Info.DiffersFromOriginal(stored, mime)
            && !Files.ContentSniffer.MayBeRenamed(stored.MimeType ?? string.Empty, stored.StoredDetectedType))
            throw Files.FileErrors.Rejected(Frelis.SPO.Abstractions.Exceptions.SpoFileRejection.TypeMismatch, stored.MimeType ?? string.Empty);
        if (ChangedSystemField(tracked) is { } property)
            throw new SpoObjectSpaceException(
                SpoObjectSpaceException.SystemFieldChanged,
                CoreMessages.ObjectSpaceSystemFieldChanged(tracked.Info.Metadata.ClrName, property), tracked.Key);
    }

    // The name of the first system field the application changed and the save does not stamp itself, or null. Only fields that are
    // columns count: with soft delete or the audit columns switched off the property is not stored and means nothing.
    private static string? ChangedSystemField(Tracked tracked)
    {
        var (info, entity) = (tracked.Info, tracked.Entity);
        if (!entity.SpoHasSystemFields)
            return null;
        if (entity is Frelis.SPO.Abstractions.Files.SpoFileBase file && ChangedFileField(tracked, file) is { } fileField)
            return fileField;
        if (tracked.IsNew)
        {
            // A new row is never born deleted.
            if (!info.HasSoftDelete)
                return null;
            if (entity.SystemIsDeleted)
                return nameof(SPOObject<Guid>.IsDeleted);
            if (info.DeletedAtColumn >= 0 && entity.SystemDeletedAt is not null)
                return nameof(SPOObject<Guid>.DeletedAt);
            if (info.DeletedByColumn >= 0 && entity.SystemDeletedBy is not null)
                return nameof(SPOObject<Guid>.DeletedBy);
            return info.DeletedByIdColumn >= 0 && entity.SystemDeletedById is not null ? nameof(SPOObject<Guid>.DeletedById) : null;
        }

        if (!entity.SpoHasChanges || (tracked.PendingDelete && !info.HasSoftDelete))
            return null;
        if (info.CreatedColumn >= 0 && info.DiffersFromOriginal(entity, info.CreatedColumn))
            return nameof(SPOObject<Guid>.CreatedAt);
        if (info.CreatedByColumn >= 0 && info.DiffersFromOriginal(entity, info.CreatedByColumn))
            return nameof(SPOObject<Guid>.CreatedBy);
        if (info.CreatedByIdColumn >= 0 && info.DiffersFromOriginal(entity, info.CreatedByIdColumn))
            return nameof(SPOObject<Guid>.CreatedById);
        // A pending soft delete stamps these three itself.
        if (!info.HasSoftDelete || tracked.PendingDelete)
            return null;
        if (info.DiffersFromOriginal(entity, info.IsDeletedColumn))
            return nameof(SPOObject<Guid>.IsDeleted);
        if (info.DeletedAtColumn >= 0 && info.DiffersFromOriginal(entity, info.DeletedAtColumn))
            return nameof(SPOObject<Guid>.DeletedAt);
        if (info.DeletedByColumn >= 0 && info.DiffersFromOriginal(entity, info.DeletedByColumn))
            return nameof(SPOObject<Guid>.DeletedBy);
        return info.DeletedByIdColumn >= 0 && info.DiffersFromOriginal(entity, info.DeletedByIdColumn) ? nameof(SPOObject<Guid>.DeletedById) : null;
    }

    // D-90, card P1.F5d.1a: what Frelis SPO sets on a file row. The setters are protected, so a subclass could still assign them: a new row
    // must leave them empty, and a stored row must keep them.
    private static string? ChangedFileField(Tracked tracked, Frelis.SPO.Abstractions.Files.SpoFileBase file)
    {
        var info = tracked.Info;
        if (tracked.IsNew)
        {
            // What Frelis SPO put there itself passes (card P1.F5d.1b).
            var (size, sha256, store, detected) = file.SpoContentStamp ?? (0L, null!, null!, null);
            var (type, id, field) = file.SpoOwnerStamp ?? (Guid.Empty, null!, 0);
            if (file.Size != size)
                return nameof(file.Size);
            if (sha256 is null ? file.Sha256 is { Length: > 0 } : !ReferenceEquals(file.Sha256, sha256))
                return nameof(file.Sha256);
            if ((file.Store ?? string.Empty) != (store ?? string.Empty))
                return nameof(file.Store);
            if (file.StoredDetectedType != detected)
                return "DetectedType";
            if (file.SuppliedFileProtectionField is { } protectionField)
                return protectionField;
            if (file.OwnerType != type)
                return nameof(file.OwnerType);
            if ((file.OwnerId ?? string.Empty) != (id ?? string.Empty))
                return nameof(file.OwnerId);
            if (file.OwnerField != field)
                return nameof(file.OwnerField);
            if (file is Frelis.SPO.Abstractions.Files.SpoImage image)
                return image.Width != image.SpoPixelStamp.Width ? nameof(image.Width) : image.Height != image.SpoPixelStamp.Height ? nameof(image.Height) : null;
            return null;
        }
        if (!file.SpoHasChanges)
            return null;
        foreach (var (number, name) in FileSystemFields)
            if (info.FindColumnByNumber(number) is var column and >= 0 && info.DiffersFromOriginal(file, column))
                return name;
        if (file is Frelis.SPO.Abstractions.Files.SpoImage)
            foreach (var (number, name) in ImageSystemFields)
                if (info.FindColumnByNumber(number) is var column and >= 0 && info.DiffersFromOriginal(file, column))
                    return name;
        return null;
    }

    // The field numbers of SpoFileBase and SpoImage that Frelis SPO sets; 1 and 2 belong to the application.
    private static readonly (int Number, string Name)[] FileSystemFields =
        [(3, "Size"), (4, "Sha256"), (5, "Store"), (6, "OwnerType"), (7, "OwnerId"), (8, "OwnerField"),
            (Files.FilesModule.ProtectedNameNumber, "ProtectedName"), (Files.FilesModule.ContentIdNumber, "ContentId"),
            (Files.FilesModule.DetectedTypeNumber, "DetectedType")];

    private static readonly (int Number, string Name)[] ImageSystemFields = [(10, "Width"), (11, "Height")];

    private const int MimeTypeNumber = 2; // SpoFileBase.MimeType
    private const int MaxSavingPasses = 10;
    private const SpoHookMask SavingHooks = SpoHookMask.OnSaving | SpoHookMask.OnSavingAsync;
    private const SpoHookMask DeletingHooks = SpoHookMask.OnDeleting | SpoHookMask.OnDeletingAsync;
    private const SpoHookMask ServerHooks = SpoHookMask.OnSavingServer | SpoHookMask.OnSavingServerAsync;
    // Card P1.F5b.4: what a commit does with the objects of non-persistent classes once everything else has stood. They are left out of
    // every database phase (Tracked.SkipsDatabase); here they take their committed state like any saved object, and a deleted one leaves
    // the ObjectSpace. They are not in the commit result and not in the Committed lists.
    // With everything set (the commit of a non-persistent ObjectSpace, card P1.F5b.5) every object of the ObjectSpace is accepted this way.
    private List<(Tracked Tracked, long? Version, SpoChangeOperation Operation)>? AcceptNonPersistent(bool everything = false)
    {
        if (!everything && model.NonPersistentEntities.Count == 0)
            return null;
        List<(Tracked Tracked, long? Version, SpoChangeOperation Operation)>? done = null;
        if (everything)
            RecordNewCompanies();
        for (var i = 0; i < added.Count; i++)
            if ((everything || added[i].Info.IsNonPersistent) && !added[i].Excluded && !added[i].Forgotten)
                (done ??= []).Add((added[i], null, SpoChangeOperation.Added));
        foreach (var tracked in PendingSnapshot())
            if (!tracked.IsNew && (everything || tracked.Info.IsNonPersistent) && !tracked.Excluded && !tracked.Forgotten && IsPending(tracked))
                (done ??= []).Add((tracked, null, tracked.PendingDelete ? SpoChangeOperation.Deleted : SpoChangeOperation.Updated));
        if (done is null)
            return null;
        foreach (var (tracked, _, _) in done)
        {
            // An in-memory commit has no parent to take a chosen company: it stays with the object, unless its row was saved meanwhile
            // and so keeps its own company.
            if (tracked is NestedTracked { PendingCompany: { } company } copy)
            {
                if (HasNoRow(copy))
                    CompaniesW.AddOrUpdate(copy.Entity, company);
                copy.PendingCompany = null;
            }
            tracked.Entity.SpoAcceptChanges();
            tracked.IsNew = false;
            tracked.PendingRestore = false;
            if (tracked.PendingDelete)
            {
                Queue(CollectionNote.Left, tracked);
                Ungroup(tracked);
                map.Remove((tracked.Info.Identity, tracked.Key));
                tracked.Entity.SpoDetach();
            }
        }
        return done;
    }

    // Inside a transaction block nothing is written, so the hooks of the objects the commit accepted run at once.
    // The failures are handed back, not thrown: the block reports them with the others once it has committed.
    private async ValueTask<List<Exception>?> RunInMemoryAfterCommitHooksAsync(
        bool async, List<(Tracked Tracked, long? Version, SpoChangeOperation Operation)> accepted, List<Exception>? failures)
    {
        RaiseCollectionNotes(ref failures);
        var observed = ObjectSaved is not null || ObjectDeleted is not null;
        foreach (var (tracked, _, operation) in accepted)
            failures = await RunAfterCommitHookAsync(async, tracked, operation, observed, failures);
        return failures;
    }

    private const SpoHookMask SavedHooks = SpoHookMask.OnSaved | SpoHookMask.OnSavedAsync;
    private const SpoHookMask DeletedHooks = SpoHookMask.OnDeleted | SpoHookMask.OnDeletedAsync;

    private int savingAttempt;

    // The one place that decides whether an object's saving hook is due in this pass: the class has the hook (the mask decides), the
    // commit will insert or update the object (an object pending delete only when it also saves changed values, D-123), and the hook has
    // not run in this attempt or a setter changed the object after its own hook ran (D-121: a rule is never checked against values
    // that change afterwards; what the object changes on itself in its own hook does not count, because the bit is cleared behind the hook).
    private bool IsDueForSaving(Tracked tracked, int attempt) =>
        ((HooksOf(tracked.Info) & SavingHooks) != 0 || ObjectSaving is not null) // the event is for every object, hook or not (D-79)
        && (!tracked.PendingDelete || SavesChangesWithDelete(tracked))
        && !tracked.Forgotten
        && !tracked.Excluded
        && (tracked.IsNew || tracked.PendingRestore || tracked.Entity.SpoHasChanges)
        && (tracked.SavingAttempt != attempt || tracked.Entity.SpoTouched);

    // A soft delete writes the changed fields with the mark, and a restore brings them back, so they pass the same rules as an update: the
    // saving hooks run. Not for a real delete, which writes no value, and not for what only the object's own OnDeleting set, unless
    // something changed the object after that hook.
    private static bool SavesChangesWithDelete(Tracked tracked) =>
        tracked.PendingDelete
        && !tracked.Purge
        && tracked.Info.HasSoftDelete
        && tracked.Entity.SpoHasChanges
        && (!tracked.ChangedByDeletingOnly || tracked.Entity.SpoTouched);

    // The same for the deleting hook: the class has it, the object is saved and pending delete (soft or hard), and the hook has not
    // run in this attempt. It runs once per attempt (D-121 re-runs only OnSaving).
    private bool IsDueForDeleting(Tracked tracked, int attempt) =>
        ((HooksOf(tracked.Info) & DeletingHooks) != 0 || ObjectDeleting is not null)
        && tracked.PendingDelete
        && !tracked.Forgotten
        && !tracked.Excluded
        && tracked.DeletingAttempt != attempt;

    /// <summary>
    /// Phases 1 and 2 of a commit (D-78, D-121, D-123): runs the deleting and the saving hooks in passes until a pass leaves no hook
    /// due, with no transaction open. Returns whether any hook ran.
    /// </summary>
    /// <remarks>
    /// Fail closed: a rejection (every hook of that pass still runs, then SPO1081 with all of them), a hook still due behind the last
    /// allowed pass (SPO1080), an async-only override under a sync commit (SPO1082, before any hook of the pass) and a hook's own
    /// exception all end the commit before anything is written. Nothing a hook did is undone: the values it set stay as tracked
    /// changes, the objects it created stay tracked as new and the deletes it asked for stay pending.
    /// </remarks>
    private async ValueTask<bool> RunSavingPassesAsync(bool async, CancellationToken ct)
    {
        // A model without these hooks pays one test per commit, not one per tracked object.
        if ((model.Hooks & (SavingHooks | DeletingHooks)) == 0 && ObjectSaving is null && ObjectDeleting is null)
            return false;
        List<Tracked>? saving = null;
        List<Tracked>? deleting = null;
        SpoSavingContext? saveContext = null;
        SpoDeletingContext? deleteContext = null;
        SpoObjectSavingEventArgs? savingArgs = null;
        SpoObjectDeletingEventArgs? deletingArgs = null;
        var attempt = unchecked(++savingAttempt);
        for (var pass = 1; ; pass++)
        {
            // What a hook of the pass before deleted or restored takes along what it owns (D-83), before the hooks of this pass. A child
            // runs no cascade: it reads, and the root runs it behind the merge.
            if (pass > 1 && parent is null && !inMemorySpace)
                await CascadeAsync(async, ct);
            saving?.Clear();
            deleting?.Clear();
            // New objects in the order they were added, then the loaded ones; the order inside a pass is not part of the contract.
            for (var i = 0; i < added.Count; i++)
                if (IsDueForSaving(added[i], attempt))
                    (saving ??= []).Add(added[i]);
            foreach (var tracked in PendingSnapshot())
            {
                if (tracked.IsNew)
                    continue;
                // An object that is due for both gets OnSaving first, on the values as they were given, and OnDeleting in the next pass.
                if (IsDueForSaving(tracked, attempt))
                    (saving ??= []).Add(tracked);
                else if (IsDueForDeleting(tracked, attempt))
                    (deleting ??= []).Add(tracked);
            }

            var (savingCount, deletingCount) = (saving?.Count ?? 0, deleting?.Count ?? 0);
            if (savingCount + deletingCount == 0)
                return saveContext is not null || deleteContext is not null;
            if (pass > MaxSavingPasses)
                throw new SpoObjectSpaceException(SpoObjectSpaceException.SavingPassLimit, CoreMessages.ObjectSpaceSavingPassLimit(MaxSavingPasses));
            Checkpoint(ct);

            // A sync commit never blocks on async code: an override of only the async form is refused before any hook of the pass runs.
            if (!async)
            {
                for (var i = 0; i < deletingCount; i++)
                    RefuseAsyncOnly(deleting![i], DeletingHooks, SpoHookMask.OnDeletingAsync, "OnDeleting");
                for (var i = 0; i < savingCount; i++)
                    RefuseAsyncOnly(saving![i], SavingHooks, SpoHookMask.OnSavingAsync, "OnSaving");
            }

            // The deleting hooks first; each object is looked at again just before its hook, because an earlier hook of the pass may
            // have deleted or forgotten it. Its other hook, if one is due now, runs in the next pass, behind the checks above.
            for (var i = 0; i < deletingCount; i++)
            {
                var tracked = deleting![i];
                if (!IsDueForDeleting(tracked, attempt) || IsDueForSaving(tracked, attempt))
                    continue;
                var entity = tracked.Entity;
                deleteContext ??= new SpoDeletingContext(this, Context, ct);
                deleteContext.Reset(entity, tracked.Info.HasSoftDelete && !tracked.Purge, tracked.Purge);
                tracked.DeletingAttempt = attempt;
                var (changedBefore, touchedBefore) = (SavesChangesWithDelete(tracked), entity.SpoTouched);
                try
                {
                    if ((HooksOf(tracked.Info) & DeletingHooks) != 0)
                    {
                        var deletingBefore = remote is null || parent is not null || inMemorySpace ? null : RemoteDeletingBefore(tracked, changedBefore);
                        var outer = BeginUserCode(UserCode.Passes, "OnDeleting");
                        try
                        {
                            if (CallsAsyncForm(async, tracked.Info, SpoHookMask.OnDeletingAsync))
                                await entity.SpoOnDeletingAsync(deleteContext);
                            else
                                entity.SpoOnDeleting(deleteContext);
                        }
                        finally
                        {
                            EndUserCode(outer);
                        }
                        if (deletingBefore is not null)
                            RemoteDeletingAfter(tracked, deletingBefore);
                    }
                }
                finally
                {
                    // The hook's own changes ask for no saving hook, even after an exception. A later edit does.
                    tracked.ChangedByDeletingOnly = !changedBefore && entity.SpoHasChanges;
                    if (!changedBefore || !touchedBefore)
                        entity.SpoClearTouched();
                }
                // What the hook changed on its own object asks for no saving hook; a later change does, as for OnSaving.
                tracked.ChangedByDeletingOnly = !changedBefore && entity.SpoHasChanges;
                if (!changedBefore || !touchedBefore)
                    entity.SpoClearTouched();
                // The event right behind the object's own hook, with the same context (D-79).
                RaiseObjectDeleting(ref deletingArgs, entity, deleteContext);
            }

            for (var i = 0; i < savingCount; i++)
            {
                var tracked = saving![i];
                if (!IsDueForSaving(tracked, attempt))
                    continue;
                var entity = tracked.Entity;
                saveContext ??= new SpoSavingContext(this, Context, ct);
                saveContext.Reset(entity, tracked.IsNew, tracked.Info.ColumnProperties, tracked.Info.Slots(entity), ChangedBeforeBlock(entity));
                tracked.SavingAttempt = attempt;
                if ((HooksOf(tracked.Info) & SavingHooks) != 0)
                {
                    var outer = BeginUserCode(UserCode.Passes, "OnSaving");
                    try
                    {
                        if (CallsAsyncForm(async, tracked.Info, SpoHookMask.OnSavingAsync))
                            await entity.SpoOnSavingAsync(saveContext);
                        else
                            entity.SpoOnSaving(saveContext);
                    }
                    finally
                    {
                        EndUserCode(outer);
                    }
                }
                // A pending delete reaches this pass only with changes that must also be saved.
                if (tracked.PendingDelete)
                    tracked.ChangedByDeletingOnly = false;
                // What the object changed on itself in its own hook asks for no further run; a later change by another hook does,
                // and so does a change a handler of the event makes (D-121): the bit is cleared in front of the event.
                entity.SpoClearTouched();
                RaiseObjectSaving(ref savingArgs, entity, saveContext);
            }

            ThrowIfRejected(deleteContext, saveContext);
        }
    }

    private void RefuseAsyncOnly(Tracked tracked, SpoHookMask forms, SpoHookMask asyncForm, string hook)
    {
        if ((HooksOf(tracked.Info) & forms) == asyncForm)
            throw new SpoObjectSpaceException(
                SpoObjectSpaceException.AsyncOnlyHook, CoreMessages.ObjectSpaceAsyncOnlyHook(tracked.Info.Metadata.ClrName, hook));
    }

    // SPO1081 with every rejection the hooks collected, the deleting ones first.
    private void ThrowIfRejected(SpoDeletingContext? deleteContext, SpoSavingContext? saveContext)
    {
        var count = (deleteContext?.Rejections.Count ?? 0) + (saveContext?.Rejections.Count ?? 0);
        if (count == 0)
            return;
        var rejections = new SpoRejection[count];
        var next = 0;
        if (deleteContext is not null)
            foreach (var rejection in deleteContext.Rejections)
                rejections[next++] = Report(rejection);
        if (saveContext is not null)
            foreach (var rejection in saveContext.Rejections)
                rejections[next++] = Report(rejection);
        throw new SpoCommitRejectedException(rejections);
    }

    private SpoRejection Report(SpoHookRejection rejection)
    {
        var info = InfoFor(rejection.Entity.GetType());
        return new SpoRejection(rejection.Entity, info.Metadata.ClrName, KeyForReport(info, rejection.Entity), rejection.Code, rejection.Message, rejection.PropertyName);
    }

    /// <summary>
    /// The objects that get <c>OnSavingServer</c>: every object the commit inserts or updates, or soft-deletes with changed values, whose class has the hook (D-123). Called
    /// before the transaction starts, so an async-only override under a sync commit (SPO1082) opens none.
    /// </summary>
    private List<Tracked>? ServerHookTargets(bool async)
    {
        if ((model.Hooks & ServerHooks) == 0)
            return null;
        List<Tracked>? targets = null;
        for (var i = 0; i < added.Count; i++)
            if ((HooksOf(added[i].Info) & ServerHooks) != 0 && !added[i].SkipsDatabase)
                (targets ??= []).Add(added[i]);
        foreach (var tracked in PendingSnapshot())
            if (!tracked.IsNew && !tracked.SkipsDatabase && (HooksOf(tracked.Info) & ServerHooks) != 0
                && (tracked.PendingDelete ? SavesChangesWithDelete(tracked) : tracked.PendingRestore || tracked.Entity.SpoHasChanges))
                (targets ??= []).Add(tracked);
        if (!async && targets is not null)
            for (var i = 0; i < targets.Count; i++)
                RefuseAsyncOnly(targets[i], ServerHooks, SpoHookMask.OnSavingServerAsync, "OnSavingServer");
        return targets;
    }

    /// <summary>
    /// The server phase of a commit (D-78, D-123): <c>OnSavingServer</c> once per object, inside the transaction and before the first
    /// statement. A hook may change its own object only.
    /// </summary>
    /// <remarks>
    /// The saving passes are over, so nothing would run <c>OnSaving</c> for an object a server hook changes: such a change fails the
    /// commit closed (SPO1086), and creating or deleting is refused where it is called (SPO1085). The "touched" bit tells: it is
    /// cleared on every tracked object first and behind each object's own hook, so a bit that is set afterwards was set by the hook
    /// of another object. A rejection is reported after every server hook ran (SPO1081). The caller rolls back on any exception.
    /// </remarks>
    private async ValueTask RunServerHooksAsync(bool async, List<Tracked> targets, CancellationToken ct)
    {
        foreach (var tracked in PendingSnapshot())
            tracked.Entity.SpoClearTouched();
        var context = new SpoSavingContext(this, Context, ct);
        for (var i = 0; i < targets.Count; i++)
        {
            var tracked = targets[i];
            var entity = tracked.Entity;
            if (entity.SpoTouched)
                throw ServerHookChangedOther(tracked);
            context.Reset(entity, tracked.IsNew, tracked.Info.ColumnProperties, tracked.Info.Slots(entity), ChangedBeforeBlock(entity));
            var outer = BeginUserCode(UserCode.Server, "OnSavingServer");
            try
            {
                if (CallsAsyncForm(async, tracked.Info, SpoHookMask.OnSavingServerAsync))
                    await entity.SpoOnSavingServerAsync(context);
                else
                    entity.SpoOnSavingServer(context);
            }
            finally
            {
                EndUserCode(outer);
            }
            entity.SpoClearTouched();
        }

        // Also the objects without a server hook, and those a server hook loaded.
        foreach (var tracked in PendingSnapshot())
            if (tracked.Entity.SpoTouched)
                throw ServerHookChangedOther(tracked);
        ThrowIfRejected(null, context);
    }

    // A sync commit that could not call an object's OnSaved or OnDeleted is refused while nothing is written yet (D-124).
    private void RefuseAsyncOnlyAfterCommitHooks()
    {
        if ((model.Hooks & (SavedHooks | DeletedHooks)) == 0)
            return;
        for (var i = 0; i < added.Count; i++)
            if (!added[i].Excluded)
                RefuseAsyncOnly(added[i], SavedHooks, SpoHookMask.OnSavedAsync, "OnSaved");
        foreach (var tracked in PendingSnapshot())
        {
            if (tracked.IsNew || tracked.Excluded)
                continue;
            if (tracked.PendingDelete)
                RefuseAsyncOnly(tracked, DeletedHooks, SpoHookMask.OnDeletedAsync, "OnDeleted");
            else if (tracked.PendingRestore || tracked.Entity.SpoHasChanges)
                RefuseAsyncOnly(tracked, SavedHooks, SpoHookMask.OnSavedAsync, "OnSaved");
        }
    }

    /// <summary>
    /// Phase 5 of a commit (D-78, D-124): <c>OnSaved</c> for every object the commit inserted or updated and <c>OnDeleted</c> for every
    /// object it deleted, once each, after the transaction committed and the objects took their committed state.
    /// </summary>
    /// <remarks>
    /// A hook that throws does not stop the others; when any threw, one <see cref="SpoAfterCommitException"/> follows with all of them.
    /// The commit's token is not observed any more (D-29).
    /// </remarks>
    private async ValueTask RunAfterCommitHooksAsync(
        bool async, List<(Tracked Tracked, long? Version, SpoChangeOperation Operation)> written, List<LinkChangeSet.Change>? links,
        SpoCommitResult result, List<(Tracked Tracked, long? Version, SpoChangeOperation Operation)>? inMemory = null,
        List<DatabaseRead>? databaseReads = null, List<Exception>? earlier = null, List<EntityMetadata>? bulkSecurityTypes = null)
    {
        var failures = earlier;
        // D-80: a client ObjectSpace takes the values its server set before any hook reads them (D-78).
        if (ServerChangesSource?.Invoke(result) is { } toApply)
            try
            {
                ApplyServerChangesCore(toApply);
            }
#pragma warning disable CA1031 // the commit stands; the failure joins the other after-commit failures (D-124)
            catch (Exception ex)
#pragma warning restore CA1031
            {
                (failures ??= []).Add(ex);
            }
        if (serverCapture is not null)
            TellServerChanges(written, ref failures);
        if (model.SecurityChangeSinks.Count > 0)
            TellSecurityChange(written, links, bulkSecurityTypes, ref failures);
        // Card P1.COLLCHG: the loaded collections follow the accept here, behind the apply and the capture like the notes below, and before the
        // hooks and events read them.
        RaiseCollectionNotes(ref failures);
        // D-135: the generated keys are announced before the hooks read them, and behind the apply and the capture, so that a handler's edit
        // is pending: neither accepted as the server's value nor told as one (card P1.GENKEY-ID).
        AnnounceGeneratedKeys(ref failures);
        // D-135, card P1.CR.2: the values the database filled are announced once what the server changes carry is captured.
        RaiseReadBackEvents(databaseReads, ref failures);
        AnnounceAfterCommitNotes(ref failures);
        var observed = ObjectSaved is not null || ObjectDeleted is not null;
        if ((model.Hooks & (SavedHooks | DeletedHooks)) == 0 && !observed && Committed is null && ObjectsChanged is null && modifiedChanged is null)
        {
            if (failures is not null)
                throw new SpoAfterCommitException(failures, result);
            return;
        }
        for (var i = 0; i < written.Count; i++)
            failures = await RunAfterCommitHookAsync(async, written[i].Tracked, written[i].Operation, observed, failures);
        if (inMemory is not null)
            for (var i = 0; i < inMemory.Count; i++)
                failures = await RunAfterCommitHookAsync(async, inMemory[i].Tracked, inMemory[i].Operation, observed, failures);

        // Committed closes the commit: what was inserted, updated and deleted, also when that is nothing.
        if (Committed is { } committedHandlers)
        {
            var (inserted, updated, removed) = (new List<SPOLiteObject>(), new List<SPOLiteObject>(), new List<SPOLiteObject>());
            for (var i = 0; i < written.Count; i++)
                (written[i].Operation switch
                {
                    SpoChangeOperation.Added => inserted,
                    SpoChangeOperation.Updated or SpoChangeOperation.Restored => updated,
                    _ => removed,
                }).Add(written[i].Tracked.Entity);
            eventArgsCreated++;
            RaiseAfterCommit(committedHandlers, new SpoCommittedEventArgs(result, inserted, updated, removed), "Committed", ref failures);
        }

        // The state events of the commit (P1.F5.7b): the objects whose delete was committed left the ObjectSpace, and IsModified
        // may have flipped. They follow the rules of the events behind a commit: every handler runs, failures join SPO1087.
        if (ObjectsChanged is { } changedHandlers)
        {
            List<SPOLiteObject>? left = null;
            for (var i = 0; i < written.Count; i++)
                if (written[i].Operation is SpoChangeOperation.Deleted or SpoChangeOperation.Purged)
                    (left ??= []).Add(written[i].Tracked.Entity);
            if (inMemory is not null)
                foreach (var accepted in inMemory)
                    if (accepted.Operation == SpoChangeOperation.Deleted)
                        (left ??= []).Add(accepted.Tracked.Entity);
            if (left is not null)
            {
                eventArgsCreated++;
                RaiseAfterCommit(changedHandlers, new SpoObjectsChangedEventArgs(SpoObjectsChangeKind.Removed, left), "ObjectsChanged", ref failures);
            }
        }
        if (ModifiedFlipped())
            RaiseAfterCommit(modifiedChanged, "ModifiedChanged", ref failures);

        if (failures is not null)
            throw new SpoAfterCommitException(failures, result);
    }

    // The hook and the event of one object behind a commit (D-78, D-79, D-124); a failure joins the others instead of stopping them.
    private async ValueTask<List<Exception>?> RunAfterCommitHookAsync(
        bool async, Tracked tracked, SpoChangeOperation operation, bool observed, List<Exception>? failures)
    {
        var deleted = operation is SpoChangeOperation.Deleted or SpoChangeOperation.Purged;
        var forms = HooksOf(tracked.Info) & (deleted ? DeletedHooks : SavedHooks);
        var entity = tracked.Entity;
        if (forms != 0)
        {
            var name = deleted ? "OnDeleted" : "OnSaved";
            // The check in front of the transaction covers every object known then; should one slip through, its hook cannot
            // be called, and that is reported with the other failures, never passed over.
            if (!async && forms == (deleted ? SpoHookMask.OnDeletedAsync : SpoHookMask.OnSavedAsync))
            {
                (failures ??= []).Add(new SpoObjectSpaceException(
                    SpoObjectSpaceException.AsyncOnlyHook, CoreMessages.ObjectSpaceAsyncOnlyHook(tracked.Info.Metadata.ClrName, name)));
            }
            else
            {
                var outer = BeginUserCode(UserCode.AfterCommit, name);
                try
                {
                    if (deleted)
                    {
                        if (CallsAsyncForm(async, tracked.Info, SpoHookMask.OnDeletedAsync)) await entity.SpoOnDeletedAsync();
                        else entity.SpoOnDeleted();
                    }
                    else if (CallsAsyncForm(async, tracked.Info, SpoHookMask.OnSavedAsync)) await entity.SpoOnSavedAsync();
                    else entity.SpoOnSaved();
                }
#pragma warning disable CA1031 // every hook runs whatever an earlier one threw; all of them are rethrown together below (D-124)
                catch (Exception ex)
#pragma warning restore CA1031
                {
                    (failures ??= []).Add(ex);
                }
                finally
                {
                    EndUserCode(outer);
                }
            }
        }

        // The event of the object right behind its own hook; it only observes (D-79).
        if (observed && (deleted ? ObjectDeleted : ObjectSaved) is { } handlers)
        {
            eventArgsCreated++;
            RaiseAfterCommit(handlers, new SpoObjectEventArgs(entity), deleted ? "ObjectDeleted" : "ObjectSaved", ref failures);
        }
        return failures;
    }

    // Card P1.F10.10: the all-tenants system ObjectSpace never holds an object.
    private void RefuseAllTenants()
    {
        if (rowScope.AllTenants)
            throw SpoObjectSpaceException.AllTenantsReadOnlyError();
    }

    // Card P1.F10.10: the security-change sinks hear of the marked types the commit wrote, once per commit, before the hooks.
    private void TellSecurityChange(List<(Tracked Tracked, long? Version, SpoChangeOperation Operation)> written, List<LinkChangeSet.Change>? links,
        List<EntityMetadata>? bulkTypes, ref List<Exception>? failures)
    {
        // The marked classes the bulk calls of a block changed (card P1.CR.15): told with the block's own commit, like the commits inside it.
        var types = bulkTypes is null ? null : new List<EntityMetadata>(bulkTypes);
        for (var i = 0; i < written.Count; i++)
            if (written[i].Tracked.Info.Metadata is { SecurityRelevant: true } type && !(types ??= []).Contains(type))
                types.Add(type);
        // Card P1.F10.11b: a link row between marked classes changes who may do what as well, even when no object row was written.
        if (links is not null)
            for (var i = 0; i < links.Count; i++)
                foreach (var end in (ReadOnlySpan<EntityMetadata>)[links[i].Link.First, links[i].Link.Second])
                    if (end.SecurityRelevant && !(types ??= []).Contains(end))
                        types.Add(end);
        if (types is null)
            return;
        var outer = BeginUserCode(UserCode.AfterCommit, "ISpoSecurityChangeSink.SecurityDataChanged");
        try
        {
            foreach (var sink in model.SecurityChangeSinks)
                try
                {
                    sink.SecurityDataChanged(Context.TenantId, types);
                }
#pragma warning disable CA1031 // every sink runs whatever an earlier one threw; all failures are rethrown together (D-124)
                catch (Exception ex)
#pragma warning restore CA1031
                {
                    (failures ??= []).Add(ex);
                }
        }
        finally
        {
            EndUserCode(outer);
        }
    }

    private static SpoObjectSpaceException ServerHookChangedOther(Tracked tracked) =>
        new(SpoObjectSpaceException.ServerHookChangedOther, CoreMessages.ObjectSpaceServerHookChangedOther(tracked.Info.Metadata.ClrName), tracked.Key);

    // The key a rejection reports: the one the object is tracked with. A new object with a string Id that is still empty has no key
    // value to read, so the empty string stands for it.
    private static SpoKeyValue KeyForReport(EntityInfo info, SPOLiteObject entity) =>
        info.HasEmptyStringKey(entity) ? new SpoKeyValue((object)string.Empty) : info.KeyOf(entity);

    // The Id is compared with the key the object is tracked with, nothing more: a loaded row may have an empty text key (written outside
    // Frelis SPO), and that object is tracked with it. A new object is never tracked with an empty key, so an Id emptied later differs.
    private static bool HasSameKey(Tracked tracked) =>
        IsKeyPending(tracked) ? IsUnsetKey(IdOf(tracked.Info, tracked.Entity))
        : tracked.Info.HasRowAccess
            ? tracked.Id.IsKeyOf(tracked.Entity)
            : tracked.Info.TryKeyOf(tracked.Entity, out var current) && current == tracked.Key;

    // D-110, before any statement. The setters do the work: a loaded or committed object's Id cannot be set
    // (SPO1072), and a new object's Id re-keys the map at once. This is the safety net behind them: a saved object's Id never changes
    // (SPO1069), a new object needs a key (SPO1065), and a new object whose Id changed without the setter re-keying it (an empty Id in
    // between) is re-keyed here, all or nothing. Then no tracked link may still hold a key a new object left (SPO1070), and no other
    // tracked object of the entity may have the new one (the duplicate error of CreateObject). A failed check changes nothing.
    private void ApplyKeyRules()
    {
        List<(Tracked Tracked, SpoKeyValue Key)>? moves = null;
        // A key that differs from the map's is a change of the Id, so it has a change bit, unless the Id was set past the setter: then the map is walked.
        foreach (var tracked in candidatesIncomplete ? [.. map.Values] : PendingSnapshot())
        {
            if (HasSameKey(tracked))
                continue;
            var (info, name) = (tracked.Info, tracked.Info.Metadata.ClrName);
            // D-135: an Id written past the setter (inside a hook) of a key the database is to give.
            if (IsKeyPending(tracked))
                throw new SpoObjectSpaceException(SpoObjectSpaceException.GeneratedKeyAssigned, CoreMessages.ObjectSpaceGeneratedKeyAssigned(name));
            var empty = info.HasEmptyStringKey(tracked.Entity); // checked first: a null string makes no key
            if (!tracked.IsNew)
                throw new SpoObjectSpaceException(SpoObjectSpaceException.IdImmutable, CoreMessages.ObjectSpaceIdImmutable(name), tracked.Key);
            if (empty)
                throw new SpoObjectSpaceException(SpoObjectSpaceException.KeyRequired, CoreMessages.ObjectSpaceKeyRequired(name));
            var current = info.KeyOf(tracked.Entity);
            if (current != tracked.Key)
                (moves ??= []).Add((tracked, current));
        }
        candidatesIncomplete = false; // every key matched or is a new object's, which moves below
        if (moves is null && retiredKeys.Count == 0)
            return;

        var oldKeys = new Dictionary<MapKey, Tracked>(retiredKeys);
        foreach (var (tracked, _) in moves ?? [])
            oldKeys[(tracked.Info.Identity, tracked.Key)] = tracked;
        // A key that another tracked object holds by now (added, created or loaded after the new object left it) is that object's key:
        // a link to it is not a link to the object that moved away.
        foreach (var tracked in map.Values)
            foreach (var reference in ReferencesOf(tracked))
                if (oldKeys.TryGetValue(reference, out var linked) && !(map.TryGetValue(reference, out var holder) && !ReferenceEquals(holder, linked)))
                    throw new SpoObjectSpaceException(
                        SpoObjectSpaceException.IdLinked, CoreMessages.ObjectSpaceIdLinked(linked.Info.Metadata.ClrName), reference.Key);
        if (moves is null)
            return;

        // A key may pass from one moving object to another (two new objects swap Ids); it may not land on one that stays.
        var moving = moves.Select(m => m.Tracked).ToHashSet();
        var taken = new HashSet<(string, SpoKeyValue)>();
        foreach (var (tracked, key) in moves)
        {
            var target = (tracked.Info.Identity, key);
            if (!taken.Add(target) || (map.TryGetValue(target, out var staying) && !moving.Contains(staying)))
                throw new ArgumentException(CoreMessages.ObjectSpaceKeyAlreadyTracked(tracked.Info.Metadata.ClrName));
        }

        foreach (var (tracked, _) in moves)
            map.Remove((tracked.Info.Identity, tracked.Key));
        foreach (var (tracked, key) in moves)
        {
            deferredCloneKeys?.Remove(tracked.Entity);
            tracked.Key = key;
            MapW[(tracked.Info.Identity, key)] = tracked;
        }
    }

    // A unique violation is on the key when the provider names exactly the key columns. When it cannot name the columns the probe
    // decides: a deleted row that holds the key means the insert could never succeed, whichever constraint the database reported first.
    private static bool IsKeyViolation(EntityInfo info, SpoUniqueViolationException violation) =>
        violation.Columns.Count == 0
        || violation.Columns.SequenceEqual(info.Table.PrimaryKey, StringComparer.OrdinalIgnoreCase);

    // One autocommit read of the row by its key (a parameter, never SQL text). If the probe itself fails, the caller keeps the
    // database's unique violation, which is true either way; the row may also change between the rollback and the probe.
    // Card P1.F6.9: after a failed multi-row insert the keys of its rows are probed in row order, as row-by-row inserts would have failed: the first
    // key that is held by a live row ends the probe (the violation stands), the first one held by a deleted row is the answer.
    private async Task<SpoKeyValue?> HeldByDeletedRowAsync(bool async, EntityInfo info, IReadOnlyList<SpoKeyValue> keys, CancellationToken ct)
    {
        try
        {
            // D-84: the soft-delete column of a hierarchy class is on its root row.
            var (table, deleted) = info.Levels is { } levels ? (levels[0].Table, Array.IndexOf(levels[0].Columns, info.IsDeletedColumn)) : (info.Table, info.IsDeletedColumn);
            foreach (var key in keys)
            {
                TraceAs(SpoTraceOperation.Get, info);
                var row = async ? await rowScope.ReadRowAsync(connection, table, key, ct) : rowScope.ReadRow(connection, table, key);
                if (row is null)
                    continue;
                if (row[deleted] is not true)
                    return null;
                // Card P1.F14.22: the key is named only to a caller who may read the deleted row, or the probe tells whether a hidden row
                // exists. A flat class's read above is filtered already; a hierarchy class read the root's table, so the class's own read
                // (its filters, the classes above it and its type condition) decides here.
                if (info.Levels is not null)
                {
                    TraceAs(SpoTraceOperation.Get, info);
                    var visible = async ? await rowScope.ReadRowAsync(connection, info.Table, key, ct) : rowScope.ReadRow(connection, info.Table, key);
                    if (visible is null)
                        return null;
                }
                return key;
            }
            return null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }

    private ISqlDialect? Dialect => remote is not null ? null : (connection as ISqlDialectProvider)?.Dialect;

    // Mapping an error never opens a connection: an error raised before the open (a failed open, P1.F9.1b) came from no statement.
    private ISqlDialect? OpenedDialect => (opened as ISqlDialectProvider)?.Dialect;

    // The typed lock or transient error for a provider exception, or null: for another error, and for one that is typed already (a call a
    // hook made mapped it on its way out).
    private Exception? LockError(Exception exception)
    {
        if (exception is SpoTransientLockException or SpoLockConflictException or SpoTransientException)
            return null;
        var mapped = OpenedDialect?.MapLockError(exception) ?? OpenedDialect?.MapTransientError(exception);
        if (mapped is SpoLockTimeoutException)
            SpoMetrics.NoteLockTimeout(model.Provider.Name, model.DataLayerName); // card P1.F23.3
        if (mapped is SpoTransientException && opened is { } lost && lost is not IApplicationTransactionConnection { InApplicationTransaction: true })
            (RootSpace.rare ??= new()).LostConnection = lost;
        return mapped;
    }

    // Typed already or still the provider's own; unlike LockError it counts nothing.
    private bool IsLockTimeout(Exception exception) =>
        exception is SpoLockTimeoutException || OpenedDialect?.MapLockError(exception) is SpoLockTimeoutException;

    // D-84: table is the real table of a hierarchy class's level the statement went to; the class named is always the saved object's.
    private SpoConstraintViolationException? MapViolation(Exception ex, EntityInfo? info, Abstractions.Schema.SchemaTable? table = null)
    {
        var dialect = OpenedDialect;
        table ??= info?.Table;
        var violation = dialect?.MapConstraintViolation(ex, table?.Name, info?.Metadata.ClrName, table?.PrimaryKey);
        return violation switch
        {
            SpoUniqueViolationException when table is not null => WithModelIndex(violation, table),
            // P1.F10.2: a database that names no foreign key (SQLite) gets the model's name when the table has only one. A delete never
            // gets here for a key of the model: the delete guard refuses a referenced row first (D-83).
            SpoForeignKeyViolationException { Constraint: null } foreignKey when table is { ForeignKeys: [{ Name: { } name }] } =>
                foreignKey.WithConstraint(name),
            _ => violation,
        };
    }

    // D-130: a unique violation names the index of the model it hit and that index's columns, whatever the database reported: some
    // report the index name (PostgreSQL, SQL Server), SQLite the columns. The names come from the model, never from a value.
    private static SpoConstraintViolationException WithModelIndex(SpoConstraintViolationException violation, Abstractions.Schema.SchemaTable table)
    {
        Abstractions.Schema.SchemaIndex? hit = null;
        foreach (var index in table.Indexes)
        {
            if (!index.IsUnique)
                continue;
            if (violation.Constraint is { } name ? string.Equals(index.Name, name, StringComparison.OrdinalIgnoreCase)
                : violation.Columns.Count > 0 && violation.Columns.SequenceEqual(index.Columns, StringComparer.OrdinalIgnoreCase))
            {
                hit = index;
                break;
            }
        }
        // Neither a name nor columns (SQL Server reports the index only in its message, and the dialect knows only the names of the
        // convention): the index of this table whose name the database's message quotes. Only a name of the model is ever taken from it.
        if (hit is null && violation.Constraint is null && violation.Columns.Count == 0 && violation.InnerException?.Message is { } message)
        {
            foreach (var index in table.Indexes)
            {
                if (index.IsUnique && message.Contains("'" + index.Name + "'", StringComparison.Ordinal))
                {
                    hit = index;
                    break;
                }
            }
        }
        return hit is null ? violation : violation.WithIndex(hit.Name, hit.Columns);
    }

    // LINQ's results for the column's type: Sum of nothing is zero; Min, Max and Average of nothing are null for a nullable column
    // and an error otherwise. An integer Sum that does not fit the column's type throws OverflowException, as LINQ does (S-05b1).
    private static object? Aggregated(Abstractions.Metadata.PropertyMetadata property, QueryTerminal terminal, object? stored) =>
        Aggregated(property.ClrType, property.IsNullable, terminal, stored);

    private static object? Aggregated(Type clrType, bool isNullable, QueryTerminal terminal, object? stored)
    {
        if (clrType == typeof(decimal) && terminal is QueryTerminal.Sum or QueryTerminal.Average)
        {
            // The provider returns an exact decimal (Average from SUM and COUNT, D-67); a sum of nothing is 0, an average of nothing is empty.
            if (stored is not null)
                return Convert.ToDecimal(stored, CultureInfo.InvariantCulture);
            return terminal == QueryTerminal.Sum ? 0m : isNullable ? null : throw new InvalidOperationException(CoreMessages.QuerySequenceEmpty);
        }
        if (terminal == QueryTerminal.Sum)
        {
            if (clrType == typeof(double))
                return stored is null ? 0d : Convert.ToDouble(stored, CultureInfo.InvariantCulture);
            var integer = stored is null ? 0L : Convert.ToInt64(stored, CultureInfo.InvariantCulture);
            // Boxed per type on its own: a conditional would widen both branches to long.
            if (clrType == typeof(int))
                return checked((int)integer);
            return integer;
        }
        if (stored is null)
            return isNullable ? null : throw new InvalidOperationException(CoreMessages.QuerySequenceEmpty);
        return terminal == QueryTerminal.Average ? Convert.ToDouble(stored, CultureInfo.InvariantCulture) : stored;
    }

    private IReadOnlyList<Tracked> Ordered(IReadOnlyList<Tracked> rows, bool targetsFirst) =>
        SaveOrder.Sort(rows, static t => (t.Info.Identity, t.Key), ReferencesOf, targetsFirst, HasReferences);

    // The order of the inserts: the rows of a cycle of references come last, from firstInCycle on (D-83).
    private IReadOnlyList<Tracked> OrderedInserts(IReadOnlyList<Tracked> rows, out int firstInCycle) =>
        SaveOrder.SortInserts(rows, static t => (t.Info.Identity, t.Key), ReferencesOf, t => ReferencesOf(t, requiredOnly: true), HasReferences, out firstInCycle);

    private static bool HasReferences(Tracked tracked)
    {
        var associations = tracked.Info.Metadata.Associations;
        for (var i = 0; i < associations.Count; i++)
            if (associations[i].Kind == AssociationKind.Reference)
                return true;
        return false;
    }

    // The rows an entity refers to through its reference navigations, found by their foreign-key values; a null foreign key refers to nothing.
    private IEnumerable<(string Entity, SpoKeyValue Key)> ReferencesOf(Tracked tracked) => ReferencesOf(tracked, requiredOnly: false);

    private IEnumerable<(string Entity, SpoKeyValue Key)> ReferencesOf(Tracked tracked, bool requiredOnly)
    {
        object?[]? current = null;
        foreach (var association in tracked.Info.Metadata.Associations.Where(a => a.Kind == AssociationKind.Reference))
        {
            var target = model.FindEntity(association.TargetClrType);
            if (target is null)
                continue;
            // Only the references that cannot be null: the ones an insert cannot leave empty.
            if (requiredOnly && association.ForeignKeyFieldNumbers.Any(n => tracked.Info.Metadata.Properties.FirstOrDefault(p => p.Number == n) is not { IsNullable: false }))
                continue;
            // D-135: a target whose key is pending is named by its placeholder; its Id, 0, names nothing.
            if (pendingKeys is { Count: > 0 } && HeldTarget(association, tracked.Entity) is { } held && pendingKeys.TryGetValue(held, out var pendingKey))
            {
                yield return (target.Identity, pendingKey);
                continue;
            }
            var values = new List<object>();
            foreach (var number in association.ForeignKeyFieldNumbers)
            {
                var column = tracked.Info.FindColumnByNumber(number);
                var value = column < 0 ? null : (current ??= tracked.Info.ReadValues(tracked.Entity))[column];
                if (value is null)
                    break;
                values.Add(value);
            }
            if (values.Count == association.ForeignKeyFieldNumbers.Count)
                yield return (target.Identity, new SpoKeyValue([.. values]));
        }
    }

    // A readable entity: an abstract class of a hierarchy passes (it is queried and keyed); CreateObject checks the factory itself.
    private EntityInfo InfoFor(Type type)
    {
        var info = model.FindEntity(type);
        if (info is null || !info.IsReadable)
            throw new SpoObjectSpaceException(
                SpoObjectSpaceException.EntityNotInModel, CoreMessages.ObjectSpaceEntityNotInModel(type.Name));
        return info;
    }

    private void ThrowIfDiscarded()
    {
        if (discarded)
            throw new SpoObjectSpaceException(SpoObjectSpaceException.Discarded, CoreMessages.ObjectSpaceDiscarded);
    }

    // What a call on the ObjectSpace does, for the rules on calls from hooks (D-123).
    private enum CallKind
    {
        Read,
        Change,
        Commit,
    }

    // The user code that runs inside a call of this ObjectSpace, for the same rules.
    private enum UserCode
    {
        None,
        Passes, // OnSaving and OnDeleting: no transaction is open
        Server, // OnSavingServer: inside the transaction
        Loading, // OnLoading: a row is being read, so nothing may be called
        Loaded, // OnLoaded and ObjectLoaded: the rows of the statement are read; reads are allowed, a lazy load among them (D-83)
        AfterCommit, // OnSaved and OnDeleted: the commit is done
        Outcome, // CommitFailed and CommitCancelled: the attempt is over, state may be read
    }

    private UserCode userCode;
    private string? userCodeName;
    private int callDepth; // the calls that are running: the outer one and those its hooks made
    private int userCodeCallDepth; // callDepth when the innermost hook started

    // The state of the running calls and of the user code they run is kept on the root of a tree of nested ObjectSpaces (card P1.F5b.3).
    private (UserCode Code, string? Name, int CallDepth) BeginUserCode(UserCode code, string name)
    {
        var tree = RootSpace;
        var outer = (tree.userCode, tree.userCodeName, tree.userCodeCallDepth);
        tree.userCodeDepth++;
        (tree.userCode, tree.userCodeName, tree.userCodeCallDepth) = (code, name, tree.callDepth);
        return outer;
    }

    private void EndUserCode((UserCode Code, string? Name, int CallDepth) outer)
    {
        var tree = RootSpace;
        (tree.userCode, tree.userCodeName, tree.userCodeCallDepth) = outer;
        tree.userCodeDepth--;
    }

    /// <summary>
    /// Starts a call. Returns false for the call this ObjectSpace is now in, and true for a call made while it is in one already: a call a
    /// hook of the running call makes and may make (D-123). <see cref="Leave"/> gets the result back.
    /// </summary>
    /// <remarks>
    /// A tree of nested ObjectSpaces is used by one thread at a time (D-82, card P1.F5b.3): while a call runs anywhere in it, a call on any
    /// ObjectSpace of the tree is refused with SPO1010 unless a hook is running and nothing below that hook is, and then the rules of the
    /// hook apply, whichever ObjectSpace of the tree it calls. A call from a property getter, a provider callback or another thread while
    /// rows are read or written is never taken for a hook's. The ObjectSpace cannot tell a hook's call from another thread's call made
    /// while the hook runs; one thread per tree is the contract.
    /// </remarks>
    private bool Enter(CallKind kind, string call, bool allowDiscarded = false)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        for (var space = this; space is not null; space = space.parent)
        {
            // What an ancestor holds after an uncertain commit cannot be trusted either.
            if (!allowDiscarded)
                space.ThrowIfDiscarded();
            // D-86: while a block runs, the ObjectSpace belongs to the flow that runs it; a call from any other flow is concurrent use.
            if (space.block is { } running && !ReferenceEquals(space.blockFlow?.Value, running.Flow))
                throw new SpoObjectSpaceException(SpoObjectSpaceException.ConcurrentUse, CoreMessages.ObjectSpaceConcurrentUse);
        }

        var tree = RootSpace;
        if (Interlocked.CompareExchange(ref tree.treeBusy, 1, 0) != 0)
        {
            if (Volatile.Read(ref tree.userCodeDepth) == 0 || tree.callDepth != tree.userCodeCallDepth)
                throw new SpoObjectSpaceException(SpoObjectSpaceException.ConcurrentUse, CoreMessages.ObjectSpaceConcurrentUse);
            var allowed = tree.userCode switch
            {
                // What OnSaved and OnDeleted change waits for the next commit (D-124).
                UserCode.Passes or UserCode.AfterCommit => kind != CallKind.Commit,
                UserCode.Server or UserCode.Outcome or UserCode.Loaded => kind == CallKind.Read,
                _ => false,
            };
            // A nested ObjectSpace whose changes are being merged into its parent takes no call at all.
            if (!allowed || merging)
                throw new SpoObjectSpaceException(SpoObjectSpaceException.HookCallRefused, CoreMessages.ObjectSpaceHookCallRefused(call, tree.userCodeName ?? string.Empty));
        }

        if (tree.callDepth == 0 && (tree.rare?.LostConnection is not null || tree.HasClosedConnection))
            RunSynchronously(tree.ReleaseLostConnectionAsync(false));
        DropStaleBorrow(tree);

        tree.callDepth++;
        if (busy == 0)
        {
            Volatile.Write(ref busy, 1);
            if (SpoActivities.Source.HasListeners())
                StartOperationSpan(call); // card P1.F23.2: one check while nobody listens
            return false;
        }

        // A call a hook makes is its own call: it does not inherit the read-only scope of the query whose rows the hook belongs to,
        // nor the rule of a cascade's own read.
        (outerReadOnlyRows ??= new()).Push((readOnlyRows, cascadeRead));
        (readOnlyRows, cascadeRead) = (null, false);
        return true;
    }

    private Stack<(Dictionary<(string Entity, SpoKeyValue Key), SPOLiteObject>? Rows, bool CascadeRead)>? outerReadOnlyRows;

    private void Leave(bool nested)
    {
        var tree = RootSpace;
        tree.callDepth--;
        if (nested)
            (readOnlyRows, cascadeRead) = outerReadOnlyRows!.Pop(); // Safe: Enter pushed for every nested call.
        else
        {
            EndOperationSpan();
            EndCall();
            Volatile.Write(ref busy, 0);
        }
        if (tree.callDepth == 0)
            Interlocked.Exchange(ref tree.treeBusy, 0);
    }
}
