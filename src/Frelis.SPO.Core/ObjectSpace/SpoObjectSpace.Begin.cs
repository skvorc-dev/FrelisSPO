using Frelis.SPO.Abstractions.Providers;

namespace Frelis.SPO.Core.ObjectSpace;

// Every transaction an ObjectSpace starts of its own begins here. A BEGIN that fails or is cancelled leaves a connection nobody can trust
// (a driver may keep it broken, or half-way into a transaction), so the ObjectSpace gives it back and opens another at its next call.
internal sealed partial class SpoObjectSpace
{
    private async ValueTask<ISpoTransaction> BeginOwnAsync(bool async, SpoTransactionStart start, CancellationToken ct)
    {
        var link = connection;
        try
        {
            return async ? await link.BeginTransactionAsync(start, ct) : link.BeginTransaction(start);
        }
        catch (Exception failure)
        {
            // Typed while the connection is still here: its dialect is what knows a lock or transient error (D-86).
            var typed = LockError(failure);
            await GiveBackAsync(async, link);
            if (typed is not null)
                throw typed;
            throw;
        }
    }

    // Closes the connection this ObjectSpace opened itself and forgets it. One it was handed (it could open no other), one it borrowed
    // from its root or its link, and one the caller keeps are left alone.
    private async ValueTask GiveBackAsync(bool async, ISpoConnection link, bool useModelSource = false)
    {
        if ((opener is null && (!useModelSource || SiblingOpener is null)) || parent is not null || inMemorySpace
            || LeaveConnectionOpen || !ReferenceEquals(opened, link))
            return;
        opened = null;
        openedRows = null;
        openedTrace = null;
        try
        {
            if (async)
                await link.DisposeAsync();
            else
                link.Dispose();
        }
        catch (Exception)
        {
            // The failure of the BEGIN is the one that matters; a connection that cannot even be closed is already gone.
        }
    }
}
