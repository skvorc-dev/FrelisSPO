namespace Frelis.SPO.MiddleTier.Operations;

/// <summary>
/// A commit failure that belongs to one entry of the caller's change set (card P1.F26.24b): the error mapping answers the inner exception with the
/// entry's index, so the client names the row and the object from what it sent itself. Never a key the caller did not send.
/// </summary>
internal sealed class RemoteEntryFailure(int index, Exception inner) : Exception(inner.Message, inner)
{
    /// <summary>The index of the change-set entry.</summary>
    public int Index { get; } = index;
}
