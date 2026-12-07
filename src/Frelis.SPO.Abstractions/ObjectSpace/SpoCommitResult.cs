using Frelis.SPO.Abstractions.Entities;

namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>What one commit saved: the objects it inserted, updated, deleted, restored and purged, and the links it changed (D-80, D-79).</summary>
/// <remarks>
/// <para>
/// Built once per commit, when the statements are done and before <c>COMMIT</c>. The value <c>CommitChanges</c> returns, the one the
/// <c>Committed</c> event carries, the one a <c>SpoCommitUncertainException</c> carries and the one a <c>SpoAfterCommitException</c>
/// carries are the same instance. Immutable; the lists are in save order. A commit that saves nothing returns <see cref="Empty"/>.
/// </para>
/// <para>
/// Inside a transaction block an inner commit returns a result with <see cref="IsPending"/> set: it may never be accepted, because the
/// block can still roll back. The accepted, combined set is the one the block's <c>Committed</c> event carries. Objects that an owner's
/// cascade deleted, restored or purged are listed. Experimental (D-64).
/// </para>
/// </remarks>
public sealed class SpoCommitResult
{
    private static readonly IReadOnlyList<SPOLiteObject> NoObjects = [];
    private static readonly IReadOnlyList<SpoLinkChange> NoLinks = [];

    /// <summary>The one shared result of a commit that saved nothing.</summary>
    public static SpoCommitResult Empty { get; } = new(null, null, null, null, null, null, pending: false);

    internal SpoCommitResult(
        List<SPOLiteObject>? inserted, List<SPOLiteObject>? updated, List<SPOLiteObject>? deleted, List<SPOLiteObject>? restored,
        List<SPOLiteObject>? purged, List<SpoLinkChange>? links, bool pending, bool nested = false)
    {
        Inserted = inserted ?? NoObjects;
        Updated = updated ?? NoObjects;
        Deleted = deleted ?? NoObjects;
        Restored = restored ?? NoObjects;
        Purged = purged ?? NoObjects;
        LinkChanges = links ?? NoLinks;
        IsPending = pending;
        IsNestedCommit = nested;
    }

    /// <summary>The objects the commit inserted.</summary>
    public IReadOnlyList<SPOLiteObject> Inserted { get; }

    /// <summary>The objects the commit updated; the restored ones are in <see cref="Restored"/>.</summary>
    public IReadOnlyList<SPOLiteObject> Updated { get; }

    /// <summary>The objects the commit deleted: soft-deleted, or removed when their class keeps no soft delete.</summary>
    public IReadOnlyList<SPOLiteObject> Deleted { get; }

    /// <summary>The soft-deleted objects the commit made live again.</summary>
    public IReadOnlyList<SPOLiteObject> Restored { get; }

    /// <summary>The objects of a soft-delete class whose rows the commit removed for good.</summary>
    public IReadOnlyList<SPOLiteObject> Purged { get; }

    /// <summary>The links of many-to-many associations the commit added or removed.</summary>
    public IReadOnlyList<SpoLinkChange> LinkChanges { get; }

    /// <summary>The number of objects in the five object lists; link changes are not counted.</summary>
    public int Count => Inserted.Count + Updated.Count + Deleted.Count + Restored.Count + Purged.Count;

    /// <summary>Whether the commit saved no object and changed no link.</summary>
    public bool IsEmpty => Count == 0 && LinkChanges.Count == 0;

    /// <summary>
    /// Whether this is the result of a commit inside a transaction block that has not ended: nothing in it is accepted until the
    /// block commits, and a rollback of the block undoes all of it.
    /// </summary>
    public bool IsPending { get; }

    /// <summary>
    /// Whether this is the result of the commit of a nested ObjectSpace (card P1.F5b.7, D-82): the lists hold the parent's instances that
    /// the child's changes went into, and nothing was written to the database. The root's own commit result lists them again when it writes.
    /// </summary>
    /// <remarks>
    /// The restores and purges of the child are listed as <see cref="Restored"/> and <see cref="Purged"/>; <see cref="LinkChanges"/> holds the
    /// many-to-many links the child added or removed. A child commit with nothing to merge returns a result that is empty and has this flag.
    /// </remarks>
    public bool IsNestedCommit { get; }
}
