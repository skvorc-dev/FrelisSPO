namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>The arguments of <c>ISpoObjectSpace.CommitFailed</c>: the failure and the phase it happened in.</summary>
/// <remarks>
/// Raised once for a commit attempt that failed for any reason but a cancellation; nothing was written, except when the exception
/// is the uncertain-commit error (SPO1014), where it is unknown. The caller of the commit gets the same exception afterwards.
/// Experimental (D-64, D-79).
/// </remarks>
public sealed class SpoCommitFailedEventArgs : EventArgs
{
    internal SpoCommitFailedEventArgs(Exception exception, SpoCommitPhase phase)
    {
        Exception = exception;
        Phase = phase;
    }

    /// <summary>The exception the commit ends with.</summary>
    public Exception Exception { get; }

    /// <summary>The phase the commit was in.</summary>
    public SpoCommitPhase Phase { get; }
}
