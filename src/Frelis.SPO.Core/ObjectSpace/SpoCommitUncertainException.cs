using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.ObjectSpace;

/// <summary>Thrown when a save failed while committing, so it is unknown whether the changes reached the database.</summary>
/// <remarks>
/// The ObjectSpace that threw it is discarded: every further call except <c>Dispose</c> throws <see cref="SpoObjectSpaceException"/>
/// with <see cref="SpoObjectSpaceException.Discarded"/>. Open a new ObjectSpace and read the data to find out what was stored.
/// The message and <see cref="Changes"/> name entities and IDs only, never values or SQL (D-29, D-32).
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

    /// <summary>The changes the save tried to commit: entity, ID and operation.</summary>
    public IReadOnlyList<SpoChangeSummary> Changes { get; }

    /// <summary>The objects and links the save tried to commit; the same instance the commit's <c>Committed</c> event would have carried (D-80).</summary>
    public SpoCommitResult Result { get; }

    /// <summary>The request ID of a middle-tier client's commit whose answer was lost; null for a commit on a database.</summary>
    /// <remarks>Ask the server what became of it later with the client package's <c>GetCommitOutcomeAsync</c>.</remarks>
    public Guid? RequestId { get; }
}
