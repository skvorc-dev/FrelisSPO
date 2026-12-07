namespace Frelis.SPO.Core.ObjectSpace;

internal sealed partial class SpoObjectSpace
{
    /// <summary>
    /// The largest page size <c>ToPage</c> accepts in this model (card P1.F18.3); in a remote ObjectSpace the smaller of the model's and the server's
    /// session limit (card P1.F26.21), so a page the server would refuse is refused here, before anything is sent.
    /// </summary>
    internal int MaxPageSize => RemoteSession is { } session ? Math.Min(model.MaxPageSize, session.Limits.MaxPageSize) : model.MaxPageSize;

    /// <summary>
    /// Refuses, in a remote ObjectSpace, a read the middle tier cannot answer as one operation (card P1.F26.21): <c>ToPage</c> with totals and chunked
    /// streaming, before any call through the seam (SPO1216). Does nothing in a local ObjectSpace.
    /// </summary>
    internal void RefuseRemoteRead(string member) => RefuseRemote(member);

    /// <summary>
    /// How many rows a read of the class drops because this ObjectSpace holds the object marked for delete; <c>ToPage</c> reads that many
    /// extra rows, so it still sees whether a row follows the page.
    /// </summary>
    internal int PendingDeleteCount(Type entityType) => PendingDeletesOf(InfoFor(entityType));
}
