using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Updates;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.Model;

/// <summary>
/// A data layer whose database is chosen per ObjectSpace by the application's resolver (D-129, card P1.F10.13): one
/// <see cref="SpoDataLayer"/> per target key, bounded by <see cref="SpoDataLayerOptions.MaxResolvedLayers"/>.
/// </summary>
/// <remarks>
/// <para>
/// Each target is an ordinary layer: it activates at its first database call, once per database (D-122), behind its own gate, so two
/// concurrent first uses of one key activate once; a failed activation is not remembered. Making a target's layer does no database
/// work, so it happens under the lock and a key never has two layers.
/// </para>
/// <para>
/// Every ObjectSpace and every call by key holds a lease on its target until it is disposed or the call ends. A new key that would pass
/// the limit evicts the least recently used target without a lease (its layer is disposed: providers it made, the in-memory anchor, the
/// pooled connections); when every target is leased the new key is SPO1174. The target's connection never appears in a message: only
/// the layer name and the key.
/// </para>
/// </remarks>
internal sealed class SpoResolvedDataLayer : IDisposable, IAsyncDisposable
{
    private readonly Lock sync = new();
    private readonly Dictionary<string, Target> targets = new(StringComparer.Ordinal);
    private readonly ISpoDataLayerResolver resolver;
    private long clock;
    private bool disposed;

    public SpoResolvedDataLayer(string? name, SpoModelDefinition definition, SpoDataLayerOptions options, ISpoDataLayerResolver resolver)
    {
        Name = name;
        Definition = definition;
        Options = options;
        this.resolver = resolver;
    }

    /// <summary>The layer's name; null for the default layer.</summary>
    public string? Name { get; }

    public SpoModelDefinition Definition { get; }

    public SpoDataLayerOptions Options { get; }

    internal string DisplayName => Name ?? CoreMessages.DefaultDataLayer;

    /// <summary>How many targets are active now; for the tests.</summary>
    internal int ActiveTargets
    {
        get
        {
            lock (sync)
                return targets.Count;
        }
    }

    /// <summary>The active layer of <paramref name="key"/>, or null; for the tests.</summary>
    internal SpoDataLayer? Active(string key)
    {
        lock (sync)
            return targets.TryGetValue(key, out var target) ? target.Layer : null;
    }

    /// <summary>Creates an ObjectSpace on the target the resolver chooses from the ObjectSpace's context.</summary>
    public ISpoObjectSpace CreateObjectSpace(SpoObjectSpaceOptions? options)
    {
        var context = options?.Context ?? SpoExecutionContext.Empty;
        var lease = Acquire(Resolve(new SpoDataLayerRequest(Name, context)));
        try
        {
            return lease.Layer.CreateObjectSpace(options, opener: lease);
        }
        catch
        {
            lease.Release();
            throw;
        }
    }

    /// <summary>Creates a system ObjectSpace on the target of <paramref name="targetKey"/>.</summary>
    public ISpoObjectSpace CreateSystemObjectSpace(string targetKey, string reason)
    {
        var lease = AcquireByKey(targetKey);
        try
        {
            return lease.Layer.CreateObjectSpace(null, isSystem: true, systemReason: reason, opener: lease);
        }
        catch
        {
            lease.Release();
            throw;
        }
    }

    public void Activate(string targetKey) => WithTarget(targetKey, static layer => layer.Activate());

    public Task ActivateAsync(string targetKey, CancellationToken cancellationToken) =>
        WithTargetAsync(targetKey, layer => layer.ActivateAsync(cancellationToken));

    public void Migrate(string targetKey) => WithTarget(targetKey, static layer => layer.Migrate());

    public Task MigrateAsync(string targetKey, CancellationToken cancellationToken) =>
        WithTargetAsync(targetKey, layer => layer.MigrateAsync(cancellationToken));

    public SpoMigrationStatus GetMigrationStatus(string targetKey)
    {
        SpoMigrationStatus? status = null;
        WithTarget(targetKey, layer => status = layer.GetMigrationStatus());
        return status!; // Safe: WithTarget either ran the read or threw.
    }

    public async Task<SpoMigrationStatus> GetMigrationStatusAsync(string targetKey, CancellationToken cancellationToken)
    {
        SpoMigrationStatus? status = null;
        await WithTargetAsync(targetKey, async layer => status = await layer.GetMigrationStatusAsync(cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);
        return status!; // Safe: WithTargetAsync either ran the read or threw.
    }

    public SpoMigrationScript GenerateMigrationScript(string targetKey)
    {
        SpoMigrationScript? script = null;
        WithTarget(targetKey, layer => script = layer.GenerateMigrationScript());
        return script!; // WithTarget either generated a script or threw.
    }

    public async Task<SpoMigrationScript> GenerateMigrationScriptAsync(string targetKey, CancellationToken cancellationToken)
    {
        SpoMigrationScript? script = null;
        await WithTargetAsync(targetKey, async layer => script = await layer.GenerateMigrationScriptAsync(cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);
        return script!; // WithTargetAsync either generated a script or threw.
    }

    public void RunPendingUpdates(string targetKey, SpoUpdateUnit unit) =>
        WithTarget(targetKey, layer => layer.RunPendingUpdates(unit));

    public Task RunPendingUpdatesAsync(string targetKey, SpoUpdateUnit unit, CancellationToken cancellationToken) =>
        WithTargetAsync(targetKey, layer => layer.RunPendingUpdatesAsync(unit, cancellationToken));

    private void WithTarget(string targetKey, Action<SpoDataLayer> action)
    {
        var lease = AcquireByKey(targetKey);
        try
        {
            action(lease.Layer);
        }
        finally
        {
            lease.Release();
        }
    }

    private async Task WithTargetAsync(string targetKey, Func<SpoDataLayer, Task> action)
    {
        var lease = AcquireByKey(targetKey);
        try
        {
            await action(lease.Layer).ConfigureAwait(false);
        }
        finally
        {
            lease.Release();
        }
    }

    private Lease AcquireByKey(string targetKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetKey);
        var target = Resolve(new SpoDataLayerRequest(Name, SpoExecutionContext.Empty, targetKey));
        if (!string.Equals(target.Key, targetKey, StringComparison.Ordinal))
            throw new SpoModelException(SpoModelException.ResolvedTargetInvalid, CoreMessages.ModelResolvedTargetOtherKey(DisplayName, targetKey, target.Key));
        return Acquire(target);
    }

    private SpoDataLayerTarget Resolve(SpoDataLayerRequest request)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed), this);
        return resolver.Resolve(request)
            ?? throw new SpoModelException(SpoModelException.ResolvedTargetInvalid, CoreMessages.ModelResolvedTargetMissing(DisplayName));
    }

    // The target of the key, leased: an active one, or a new one made under the lock after an idle target made room. The evicted
    // layer is disposed after the lock is left, since disposing may close pooled connections.
    private Lease Acquire(SpoDataLayerTarget wanted)
    {
        SpoDataLayer? evicted = null;
        Lease lease;
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (!targets.TryGetValue(wanted.Key, out var target))
            {
                if (targets.Count >= Options.MaxResolvedLayers)
                {
                    var idle = LeastRecentlyUsedIdle()
                        ?? throw new SpoModelException(SpoModelException.ResolvedLayersExhausted,
                            CoreMessages.ModelResolvedLayersExhausted(DisplayName, wanted.Key, Options.MaxResolvedLayers));
                    targets.Remove(idle.Key);
                    evicted = idle.Layer;
                }
                target = new Target(wanted.Key, SpoDataLayers.Bind(Name, Definition, Options, ChoiceOf(wanted), wanted.Key));
                targets.Add(wanted.Key, target);
            }
            target.Leases++;
            target.LastUse = ++clock;
            lease = new Lease(this, target);
        }
        evicted?.Dispose();
        return lease;
    }

    private Target? LeastRecentlyUsedIdle()
    {
        Target? idle = null;
        foreach (var target in targets.Values)
            if (target.Leases == 0 && (idle is null || target.LastUse < idle.LastUse))
                idle = target;
        return idle;
    }

    private static SpoDataLayerOptions.ProviderChoice ChoiceOf(SpoDataLayerTarget target)
    {
        if (target.Provider is { } provider)
            return new(provider, null, null, null, target.ConnectionString is null ? null : SpoProviderSettings.FromConnectionString(target.ConnectionString), Owned: false);
        return new(null, null, target.ProviderKey, target.Factory, target.Settings, Owned: true);
    }

    private void Return(Target target)
    {
        lock (sync)
            target.Leases--;
    }

    public void Dispose()
    {
        List<SpoDataLayer> layers;
        lock (sync)
        {
            if (disposed)
                return;
            disposed = true;
            layers = [.. targets.Values.Select(static t => t.Layer)];
            targets.Clear();
        }
        foreach (var layer in layers)
            layer.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        List<SpoDataLayer> layers;
        lock (sync)
        {
            if (disposed)
                return;
            disposed = true;
            layers = [.. targets.Values.Select(static t => t.Layer)];
            targets.Clear();
        }
        foreach (var layer in layers)
            await layer.DisposeAsync().ConfigureAwait(false);
    }

    private sealed class Target(string key, SpoDataLayer layer)
    {
        public string Key { get; } = key;

        public SpoDataLayer Layer { get; } = layer;

        public int Leases { get; set; }

        public long LastUse { get; set; }
    }

    // One ObjectSpace's or one call's hold on a target: it opens through the target's layer and gives the target back once.
    private sealed class Lease(SpoResolvedDataLayer owner, Target target) : ISpoConnectionOpener
    {
        private int released;

        public SpoDataLayer Layer => target.Layer;

        public ISpoConnection Open() => target.Layer.Open();

        public ValueTask<ISpoConnection> OpenAsync(CancellationToken cancellationToken) => target.Layer.OpenAsync(cancellationToken);

        public void Release()
        {
            if (Interlocked.Exchange(ref released, 1) == 0)
                owner.Return(target);
        }
    }
}
