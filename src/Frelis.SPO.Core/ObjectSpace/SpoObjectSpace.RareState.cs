using System.Diagnostics;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;

namespace Frelis.SPO.Core.ObjectSpace;

// State only some ObjectSpaces ever need (cards P1.F6.A10 and P1.F26.48): a new ObjectSpace per call is the web and middle-tier pattern,
// so these are kept behind one reference that is made when one of them is first set. Each was a field of its own and every ObjectSpace
// paid for it. The members below stand for those fields; setting one to null makes nothing.
internal sealed partial class SpoObjectSpace
{
    private sealed class RareState
    {
        public Activity? OperationSpan;
        public Dictionary<SPOLiteObject, SpoKeyValue>? PendingKeys;
        public Dictionary<SPOLiteObject, SpoKeyValue>? DeferredCloneKeys;
        public List<(Tracked Tracked, SpoKeyValue Pending, object Zero)>? GeneratedKeys;
        public List<(SPOLiteObject Entity, string Property)>? AfterCommitNotes;
        public List<(CollectionNote Note, Tracked Tracked)>? CollectionNotes;
        public List<Action<List<Exception>>>? MergeNotes;
        public bool DeferReferenceCollectionMoves;
        public int? CommitMarker;
        public int LinkedConnectionBorrowers;
        public Abstractions.Providers.ISpoConnection? LostConnection;
        public List<StagedSecurityEvent>? StagedSecurityEvents;
        public FileWork? Files;
        public SubjectPathPlan? SubjectPaths;
        public Dictionary<Tracked, Dictionary<int, object?>>? SubjectReferenceChecks;
        public SpoSerializationException? SubjectPathRetryFailure;
        public bool ForgotNew;
        public HashSet<MapKey>? DroppedForMark;
        public RowScope? RowElevatedScope;
        public HashSet<(SPOLiteObject Referrer, AssociationMetadata Association)>? HiddenByMark;
    }

    private RareState? rare;

    // Card P1.F23.2: the span of the outermost call, while a listener samples.
    private Activity? operationSpan
    {
        get => rare?.OperationSpan;
        set
        {
            if (value is not null || rare is not null)
                (rare ??= new()).OperationSpan = value;
        }
    }

    // Card P1.F20.2a: the objects whose key the database has not generated yet, by reference, with their placeholder keys.
    private Dictionary<SPOLiteObject, SpoKeyValue>? pendingKeys
    {
        get => rare?.PendingKeys;
        set
        {
            if (value is not null || rare is not null)
                (rare ??= new()).PendingKeys = value;
        }
    }

    // A clone whose supplied key is already tracked holds a separate map entry until the commit checks its actual Id.
    private Dictionary<SPOLiteObject, SpoKeyValue>? deferredCloneKeys
    {
        get => rare?.DeferredCloneKeys;
        set
        {
            if (value is not null || rare is not null)
                (rare ??= new()).DeferredCloneKeys = value;
        }
    }

    // The values the server set and the references cleared because their target is hidden from the caller: PropertyChanged waits for the
    // protected after-commit phase.
    private List<(SPOLiteObject Entity, string Property)>? afterCommitNotes
    {
        get => rare?.AfterCommitNotes;
        set
        {
            if (value is not null || rare is not null)
                (rare ??= new()).AfterCommitNotes = value;
        }
    }

    // A reference setter in the receiving ObjectSpace queues its inverse collection changes until the child accepts the merge.
    private bool deferReferenceCollectionMoves
    {
        get => rare?.DeferReferenceCollectionMoves == true;
        set
        {
            if (value || rare is not null)
                (rare ??= new()).DeferReferenceCollectionMoves = value;
        }
    }

    // The receiving ObjectSpace's collection changes, raised after the merge (cards P1.NESTCOLL and P1.NESTSETTER).
    private List<Action<List<Exception>>>? mergeNotes
    {
        get => rare?.MergeNotes;
        set
        {
            if (value is not null || rare is not null)
                (rare ??= new()).MergeNotes = value;
        }
    }

    // The collection changes of the running commit's accept, raised behind it (card P1.COLLCHG).
    private List<(CollectionNote Note, Tracked Tracked)>? collectionNotes
    {
        get => rare?.CollectionNotes;
        set
        {
            if (value is not null || rare is not null)
                (rare ??= new()).CollectionNotes = value;
        }
    }

    // The keys the running commit read back, with what each object had before: undone when the commit fails or rolls back.
    private List<(Tracked Tracked, SpoKeyValue Pending, object Zero)>? generatedKeys
    {
        get => rare?.GeneratedKeys;
        set
        {
            if (value is not null || rare is not null)
                (rare ??= new()).GeneratedKeys = value;
        }
    }

    // Authentication audit events are allocated only when a security hook actually stages one.
    private List<StagedSecurityEvent>? stagedSecurityEvents
    {
        get => rare?.StagedSecurityEvents;
        set
        {
            if (value is not null || rare is not null)
                (rare ??= new()).StagedSecurityEvents = value;
        }
    }

    // Card P1.F20.3a: the value every marker delete of the running commit writes.
    private int? commitMarker
    {
        get => rare?.CommitMarker;
        set
        {
            if (value is not null || rare is not null)
                (rare ??= new()).CommitMarker = value;
        }
    }

    // The marked objects whose rows the reads of the running reference load brought and left out (LoadReferenceTargetsAsync).
    private HashSet<MapKey>? droppedForMark
    {
        get => rare?.DroppedForMark;
        set
        {
            if (value is not null || rare is not null)
                (rare ??= new()).DroppedForMark = value;
        }
    }

    // The references that read nothing only because their target was marked for delete: clearing the mark gives them the target.
    // One that a filter or a rule hides is not among them, as its target's row never came back.
    private HashSet<(SPOLiteObject Referrer, AssociationMetadata Association)>? hiddenByMark => rare?.HiddenByMark;

    private void NoteHiddenByMark(SPOLiteObject referrer, AssociationMetadata association) => ((rare ??= new()).HiddenByMark ??= []).Add((referrer, association));

    // Nothing is marked any more: a long-lived ObjectSpace does not keep the objects of marks that are done.
    private void ForgetHiddenByMark()
    {
        if (rare is { } state)
            (state.DroppedForMark, state.HiddenByMark) = (null, null);
    }

    // Whether a new object has left this ObjectSpace: only then a reference can hold an object that no commit will ever store.
    private bool forgotNew
    {
        get => rare?.ForgotNew == true;
        set
        {
            if (value || rare is not null)
                (rare ??= new()).ForgotNew = value;
        }
    }
}
