using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.ObjectSpace;

// The non-persistent ObjectSpace (D-112, card P1.F5b.5): an ObjectSpace that holds any objects, persistent classes included, and never writes.
// It is the same class as a child, with the link as its parent for reads: a query or a key lookup copies what the linked ObjectSpace holds and
// reads the rest through the root's connection (or remote seam) with the chain rule, so nothing is evaluated on the client. Unlike a child it
// merges nothing into the link: its commit accepts the changes in memory and stops there. Without a link it has no database at all.
internal sealed partial class SpoObjectSpace
{
    // True for a non-persistent ObjectSpace, linked or not. For a linked one `parent` is the link, which the chain reads walk; the public
    // Parent and IsNested say "none", because nothing here is nested in the link.
    private bool inMemorySpace;
    // Linked non-persistent spaces can outlive their link and are not in its child list.
    private int linkedConnectionBorrowers;

    public bool IsNonPersistent => inMemorySpace;

    // The ObjectSpace without a link: the model has no connection to give it. It has the execution context it is given (card P1.F5b.7), the empty
    // one without: the tenant and the company of the objects it makes come from it, as for a persistent ObjectSpace.
    internal SpoObjectSpace(SpoModel model, bool nonPersistent, ISpoExecutionContext? context = null)
        : this(model, null, context, null, NoLinkOpener.Instance)
    {
        inMemorySpace = nonPersistent;
    }

    // The ObjectSpace linked to another one: it shares its model, context instance, options and remote seam, as a child does, and reads through
    // the root's connection, which it never disposes or releases.
    private SpoObjectSpace(SpoObjectSpace link, bool nonPersistent)
        : this(link.Model, null, link.Context, link.Options, link.remote is null ? new LinkOpener(link) : RemoteOpener.Instance,
            link.IsSystem, link.SystemReason)
    {
        inMemorySpace = nonPersistent;
        parent = link;
        remote = link.remote;
        RemoteSession = link.RemoteSession;
        RunningSide = link.RunningSide;
        RevealsRowsOf = link.RevealsRowsOf;
        IsBrowserHost = link.IsBrowserHost;
        KeyedLoad = link.KeyedLoad;
    }

    public ISpoObjectSpace CreateNonPersistentObjectSpace()
    {
        var nested = Enter(CallKind.Read, "CreateNonPersistentObjectSpace");
        try
        {
            return new SpoObjectSpace(this, nonPersistent: true);
        }
        finally
        {
            Leave(nested);
        }
    }

    // Whether the ObjectSpace this one reads through is gone. The connection of a linked ObjectSpace is the link's, so it cannot be used then.
    private bool LinkGone => inMemorySpace && parent is { disposed: true };

    // The first statement of a read that goes through the link, or past what this ObjectSpace holds: a disposed link is a typed error, and the
    // objects already held stay usable.
    private void CheckLink()
    {
        if (LinkGone)
            throw new SpoObjectSpaceException(SpoObjectSpaceException.NonPersistentLinkDisposed, CoreMessages.NonPersistentLinkDisposed);
    }

    // The root's connection, lent to a linked non-persistent ObjectSpace; a disposed link is an error before the connection is touched.
    private sealed class LinkOpener(SpoObjectSpace link) : ISpoConnectionOpener
    {
        public ISpoConnection Open()
        {
            if (link.disposed)
                throw new SpoObjectSpaceException(SpoObjectSpaceException.NonPersistentLinkDisposed, CoreMessages.NonPersistentLinkDisposed);
            var root = link.RootSpace;
            var opened = root.connection;
            root.linkedConnectionBorrowers++;
            return opened;
        }

        public async ValueTask<ISpoConnection> OpenAsync(CancellationToken cancellationToken)
        {
            if (link.disposed)
                throw new SpoObjectSpaceException(SpoObjectSpaceException.NonPersistentLinkDisposed, CoreMessages.NonPersistentLinkDisposed);
            var root = link.RootSpace;
            await root.EnsureOpenAsync(true, cancellationToken);
            var opened = root.connection;
            root.linkedConnectionBorrowers++;
            return opened;
        }

        public void Release()
        {
        }
    }

    // What an ObjectSpace without a link holds as its connection source: every path that would reach a database fails closed here.
    private sealed class NoLinkOpener : ISpoConnectionOpener
    {
        public static NoLinkOpener Instance { get; } = new();

        public ISpoConnection Open() => throw NoLink();

        public ValueTask<ISpoConnection> OpenAsync(CancellationToken cancellationToken) => throw NoLink();

        public void Release()
        {
        }

        private static SpoObjectSpaceException NoLink() => new(SpoObjectSpaceException.NonPersistentNoLink, CoreMessages.NonPersistentNoLink);
    }

    /// <summary>
    /// The commit of a non-persistent ObjectSpace (card P1.F5b.5): the saving passes run with <c>IsInMemoryCommit</c>, then every change is
    /// accepted in memory and the hooks behind a commit run. No statement is sent, no number is assigned, no server hook or write gate runs,
    /// and nothing reaches the linked ObjectSpace.
    /// </summary>
    private async Task<SpoCommitResult> CommitInMemoryAsync(bool async, CancellationToken ct)
    {
        var nested = Enter(CallKind.Commit, "CommitChanges");
        var committed = false;
        var phase = SpoCommitPhase.Preparing;
        LastCommitWasCancelled = false;
        try
        {
            // No database call, so a sync commit runs in a browser too; the async flag only decides which hook forms are called.
            ct = BeginCall(nested, ct, async: true, "CommitChangesAsync");
            if (RootSpace.readAuditState?.Owed is not null)
                await PayMemoryCommitReadAuditAsync(async, ct).ConfigureAwait(false);
            ApplyKeyRules();
            if (Committing is not null)
            {
                RaiseCommitting();
                ApplyKeyRules();
            }
            phase = SpoCommitPhase.Saving;
            if (await RunSavingPassesAsync(async, ct))
                ApplyKeyRules();
            if (RootSpace.readAuditState?.Owed is not null)
                await PayMemoryCommitReadAuditAsync(async, ct).ConfigureAwait(false);
            Checkpoint(ct);
            if (!async)
                RefuseAsyncOnlyAfterCommitHooks();

            // Nothing below can fail: the changes become the committed state, as after a commit that wrote them (D-106, D-110).
            phase = SpoCommitPhase.Writing;
            var accepted = AcceptNonPersistent(everything: true) ?? [];
            List<Tracked>? left = null;
            foreach (var (tracked, _, operation) in accepted)
                if (operation == SpoChangeOperation.Deleted && model.Links.Count > 0)
                    (left ??= []).Add(tracked);
            if (linkChanges is not null || left is not null)
                AfterLinksCommitted(linkChanges?.All().ToList(), left);
            if (excluded is null)
                addedObjects?.Clear();
            else
                added.RemoveAll(static t => !t.IsNew);
            retiredKeys.Clear();
            PruneMovedReferences();
            cascaded = null;
            ReleasedFiles = null;
            PruneCandidates();
            committed = true;
            await RunInMemoryCommittedAsync(async, accepted);
            return SpoCommitResult.Empty;
        }
        catch (Exception failure) when (!committed)
        {
            LastCommitWasCancelled = IsCancellation(failure);
            RaiseCommitOutcome(failure, LastCommitWasCancelled, phase);
            throw;
        }
        finally
        {
            EndExclusion();
            objectChanges = null;
            Leave(nested);
        }
    }

    // The hooks and events behind an in-memory commit: OnSaved or OnDeleted and the object's event, then Committed with what was inserted,
    // updated and deleted, ObjectsChanged for the objects that left, and ModifiedChanged. Every handler runs; failures join SPO1087.
    private async ValueTask RunInMemoryCommittedAsync(bool async, List<(Tracked Tracked, long? Version, SpoChangeOperation Operation)> accepted)
    {
        List<Exception>? failures = null;
        RaiseCollectionNotes(ref failures);
        var observed = ObjectSaved is not null || ObjectDeleted is not null;
        foreach (var (tracked, _, operation) in accepted)
            failures = await RunAfterCommitHookAsync(async, tracked, operation, observed, failures);

        if (Committed is { } committedHandlers)
        {
            var (inserted, updated, removed) = (new List<SPOLiteObject>(), new List<SPOLiteObject>(), new List<SPOLiteObject>());
            foreach (var (tracked, _, operation) in accepted)
                (operation switch
                {
                    SpoChangeOperation.Added => inserted,
                    SpoChangeOperation.Updated or SpoChangeOperation.Restored => updated,
                    _ => removed,
                }).Add(tracked.Entity);
            eventArgsCreated++;
            RaiseAfterCommit(committedHandlers, new SpoCommittedEventArgs(SpoCommitResult.Empty, inserted, updated, removed), "Committed", ref failures);
        }

        if (ObjectsChanged is { } changedHandlers)
        {
            List<SPOLiteObject>? gone = null;
            foreach (var (tracked, _, operation) in accepted)
                if (operation is SpoChangeOperation.Deleted or SpoChangeOperation.Purged)
                    (gone ??= []).Add(tracked.Entity);
            if (gone is not null)
            {
                eventArgsCreated++;
                RaiseAfterCommit(changedHandlers, new SpoObjectsChangedEventArgs(SpoObjectsChangeKind.Removed, gone), "ObjectsChanged", ref failures);
            }
        }
        if (ModifiedFlipped())
            RaiseAfterCommit(modifiedChanged, "ModifiedChanged", ref failures);

        if (failures is not null)
            throw new SpoAfterCommitException(failures, SpoCommitResult.Empty);
    }
}
