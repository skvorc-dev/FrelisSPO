using Frelis.SPO.Abstractions.Availability;
using Frelis.SPO.Abstractions.Migrations;
using System.Collections.ObjectModel;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Updates;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.Model;

/// <summary>The factory <see cref="SpoDataLayers.Create"/> returns: the data layers by name (D-85, D-113, P1.F9.1b), fixed or resolved at run time (D-129, card P1.F10.13).</summary>
internal sealed class SpoObjectSpaceFactory : ISpoObjectSpaceFactory
{
    /// <summary>The longest reason of a system ObjectSpace, after it is cleaned.</summary>
    internal const int MaxSystemReasonLength = 200;

    // A fixed layer or a resolved one, under one name (null for the default layer).
    private readonly Dictionary<string, object> named = new(StringComparer.OrdinalIgnoreCase);
    private readonly object defaultLayer;
    private readonly IReadOnlyList<SpoDataLayer> all;
    private readonly IReadOnlyList<SpoResolvedDataLayer> resolved;
    private int disposed;

    public bool IsDisposed => Volatile.Read(ref disposed) != 0;

    public SpoObjectSpaceFactory(IReadOnlyList<SpoDataLayer> layers, IReadOnlyList<SpoResolvedDataLayer>? resolvedLayers = null)
    {
        all = layers;
        resolved = resolvedLayers ?? [];
        var names = new List<(string? Name, object Layer)>();
        names.AddRange(layers.Select(static l => (l.Name, (object)l)));
        names.AddRange(resolved.Select(static l => (l.Name, (object)l)));
        defaultLayer = names.Single(static entry => entry.Name is null).Layer;
        foreach (var (name, layer) in names)
            if (name is not null)
                named.Add(name, layer);
        DataLayers = new ReadOnlyCollection<string>([.. names.Where(static l => l.Name is not null).Select(static l => l.Name!)]);
    }

    public IReadOnlyList<string> DataLayers { get; }

    private SpoKeyMaintenance? keys;

    /// <summary>Rotation and check of the keys of protected values (D-93, card P1.F16.3b).</summary>
    public ISpoKeyMaintenance Keys => keys ??= new SpoKeyMaintenance(this);

    private object Find(string? name)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
        if (name is null)
            return defaultLayer;
        return named.TryGetValue(name, out var layer)
            ? layer
            : throw new SpoModelException(SpoModelException.UnknownDataLayer, CoreMessages.ModelUnknownDataLayer(name, string.Join(", ", DataLayers)));
    }

    /// <summary>The fixed layer of <paramref name="name"/>; a resolved layer is SPO1175, since its calls need a target key.</summary>
    internal SpoDataLayer Layer(string? name) => Find(name) switch
    {
        SpoDataLayer layer => layer,
        var other => throw new SpoModelException(SpoModelException.TargetKeyMismatch,
            CoreMessages.ModelTargetKeyRequired(((SpoResolvedDataLayer)other).DisplayName)),
    };

    /// <summary>The resolved layer of <paramref name="name"/>; a fixed layer is SPO1175, since it takes no target key.</summary>
    internal SpoResolvedDataLayer Resolved(string? name) => Find(name) switch
    {
        SpoResolvedDataLayer layer => layer,
        var other => throw new SpoModelException(SpoModelException.TargetKeyMismatch,
            CoreMessages.ModelTargetKeyNotResolved(((SpoDataLayer)other).DisplayName)),
    };

#pragma warning disable RS0026 // D-113: as on ISpoObjectSpaceFactory, the second form has a required options parameter
    public ISpoObjectSpace CreateObjectSpace(string? dataLayer = null) => Create(dataLayer, null);

    public ISpoObjectSpace CreateObjectSpace(SpoObjectSpaceOptions options, string? dataLayer = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        return Create(dataLayer, options);
    }
#pragma warning restore RS0026

    // A resolved layer asks its resolver with the ObjectSpace's context (card P1.F10.13); a fixed layer has one database.
    private ISpoObjectSpace Create(string? dataLayer, SpoObjectSpaceOptions? options) => Find(dataLayer) switch
    {
        SpoResolvedDataLayer layer => layer.CreateObjectSpace(options),
        var fixedLayer => ((SpoDataLayer)fixedLayer).CreateObjectSpace(options),
    };

#pragma warning disable RS0026, RS0027 // card P1.F5b.7: as on ISpoObjectSpaceFactory
    public ISpoObjectSpace CreateNonPersistentObjectSpace(ISpoObjectSpace? link = null)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
        return link is null ? Layer(null).Model.CreateNonPersistentObjectSpace() : link.CreateNonPersistentObjectSpace();
    }

    public ISpoObjectSpace CreateNonPersistentObjectSpace(ISpoExecutionContext context, string? dataLayer = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        return Layer(dataLayer).Model.CreateNonPersistentObjectSpace(context);
    }
#pragma warning restore RS0026, RS0027

#pragma warning disable RS0026 // D-113: as on ISpoObjectSpaceFactory, the second form has a required scope parameter
    public ISpoObjectSpace CreateSystemObjectSpace(string reason, string? dataLayer = null) => CreateSystemObjectSpace(reason, default(SpoTenantScope), dataLayer);

    public ISpoObjectSpace CreateSystemObjectSpace(string reason, SpoTenantScope scope, string? dataLayer = null)
    {
        ArgumentNullException.ThrowIfNull(reason);
        var layer = Layer(dataLayer);
        var cleaned = CleanReason(reason);
        var name = layer.Name ?? CoreMessages.DefaultDataLayer;
        if (!layer.Options.AllowSystemObjectSpace)
            throw new SpoModelException(SpoModelException.SystemObjectSpaceNotAllowed, CoreMessages.ModelSystemObjectSpaceNotAllowed(name));
        var model = layer.Model;
        if ((scope.TenantId is not null && !model.TenantMode) || (scope.CompanyIds is not null && !model.CompanyMode) || (scope.IsAllTenants && !model.TenantMode))
            throw new SpoModelException(SpoModelException.SystemScopeInvalid, CoreMessages.ModelSystemScopeInvalid(name));
        var space = layer.CreateObjectSpace(null, isSystem: true, systemReason: cleaned, systemScope: scope);
        return Notify(layer.Options, space, layer.Name ?? SinkDefaultDataLayer, KindOf(scope), cleaned);
    }

    // What a sink records and compares (SpoSystemObjectSpaceCreation.DataLayer), so never translated; messages use DefaultDataLayer.
    private const string SinkDefaultDataLayer = "(default)";

    private static SpoSystemScopeKind KindOf(SpoTenantScope scope) =>
        scope.IsAllTenants ? SpoSystemScopeKind.AllTenants
        : scope.CompanyIds is not null ? SpoSystemScopeKind.Companies
        : scope.TenantId is not null ? SpoSystemScopeKind.Tenant
        : SpoSystemScopeKind.Unscoped;

    // D-166: after every check, once per creation. A sink that throws fails the creation; the new ObjectSpace is disposed so none leaks.
    internal static ISpoObjectSpace Notify(SpoDataLayerOptions options, ISpoObjectSpace space, string layerName, SpoSystemScopeKind kind, string reason)
    {
        if (options.SystemObjectSpaceSinks.Count == 0)
            return space;
        try
        {
            var creation = new SpoSystemObjectSpaceCreation(layerName, kind, reason);
            foreach (var sink in options.SystemObjectSpaceSinks)
                sink.SystemObjectSpaceCreated(creation);
            return space;
        }
        catch
        {
            space.Dispose();
            throw;
        }
    }
#pragma warning restore RS0026

    public ISpoObjectSpace CreateSystemObjectSpace(string reason, string? dataLayer, string targetKey)
    {
        ArgumentNullException.ThrowIfNull(reason);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetKey);
        var layer = Resolved(dataLayer);
        var cleaned = CleanReason(reason);
        if (!layer.Options.AllowSystemObjectSpace)
            throw new SpoModelException(SpoModelException.SystemObjectSpaceNotAllowed, CoreMessages.ModelSystemObjectSpaceNotAllowed(layer.DisplayName));
        var space = layer.CreateSystemObjectSpace(targetKey, cleaned);
        return Notify(layer.Options, space, layer.Name ?? SinkDefaultDataLayer, SpoSystemScopeKind.Unscoped, cleaned);
    }

    // The reason goes into logs and the audit trail (steps F10, F15): control characters are removed, so it cannot forge a log line,
    // and it is trimmed; then it must say something and stay short.
    internal static string CleanReason(string reason)
    {
        var cleaned = string.Concat(reason.Where(static c => !char.IsControl(c))).Trim();
        if (cleaned.Length == 0 || cleaned.Length > MaxSystemReasonLength)
            throw new SpoModelException(SpoModelException.SystemReasonInvalid, CoreMessages.ModelSystemReasonInvalid(MaxSystemReasonLength));
        return cleaned;
    }

    public void Activate()
    {
        foreach (var layer in all)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
            layer.Activate();
        }
    }

    public async Task ActivateAsync(CancellationToken cancellationToken = default)
    {
        foreach (var layer in all)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
            await layer.ActivateAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public void Activate(string? dataLayer, string targetKey) => Resolved(dataLayer).Activate(targetKey);

    public Task ActivateAsync(string? dataLayer, string targetKey, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Resolved(dataLayer).ActivateAsync(targetKey, cancellationToken);
    }

    public void Migrate(string? dataLayer, string targetKey) => Resolved(dataLayer).Migrate(targetKey);

    public Task MigrateAsync(string? dataLayer, string targetKey, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Resolved(dataLayer).MigrateAsync(targetKey, cancellationToken);
    }

    public SpoMigrationStatus GetMigrationStatus(string? dataLayer, string targetKey) => Resolved(dataLayer).GetMigrationStatus(targetKey);

    public Task<SpoMigrationStatus> GetMigrationStatusAsync(string? dataLayer, string targetKey, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Resolved(dataLayer).GetMigrationStatusAsync(targetKey, cancellationToken);
    }

    public void Migrate(string? dataLayer = null) => Layer(dataLayer).Migrate();

    public Task MigrateAsync(string? dataLayer = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Layer(dataLayer).MigrateAsync(cancellationToken);
    }

    public SpoMigrationStatus GetMigrationStatus(string? dataLayer = null) => Layer(dataLayer).GetMigrationStatus();

    public Task<SpoMigrationStatus> GetMigrationStatusAsync(string? dataLayer = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Layer(dataLayer).GetMigrationStatusAsync(cancellationToken);
    }

    public SpoMigrationScript GenerateMigrationScript(string? dataLayer = null) => Layer(dataLayer).GenerateMigrationScript();

    public Task<SpoMigrationScript> GenerateMigrationScriptAsync(string? dataLayer = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Layer(dataLayer).GenerateMigrationScriptAsync(cancellationToken);
    }

    public SpoMigrationScript GenerateMigrationScript(string? dataLayer, string targetKey) => Resolved(dataLayer).GenerateMigrationScript(targetKey);

    public Task<SpoMigrationScript> GenerateMigrationScriptAsync(string? dataLayer, string targetKey, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Resolved(dataLayer).GenerateMigrationScriptAsync(targetKey, cancellationToken);
    }

    public void RunPendingUpdates(SpoUpdateUnit unit, string? dataLayer = null) => Layer(dataLayer).RunPendingUpdates(unit);

    public Task RunPendingUpdatesAsync(SpoUpdateUnit unit, string? dataLayer = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Layer(dataLayer).RunPendingUpdatesAsync(unit, cancellationToken);
    }

    public void RunPendingUpdates(SpoUpdateUnit unit, string? dataLayer, string targetKey) => Resolved(dataLayer).RunPendingUpdates(targetKey, unit);

    public Task RunPendingUpdatesAsync(SpoUpdateUnit unit, string? dataLayer, string targetKey, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Resolved(dataLayer).RunPendingUpdatesAsync(targetKey, unit, cancellationToken);
    }

    public Task<SpoAvailabilityResult> CheckAvailabilityAsync(string? dataLayer = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Layer(dataLayer).Availability.CheckAsync(cancellationToken);
    }

    public ISpoAvailabilityMonitor Availability(string? dataLayer = null) => Layer(dataLayer).Availability;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
            return;
        foreach (var layer in all)
            layer.Dispose();
        foreach (var layer in resolved)
            layer.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
            return;
        foreach (var layer in all)
            await layer.DisposeAsync().ConfigureAwait(false);
        foreach (var layer in resolved)
            await layer.DisposeAsync().ConfigureAwait(false);
    }
}
