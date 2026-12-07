using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Protection;

namespace Frelis.SPO.Core.ObjectSpace;

// The key store of protected fields (D-93, card P1.F16.3a): keys are made inside the transaction that needs them, so what runs on the key
// table gets the ObjectSpace's connection, the block's transaction and fresh savepoints. Nothing but tests calls it yet; the commit path of
// card P1.F16.4 uses it. The key table belongs to no entity, so no query reaches it.
internal sealed partial class SpoObjectSpace
{
    /// <summary>
    /// Runs <paramref name="work"/> on the key store with the connection and the transaction of the running <c>ExecuteInTransaction</c>
    /// block, so that a key it makes commits or rolls back with the block. Refused outside a block, on a model without the key table
    /// and on a remote ObjectSpace.
    /// </summary>
    /// <remarks>Called from the block's own code, so it runs on the block's flow like any other call inside it.</remarks>
    internal async Task<T> RunInBlockOnKeyStoreAsync<T>(
        Func<KeyStore, ISpoConnection, ISpoTransaction, Func<SpoSavepoint>, CancellationToken, Task<T>> work, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(work);
        if (remote is not null || model.KeyTable is not { } table)
            throw new InvalidOperationException("The key store runs on a server ObjectSpace of a model that has the key table.");
        if (block is not { } running)
            throw new InvalidOperationException("The key store runs only inside ExecuteInTransaction.");
        var nested = Enter(CallKind.Read, "KeyStore");
        try
        {
            ct = BeginCall(nested, ct, true, "KeyStoreAsync");
            trace?.Set(SpoTraceOperation.Insert, table.Name);
            var store = new KeyStore(table, Context.TenantId ?? Guid.Empty, model.TimeProvider);
            return await work(store, connection, running.Transaction, () => new SpoSavepoint(RunSavepointDepth, ++runSavepoints), ct);
        }
        catch (Exception failure) when (LockError(failure) is { } locked)
        {
            throw locked;
        }
        finally
        {
            Leave(nested);
        }
    }

    /// <summary>The model's key chain, or null without a tenant key provider.</summary>
    internal KeyChain? TenantKeyChain => model.TenantKeys;

    /// <summary>
    /// Runs <paramref name="work"/> on the model's key chain with this ObjectSpace's tenant and the connection and transaction of the running
    /// <c>ExecuteInTransaction</c> block. The chain is the model's, so what it caches is shared by every ObjectSpace of the layer.
    /// </summary>
    /// <remarks>Refused outside a block, on a model without a tenant key provider and on a remote ObjectSpace. The read and write path (card P1.F16.4) uses it.</remarks>
    internal async Task<T> RunInBlockOnKeyChainAsync<T>(
        Func<KeyChain, ISpoConnection, ISpoTransaction, Func<SpoSavepoint>, Guid, CancellationToken, Task<T>> work, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(work);
        if (remote is not null || model.TenantKeys is not { } chain || model.KeyTable is not { } table)
            throw new InvalidOperationException("The key chain runs on a server ObjectSpace of a model that has the key table and a tenant key provider.");
        if (block is not { } running)
            throw new InvalidOperationException("The key chain runs only inside ExecuteInTransaction.");
        var nested = Enter(CallKind.Read, "KeyChain");
        try
        {
            ct = BeginCall(nested, ct, true, "KeyChainAsync");
            trace?.Set(SpoTraceOperation.Insert, table.Name);
            return await work(chain, connection, running.Transaction, () => new SpoSavepoint(RunSavepointDepth, ++runSavepoints), Context.TenantId ?? Guid.Empty, ct);
        }
        catch (Exception failure) when (LockError(failure) is { } locked)
        {
            throw locked;
        }
        finally
        {
            Leave(nested);
        }
    }

    /// <summary>Runs <paramref name="work"/> on the model's key chain for a read that needs no transaction (a key named by a stored value).</summary>
    internal async Task<T> RunOnKeyChainAsync<T>(Func<KeyChain, ISpoConnection, Guid, CancellationToken, Task<T>> work, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(work);
        if (remote is not null || model.TenantKeys is not { } chain || model.KeyTable is not { } table)
            throw new InvalidOperationException("The key chain runs on a server ObjectSpace of a model that has the key table and a tenant key provider.");
        var nested = Enter(CallKind.Read, "KeyChain");
        try
        {
            ct = BeginCall(nested, ct, true, "KeyChainAsync");
            trace?.Set(SpoTraceOperation.Query, table.Name);
            return await work(chain, connection, Context.TenantId ?? Guid.Empty, ct);
        }
        catch (Exception failure) when (LockError(failure) is { } locked)
        {
            throw locked;
        }
        finally
        {
            Leave(nested);
        }
    }
}
