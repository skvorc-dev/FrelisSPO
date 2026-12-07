using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.ObjectSpace;

/// <summary>Thrown when a saving or deleting hook rejected the commit through its context (D-78, D-123).</summary>
/// <remarks>
/// Nothing was written: <c>OnSaving</c> and <c>OnDeleting</c> reject before a transaction exists, <c>OnSavingServer</c> inside it, and
/// then it is rolled back. <see cref="Rejections"/> holds every rejection of the pass (or of the server phase) that rejected the
/// commit, not only the first, so the application can show them together. The objects stay tracked as they were, a pending delete stays
/// pending, and what the hooks did stays too; correct the objects and commit again. The message names the number of rejections and the first code only; the
/// application's messages are in <see cref="Rejections"/>. Experimental (D-64).
/// </remarks>
public sealed class SpoCommitRejectedException : Exception
{
    /// <summary>The same code in every language.</summary>
    public const string ErrorCode = "SPO1081";

    internal SpoCommitRejectedException(IReadOnlyList<SpoRejection> rejections)
        : base(CoreMessages.ObjectSpaceCommitRejected(rejections.Count, rejections[0].Code))
    {
        Rejections = rejections;
    }

    /// <summary>The stable error code, <see cref="ErrorCode"/>.</summary>
    public string Code => ErrorCode;

    /// <summary>Every rejection of the pass, in the order the hooks raised them; never empty.</summary>
    public IReadOnlyList<SpoRejection> Rejections { get; }
}
