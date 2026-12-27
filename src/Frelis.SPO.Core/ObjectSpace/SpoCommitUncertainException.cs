using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.ObjectSpace;

/// <summary>Thrown when a save failed while committing, so it is unknown whether the changes reached the database.</summary>
/// <remarks>
/// A tracked commit or a transaction block discards the ObjectSpace. A standalone bulk or raw write keeps it usable when
/// it can replace its connection and no open child or linked space is borrowing it. Calls on a discarded space throw
/// <see cref="SpoObjectSpaceException"/> with <see cref="SpoObjectSpaceException.Discarded"/>. Read the affected data to
/// determine the outcome before sending the operation again.
/// The message and <see cref="Changes"/> disclose only entity names and IDs (D-29, D-32).
/// </remarks>
public sealed class SpoCommitUncertainException : Exception
{
    /// <summary>The same code in every language.</summary>
    public const string ErrorCode = "SPO1014";

    internal SpoCommitUncertainException(IReadOnlyList<SpoChangeSummary> changes, SpoCommitResult result, Exception inner, Guid? requestId = null)
        : base(CoreMessages.CommitUncertain(changes.Count), inner)
    {
        Changes = changes;
        Result = result;
        RequestId = requestId;
    }

    /// <summary>The stable error code, <see cref="ErrorCode"/>.</summary>
    public string Code => ErrorCode;

    /// <summary>The tracked changes the save tried to commit, by entity, ID and operation. Empty for a standalone bulk or raw write.</summary>
    public IReadOnlyList<SpoChangeSummary> Changes { get; }

    /// <summary>The objects and links the save tried to commit. A standalone bulk or raw write returns <see cref="SpoCommitResult.Empty"/> here.</summary>
    public SpoCommitResult Result { get; }

    /// <summary>The request ID of a middle-tier client's commit whose answer was lost; null for a commit on a database.</summary>
    /// <remarks>Ask the server what became of it later with the client package's <c>GetCommitOutcomeAsync</c>.</remarks>
    public Guid? RequestId { get; }
}
