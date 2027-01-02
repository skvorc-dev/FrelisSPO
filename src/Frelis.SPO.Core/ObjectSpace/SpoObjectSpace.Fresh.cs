using Frelis.SPO.Abstractions.Entities;

namespace Frelis.SPO.Core.ObjectSpace;

// An internal seam for the security package (card P1.F14.5b): a tracked object without changes takes the stored row again.
internal sealed partial class SpoObjectSpace
{
    /// <summary>
    /// Reads the row of a tracked, stored object that has no change of the user's and applies it, so a following change starts from the
    /// stored values (and the stored version) instead of from what an earlier read of this ObjectSpace saw. An object with changes, a new
    /// object, an object the running block wrote and an object of a remote ObjectSpace are left as they are; the result says whether the row was applied.
    /// </summary>
    /// <remarks>
    /// A plain read, allowed from every hook: it takes no lock. A concurrent change between this read and the commit is still found by the
    /// version check (and the server-hook lock of the class), as for any other object. A row that is gone leaves the object as it is.
    /// </remarks>
    internal async Task<bool> RefreshUnchangedAsync(bool async, SPOLiteObject obj, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(obj);
        var nested = Enter(CallKind.Read, "RefreshUnchanged");
        try
        {
            ct = await BeginReadCallAsync(nested, ct, async, "RefreshUnchangedAsync").ConfigureAwait(false);
            await EnsureOpenAsync(async, ct);
            var tracked = TrackedOf(obj);
            if (remote is not null || tracked.IsNew || tracked.PendingDelete || tracked.PendingRestore || obj.SpoHasChanges || IsWrittenInBlock(obj))
                return false;
            var info = tracked.Info;
            TraceAs(Diagnostics.SpoTraceOperation.Get, info);
            var stored = async ? await rowScope.ReadRowAsync(connection, info.Table, tracked.Key, ct) : rowScope.ReadRow(connection, info.Table, tracked.Key);
            await OpenRowAsync(async, info, stored, ct); // D-93, card P1.F16.4
            var row = RowOf(info, stored);
            if (row is null || !IsVisible(tracked, row))
                return false;
            RefreshFromRow(tracked, row);
            return true;
        }
        catch (Exception failure) when (LockError(failure) is { } typed)
        {
            throw typed;
        }
        finally
        {
            if (!nested)
                objectChanges = null;
            Leave(nested);
        }
    }
}
