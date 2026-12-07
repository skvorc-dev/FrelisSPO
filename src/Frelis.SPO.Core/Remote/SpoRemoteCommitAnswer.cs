using System.Text.Json.Serialization;

namespace Frelis.SPO.Core.Remote;

/// <summary>The answer of the <c>commit</c> route: one answer per accepted entry and the rows server hooks created (D-164).</summary>
/// <remarks>Values are filtered by the caller's row and field read access; created rows are of exposed entities only and carry their entity id.</remarks>
internal sealed record SpoRemoteCommitAnswer
{
    public required IReadOnlyList<SpoRemoteEntryAnswer> Entries { get; init; }

    public IReadOnlyList<SpoRemoteRow>? Created { get; init; }
}

/// <summary>The answer to one entry of the change set, by its index.</summary>
internal sealed record SpoRemoteEntryAnswer
{
    public required int Index { get; init; }

    public required SpoRemoteEntryStatus Status { get; init; }

    /// <summary>The server-set values of a <see cref="SpoRemoteEntryStatus.Saved"/> entry.</summary>
    public SpoRemoteRow? Row { get; init; }
}

/// <summary>What happened to one entry.</summary>
[JsonConverter(typeof(SpoWireEnumConverter<SpoRemoteEntryStatus>))]
internal enum SpoRemoteEntryStatus
{
    /// <summary>Saved; the row carries the values the server set.</summary>
    Saved,

    /// <summary>Saved, and the row now fails the caller's read filter: it leaves the client's ObjectSpace.</summary>
    SavedHidden,

    /// <summary>Accepted with nothing to write.</summary>
    Unchanged,
}

/// <summary>The body of the <c>outcome</c> route.</summary>
internal sealed record SpoRemoteOutcomeRequest
{
    public required Guid RequestId { get; init; }
}

/// <summary>The answer of the <c>outcome</c> route: committed with the answer a repeat of the commit gets, not committed, or voided now (D-164).</summary>
/// <remarks>
/// A committed request's <see cref="Entries"/> and <see cref="Created"/> are those of the commit route's replay (card P1.F26.36): one answer per
/// accepted entry, read now under today's read rights. Both are null in a status-only answer (the factory's outcome call without a company).
/// </remarks>
internal sealed record SpoRemoteOutcome
{
    public required SpoRemoteOutcomeStatus Status { get; init; }

    /// <summary>One answer per accepted entry of a committed request, as <see cref="SpoRemoteCommitAnswer.Entries"/>; null in a status-only answer.</summary>
    public IReadOnlyList<SpoRemoteEntryAnswer>? Entries { get; init; }

    /// <summary>The rows server hooks created in a committed request that are still readable, as <see cref="SpoRemoteCommitAnswer.Created"/>.</summary>
    public IReadOnlyList<SpoRemoteRow>? Created { get; init; }
}

/// <summary>The outcome of a request id.</summary>
[JsonConverter(typeof(SpoWireEnumConverter<SpoRemoteOutcomeStatus>))]
internal enum SpoRemoteOutcomeStatus
{
    Committed,
    NotCommitted,

    /// <summary>The id was unknown; a void marker now makes a commit still running with it fail.</summary>
    Voided,
}
