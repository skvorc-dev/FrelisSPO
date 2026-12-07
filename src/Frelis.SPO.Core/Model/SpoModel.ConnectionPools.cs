using System.Collections.Concurrent;
using Frelis.SPO.Core.Data;

namespace Frelis.SPO.Core.Model;

public sealed partial class SpoModel : IDisposable
{
    // The most connection strings a model keeps a pool for. A host with one database per tenant opens many different files: past the
    // limit the pool used least recently is closed, so the open files stay bounded (each pool keeps at most a few idle connections).
    internal const int MaxConnectionPools = 16;

    private sealed class PoolEntry(IDisposable? handle)
    {
        public IDisposable? Handle { get; } = handle;

        public long Used;
    }

    private readonly ConcurrentDictionary<string, PoolEntry> connectionPools = new(StringComparer.Ordinal);
    private readonly object connectionPoolGate = new();
    private long connectionPoolClock;

    /// <summary>
    /// Closes the idle connections this model keeps for <see cref="OpenObjectSpace(string)"/> and lets the ones in use close when their
    /// ObjectSpace is disposed. Later opens start new pools.
    /// </summary>
    /// <remarks>
    /// Experimental (D-64, D-196). A provider that pools opens by connection string (SQLite) keeps database files open after the
    /// ObjectSpace is disposed; call this, or <see cref="Dispose"/>, before the application deletes, replaces or restores such a file
    /// (on Windows a file with an open connection cannot be deleted). The pools of a data layer are closed with the layer, not here.
    /// </remarks>
    public void ClearConnectionPools()
    {
        IDisposable?[] closing;
        lock (connectionPoolGate)
        {
            closing = [.. connectionPools.Values.Select(entry => entry.Handle)];
            connectionPools.Clear();
        }
        foreach (var handle in closing)
            handle?.Dispose();
    }

    /// <summary>Closes the connections the model keeps (see <see cref="ClearConnectionPools"/>). The model stays usable: a later open starts new pools.</summary>
    public void Dispose() => ClearConnectionPools();

    /// <summary>The number of connection strings this model keeps a pool for, for the tests.</summary>
    internal int ConnectionPoolCount
    {
        get
        {
            lock (connectionPoolGate)
                return connectionPools.Values.Count(entry => entry.Handle is not null);
        }
    }

    // Before a provider opens by connection string: a provider with pools of ready connections gets one for this string, once, so
    // its opens rent a connection that has its text functions, collations and prepared commands (D-196). A string that cannot pool
    // (an in-memory database, Pooling=False) is remembered as such, so that it is parsed once.
    private void PoolOpensOf(string connectionString)
    {
        if (provider is not ISpoLayerDatabase database)
            return;
        if (connectionPools.TryGetValue(connectionString, out var known))
        {
            known.Used = Interlocked.Increment(ref connectionPoolClock);
            return;
        }
        IDisposable?[] closing = [];
        lock (connectionPoolGate)
        {
            if (connectionPools.ContainsKey(connectionString))
                return;
            if (connectionPools.Count >= MaxConnectionPools)
            {
                var oldest = connectionPools.MinBy(pair => pair.Value.Used).Key;
                closing = [connectionPools[oldest].Handle];
                connectionPools.TryRemove(oldest, out _);
            }
            var handle = database.PoolsModelOpens(connectionString) ? database.OpenLayerPool(connectionString) : null;
            connectionPools[connectionString] = new PoolEntry(handle) { Used = Interlocked.Increment(ref connectionPoolClock) };
        }
        foreach (var handle in closing)
            handle?.Dispose();
    }
}
