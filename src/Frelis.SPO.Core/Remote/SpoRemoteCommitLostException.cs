namespace Frelis.SPO.Core.Remote;

/// <summary>Thrown by a remote seam when a commit's answer was lost and the outcome could not be asked either (D-164, card P1.F26.10).</summary>
/// <remarks>The ObjectSpace turns it into <see cref="ObjectSpace.SpoCommitUncertainException"/> with the change set's request ID and is discarded.</remarks>
internal sealed class SpoRemoteCommitLostException : Exception
{
    public SpoRemoteCommitLostException(Exception inner)
        : base(inner.Message, inner)
    {
    }
}
