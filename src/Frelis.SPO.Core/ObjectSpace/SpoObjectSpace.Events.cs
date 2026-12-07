using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.ObjectSpace;

namespace Frelis.SPO.Core.ObjectSpace;

// The commit events (P1.F5.7, D-79): standard .NET events per ObjectSpace, raised on the phases the hooks of step F4 run on.
// An event without subscribers allocates no arguments; the handlers run on the thread the commit runs on.
internal sealed partial class SpoObjectSpace
{
    public event EventHandler<SpoCommittingEventArgs>? Committing;

    public event EventHandler<SpoObjectSavingEventArgs>? ObjectSaving;

    public event EventHandler<SpoObjectDeletingEventArgs>? ObjectDeleting;

    public event EventHandler<SpoObjectEventArgs>? ObjectSaved;

    public event EventHandler<SpoObjectEventArgs>? ObjectDeleted;

    public event EventHandler<SpoCommittedEventArgs>? Committed;

    public event EventHandler<SpoBulkExecutedEventArgs>? BulkExecuted;

    public event EventHandler<SpoCommitFailedEventArgs>? CommitFailed;

    public event EventHandler<SpoCommitCancelledEventArgs>? CommitCancelled;

    // ---- change and state events (P1.F5.7b) ----

    public event EventHandler<SpoObjectChangedEventArgs>? ObjectChanged;

    public event EventHandler<SpoObjectsChangedEventArgs>? ObjectsChanged;

    public event EventHandler<SpoObjectEventArgs>? ObjectLoaded;

    public event EventHandler? RollingBack;

    public event EventHandler? RolledBack;

    public event EventHandler<SpoObjectEventArgs>? ObjectReloaded;

    public event EventHandler? Refreshing;

    public event EventHandler<SpoRefreshedEventArgs>? Refreshed;

    public event EventHandler<SpoNestedCommittingEventArgs>? NestedCommitting;

    public event EventHandler<SpoNestedCommittedEventArgs>? NestedCommitted;

    private EventHandler? modifiedChanged;
    private bool lastModified; // what IsModified was when ModifiedChanged was last raised; kept only while the event has a subscriber

    // Without a subscriber nothing is tracked for the event; the first subscriber starts from the state of that moment.
    public event EventHandler? ModifiedChanged
    {
        add
        {
            if (modifiedChanged is null)
                lastModified = IsModifiedCore();
            modifiedChanged += value;
        }
        remove => modifiedChanged -= value;
    }

    // What changed in the set of objects during the running call, in order; collected only while ObjectsChanged has a subscriber.
    private List<(SpoObjectsChangeKind Kind, SPOLiteObject Object)>? objectChanges;

    private void Note(SpoObjectsChangeKind kind, SPOLiteObject obj)
    {
        if (ObjectsChanged is not null)
            (objectChanges ??= []).Add((kind, obj));
    }

    /// <summary>
    /// The change notification of a setter (D-79): the first step, without values. The first change of an unmodified ObjectSpace
    /// flips <c>IsModified</c>; the values are asked for only when <c>ObjectChanged</c> has a subscriber.
    /// </summary>
    bool ISpoObjectOwner.OnObjectChanged(SPOLiteObject entity, string propertyName)
    {
        if (ObjectChanged is not null)
            return true;
        NoteModified();
        return false;
    }

    void ISpoObjectOwner.OnObjectChanged(SPOLiteObject entity, string propertyName, object? oldValue, object? newValue)
    {
        eventArgsCreated++;
        ObjectChanged?.Invoke(this, new SpoObjectChangedEventArgs(entity, propertyName, oldValue, newValue));
        NoteModified();
    }

    // A change that can only make the ObjectSpace modified: no scan.
    private void NoteModified()
    {
        if (modifiedChanged is not { } handler || lastModified)
            return;
        lastModified = true;
        handler(this, EventArgs.Empty);
    }

    /// <summary>Whether <c>IsModified</c> flipped since the event was last raised; the caller raises it.</summary>
    private bool ModifiedFlipped()
    {
        if (modifiedChanged is null)
            return false;
        var now = IsModifiedCore();
        if (now == lastModified)
            return false;
        lastModified = now;
        return true;
    }

    /// <summary>
    /// Raises what the running call changed: <c>ObjectsChanged</c>, one event per kind in the order the kinds first occurred, then
    /// <c>ModifiedChanged</c> when <c>IsModified</c> flipped. Inside a call the handlers may read state only; their exceptions pass
    /// to the caller of the call, and the change they report has already happened.
    /// </summary>
    private void RaiseStateChanges(bool insideCall = true)
    {
        if (objectChanges is { } changes)
        {
            objectChanges = null;
            if (ObjectsChanged is { } handler)
            {
                var done = new List<SpoObjectsChangeKind>(4);
                foreach (var (kind, _) in changes)
                {
                    if (done.Contains(kind))
                        continue;
                    done.Add(kind);
                    var objects = new List<SPOLiteObject>();
                    foreach (var change in changes)
                        if (change.Kind == kind)
                            objects.Add(change.Object);
                    eventArgsCreated++;
                    Notify(handler, new SpoObjectsChangedEventArgs(kind, objects), "ObjectsChanged", insideCall);
                }
            }
        }

        if (ModifiedFlipped())
            Notify(modifiedChanged, "ModifiedChanged", insideCall);
    }

    // A state event raised inside a call: the handler runs as user code that may read the ObjectSpace and nothing else.
    private void Notify<TArgs>(EventHandler<TArgs>? handler, TArgs args, string name, bool insideCall = true)
        where TArgs : EventArgs
    {
        if (handler is null)
            return;
        if (!insideCall)
        {
            handler(this, args);
            return;
        }
        var outer = BeginUserCode(UserCode.Outcome, name);
        try
        {
            handler(this, args);
        }
        finally
        {
            EndUserCode(outer);
        }
    }

    private void Notify(EventHandler? handler, string name, bool insideCall = true)
    {
        if (handler is null)
            return;
        if (!insideCall)
        {
            handler(this, EventArgs.Empty);
            return;
        }
        var outer = BeginUserCode(UserCode.Outcome, name);
        try
        {
            handler(this, EventArgs.Empty);
        }
        finally
        {
            EndUserCode(outer);
        }
    }

    // ObjectLoaded behind OnLoaded, with the rules of a load hook: no call of the ObjectSpace, and a handler that throws fails the load.
    private void RaiseObjectLoaded(SPOLiteObject entity)
    {
        if (ObjectLoaded is not { } handler)
            return;
        eventArgsCreated++;
        var outer = BeginUserCode(UserCode.Loaded, "ObjectLoaded");
        try
        {
            handler(this, new SpoObjectEventArgs(entity));
        }
        catch
        {
            entity.SpoDetach();
            throw;
        }
        finally
        {
            EndUserCode(outer);
        }
    }

    private List<Tracked>? excluded; // the objects Committing left out of the running attempt
    private int eventArgsCreated;

    /// <summary>How many event-argument objects this ObjectSpace has created; stays 0 while no event has a subscriber.</summary>
    internal int EventArgsCreated => eventArgsCreated;

    /// <summary>Dispose lets go of every subscriber, so a disposed ObjectSpace keeps no view or service alive.</summary>
    private void ClearEventHandlers()
    {
        Committing = null;
        ObjectSaving = null;
        ObjectDeleting = null;
        ObjectSaved = null;
        ObjectDeleted = null;
        Committed = null;
        BulkExecuted = null;
        CommitFailed = null;
        CommitCancelled = null;
        ObjectChanged = null;
        ObjectsChanged = null;
        ObjectLoaded = null;
        RollingBack = null;
        RolledBack = null;
        ObjectReloaded = null;
        Refreshing = null;
        Refreshed = null;
        NestedCommitting = null;
        NestedCommitted = null;
        modifiedChanged = null;
        objectChanges = null;
    }

    /// <summary>
    /// Phase 1: <c>Committing</c>, also with nothing pending. A handler may create and delete objects like <c>OnSaving</c> (D-123)
    /// and may exclude objects from this attempt; a handler that throws fails the commit before anything is written.
    /// </summary>
    private void RaiseCommitting()
    {
        if (Committing is not { } handler)
            return;
        var pending = new List<SPOLiteObject>(added.Count);
        for (var i = 0; i < added.Count; i++)
            pending.Add(added[i].Entity);
        foreach (var tracked in PendingSnapshot())
            if (!tracked.IsNew && !tracked.Settled && IsPending(tracked)) // a delete the running block has written is not this commit's
                pending.Add(tracked.Entity);
        var args = new SpoCommittingEventArgs(pending, Exclude);
        eventArgsCreated++;
        var outer = BeginUserCode(UserCode.Passes, "Committing");
        try
        {
            handler(this, args);
        }
        finally
        {
            EndUserCode(outer);
            args.Close();
        }
    }

    private void Exclude(SPOLiteObject obj)
    {
        var tracked = TrackedOf(obj);
        if (tracked.Excluded)
            return;
        tracked.Excluded = true;
        (excluded ??= []).Add(tracked);
    }

    /// <summary>The exclusion holds for one attempt: the next commit takes the objects again.</summary>
    private void EndExclusion()
    {
        if (excluded is null)
            return;
        foreach (var tracked in excluded)
            tracked.Excluded = false;
        excluded = null;
    }

    /// <summary>Whether the commit has anything left to write behind an exclusion: with nothing left it opens no transaction.</summary>
    private bool HasWork()
    {
        if (linkChanges is { Count: > 0 })
            return true;
        for (var i = 0; i < added.Count; i++)
            if (!added[i].SkipsDatabase)
                return true;
        foreach (var tracked in PendingSnapshot())
            if (!tracked.IsNew && !tracked.SkipsDatabase && IsPending(tracked))
                return true;
        return false;
    }

    private void RaiseObjectSaving(ref SpoObjectSavingEventArgs? args, SPOLiteObject entity, SpoSavingContext context)
    {
        if (ObjectSaving is not { } handler)
            return;
        if (args is null)
        {
            args = new SpoObjectSavingEventArgs();
            eventArgsCreated++;
        }
        args.Reset(entity, context);
        var outer = BeginUserCode(UserCode.Passes, "ObjectSaving");
        try
        {
            handler(this, args);
        }
        finally
        {
            EndUserCode(outer);
        }
    }

    private void RaiseObjectDeleting(ref SpoObjectDeletingEventArgs? args, SPOLiteObject entity, SpoDeletingContext context)
    {
        if (ObjectDeleting is not { } handler)
            return;
        if (args is null)
        {
            args = new SpoObjectDeletingEventArgs();
            eventArgsCreated++;
        }
        args.Reset(entity, context);
        var outer = BeginUserCode(UserCode.Passes, "ObjectDeleting");
        try
        {
            handler(this, args);
        }
        finally
        {
            EndUserCode(outer);
        }
    }

    /// <summary>
    /// Phase 5: an event behind the commit. Every handler runs whatever an earlier one threw; the failures join the hooks' failures
    /// in the one <see cref="SpoAfterCommitException"/> (D-124).
    /// </summary>
    private void RaiseAfterCommit<TArgs>(EventHandler<TArgs>? handlers, TArgs args, string name, ref List<Exception>? failures)
        where TArgs : EventArgs
    {
        if (handlers is null)
            return;
        foreach (var handler in handlers.GetInvocationList())
        {
            var outer = BeginUserCode(UserCode.AfterCommit, name);
            try
            {
                // Safe: an invocation list of an EventHandler<TArgs> holds delegates of that type.
                ((EventHandler<TArgs>)handler)(this, args);
            }
#pragma warning disable CA1031 // every handler runs whatever an earlier one threw; all failures are rethrown together (D-124)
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

    private void RaiseAfterCommit(EventHandler? handlers, string name, ref List<Exception>? failures)
    {
        if (handlers is null)
            return;
        foreach (var handler in handlers.GetInvocationList())
        {
            var outer = BeginUserCode(UserCode.AfterCommit, name);
            try
            {
                // Safe: an invocation list of an EventHandler holds delegates of that type.
                ((EventHandler)handler)(this, EventArgs.Empty);
            }
#pragma warning disable CA1031 // every handler runs whatever an earlier one threw; all failures are rethrown together (D-124)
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

    /// <summary>
    /// A commit attempt that did not commit: <c>CommitCancelled</c> for the cancellation of this call, <c>CommitFailed</c> for
    /// everything else, never both. The handlers may read state only; what they throw is not passed on, because the caller must
    /// get the commit's own exception.
    /// </summary>
    private void RaiseCommitOutcome(Exception failure, bool cancelled, SpoCommitPhase phase)
    {
        Delegate? handlers = cancelled ? CommitCancelled : CommitFailed;
        if (handlers is null)
            return;
        EventArgs args = cancelled ? new SpoCommitCancelledEventArgs(phase) : new SpoCommitFailedEventArgs(failure, phase);
        eventArgsCreated++;
        foreach (var handler in handlers.GetInvocationList())
        {
            var outer = BeginUserCode(UserCode.Outcome, cancelled ? "CommitCancelled" : "CommitFailed");
            try
            {
                if (cancelled)
                    ((EventHandler<SpoCommitCancelledEventArgs>)handler)(this, (SpoCommitCancelledEventArgs)args);
                else
                    ((EventHandler<SpoCommitFailedEventArgs>)handler)(this, (SpoCommitFailedEventArgs)args);
            }
#pragma warning disable CA1031 // a handler's exception must not replace the commit's own, which the caller is about to get
            catch (Exception)
#pragma warning restore CA1031
            {
            }
            finally
            {
                EndUserCode(outer);
            }
        }
    }
}
