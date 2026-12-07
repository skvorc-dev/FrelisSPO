namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>The phase of a commit, as the events <c>CommitFailed</c> and <c>CommitCancelled</c> report it (D-78, D-79).</summary>
/// <remarks>Experimental (D-64).</remarks>
public enum SpoCommitPhase
{
    /// <summary>Phase 1: the pending set is fixed and <c>Committing</c> runs. Nothing is written and no transaction exists.</summary>
    Preparing = 1,

    /// <summary>Phase 2: the saving passes (<c>OnSaving</c>, <c>OnDeleting</c>, <c>ObjectSaving</c>, <c>ObjectDeleting</c>). No transaction exists.</summary>
    Saving = 2,

    /// <summary>Phase 3: the transaction is open and <c>OnSavingServer</c> runs; no statement was sent yet.</summary>
    Server = 3,

    /// <summary>Phase 4: the statements and the <c>COMMIT</c>.</summary>
    Writing = 4,
}
