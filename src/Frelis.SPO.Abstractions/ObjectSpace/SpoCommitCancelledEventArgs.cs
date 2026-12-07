namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>The arguments of <c>ISpoObjectSpace.CommitCancelled</c>: the phase in which the cancellation was observed.</summary>
/// <remarks>
/// Raised once for a commit attempt that was cancelled; it was rolled back and nothing was written. Never raised once the
/// statements were committed. Experimental (D-64, D-79, D-81).
/// </remarks>
public sealed class SpoCommitCancelledEventArgs : EventArgs
{
    internal SpoCommitCancelledEventArgs(SpoCommitPhase phase) => Phase = phase;

    /// <summary>The phase the commit was in.</summary>
    public SpoCommitPhase Phase { get; }
}
