using Frelis.SPO.Core.Resources;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.ObjectSpace;

namespace Frelis.SPO.Core.Model;

/// <summary>Creates the ObjectSpace factory of an application from its data layers (D-85, D-113), with or without dependency injection.</summary>
/// <remarks>
/// <para>
/// Experimental (D-64). <c>SpoDataLayers.Create(d =&gt; d.Default(definition, provider, connectionString).Add("archive", subset, provider2, archive))</c>
/// binds each fixed layer to its provider at once, checking provider limits and capabilities without opening the database. A resolved
/// layer binds when the factory acquires a target. Fixed layers activate at explicit factory activation or on their first database call.
/// Resolved targets activate at explicit activation for their target key or on their first database call.
/// </para>
/// <para>The factory is meant to live as long as the application: one per application, safe to share between threads.</para>
/// </remarks>
public static class SpoDataLayers
{
    /// <summary>Creates the factory.</summary>
    /// <param name="configure">Registers the default layer (required) and any named layers.</param>
    /// <returns>The factory; dispose it when the application ends.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="configure"/> is null.</exception>
    /// <exception cref="ArgumentException">No default layer was registered, or a fixed layer selected zero or multiple providers.</exception>
    /// <exception cref="Frelis.SPO.Abstractions.Providers.SpoCapabilityMissingException">A layer's provider lacks a required capability (SPO1001).</exception>
    /// <exception cref="SpoModelException">A layer's definition does not fit its provider, for example a name over the identifier limit (SPO1003).</exception>
    public static ISpoObjectSpaceFactory Create(Action<SpoDataLayersBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var builder = new SpoDataLayersBuilder();
        configure(builder);
        if (!builder.Layers.Any(static layer => layer.Name is null))
            throw new ArgumentException("The factory needs a default data layer: call Default(...).", nameof(configure));
        var layers = new List<SpoDataLayer>();
        var resolved = new List<SpoResolvedDataLayer>();
        try
        {
            foreach (var entry in builder.Layers)
            {
                if (entry.Resolver is { } resolver)
                {
                    resolved.Add(new SpoResolvedDataLayer(entry.Name, entry.Definition, entry.Options, resolver));
                    continue;
                }
                var display = entry.Name ?? CoreMessages.DefaultDataLayer;
                if (entry.Options.Choices == 0 || entry.Options.Provider is not { } choice)
                    throw new ArgumentException(CoreMessages.ModelDataLayerProviderMissing(display), nameof(configure));
                if (entry.Options.Choices > 1)
                    throw new ArgumentException(CoreMessages.ModelDataLayerProviderTwice(display), nameof(configure));
                layers.Add(Bind(entry.Name, entry.Definition, entry.Options, choice, null));
            }
        }
        catch
        {
            foreach (var layer in layers)
                layer.Dispose();
            foreach (var layer in resolved)
                layer.Dispose();
            throw;
        }
        return new SpoObjectSpaceFactory(layers, resolved);
    }

    // A layer bound to the provider of its choice; for a resolved layer, one per target key (card P1.F10.13). A provider made here is
    // released again when the layer cannot be made.
    internal static SpoDataLayer Bind(string? name, SpoModelDefinition definition, SpoDataLayerOptions options, SpoDataLayerOptions.ProviderChoice choice, string? targetKey)
    {
        var display = targetKey is null ? name ?? CoreMessages.DefaultDataLayer : $"{name ?? CoreMessages.DefaultDataLayer} [{targetKey}]";
        var (provider, connectionString, owned) = ResolveProvider(display, choice);
        try
        {
            return new SpoDataLayer(name, definition, provider, connectionString, options, owned, targetKey);
        }
        catch
        {
            if (owned)
                SpoDataLayer.Release(provider);
            throw;
        }
    }

    // The provider a layer chose, exactly once (P1.F9.2): ready, by key from the registry, or through a factory. A provider made here
    // belongs to the layer; a driver exception from making it is SPO1132, which never shows the connection string.
    private static (ISpoProvider Provider, string? ConnectionString, bool Owned) ResolveProvider(string display, SpoDataLayerOptions.ProviderChoice choice)
    {
        if (choice.Ready is { } ready)
            return (ready, Fit(ready, choice.Settings?.ConnectionString), choice.Owned);
        var settings = choice.Settings;
        ISpoProvider created;
        try
        {
            created = choice.Make is { } make ? make()
                : (choice.Factory ?? SpoProviderRegistry.Resolve(choice.Key!)).Create(settings!); // Safe: a key or a factory comes with settings.
        }
        catch (Exception ex) when (SpoDataLayer.IsDriverException(ex))
        {
            throw new SpoModelException(SpoModelException.DataLayerOpenFailed,
                CoreMessages.ModelDataLayerOpenFailed(display, SpoProviderSettings.ConnectionStringKey, ex.GetType().Name), ex);
        }
        try
        {
            ArgumentNullException.ThrowIfNull(created, nameof(choice));
            return (created, created.HasConnectionSource && choice.Make is null ? null : Fit(created, settings?.ConnectionString), true);
        }
        catch
        {
            if (created is not null)
                SpoDataLayer.Release(created);
            throw;
        }
    }

    // SPO1032: a provider with its own connection source takes no connection string; any other needs one.
    private static string? Fit(ISpoProvider provider, string? connectionString)
    {
        if (connectionString is null && !provider.HasConnectionSource)
            throw new SpoModelException(SpoModelException.ConnectionStringMismatch, CoreMessages.ModelConnectionStringRequired(provider.Name));
        if (connectionString is not null && provider.HasConnectionSource)
            throw new SpoModelException(SpoModelException.ConnectionStringMismatch, CoreMessages.ModelConnectionStringNotSupported(provider.Name));
        return connectionString;
    }
}
