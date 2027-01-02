using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.Model;

/// <summary>Registers the data layers of a factory: the default layer and named ones (D-85, D-113); used by <see cref="SpoDataLayers.Create"/>.</summary>
/// <remarks>Experimental (D-64). Not thread-safe; it is used once, inside <c>Create</c>.</remarks>
public sealed class SpoDataLayersBuilder
{
    private readonly List<Entry> layers = [];

    /// <summary>One registered layer; a resolver makes it a layer resolved at run time (card P1.F10.13).</summary>
    internal sealed record Entry(string? Name, SpoModelDefinition Definition, SpoDataLayerOptions Options, ISpoDataLayerResolver? Resolver);

    internal SpoDataLayersBuilder()
    {
    }

    internal IReadOnlyList<Entry> Layers => layers;

#pragma warning disable RS0026 // D-113, P1.F9.2: the provider form and the options form differ in a required parameter, so no call is ambiguous
    /// <summary>Registers the default data layer, the one without a name.</summary>
    /// <param name="definition">The model definition of the layer, full or a subset.</param>
    /// <param name="provider">The provider; it stays owned by the application and is not disposed with the factory (D-59).</param>
    /// <param name="connectionString">The connection string, or null for a provider that owns its connection source. It never appears in a Frelis SPO message.</param>
    /// <param name="configure">Sets the layer's options; null keeps the definition's settings.</param>
    /// <returns>This builder, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> or <paramref name="provider"/> is null.</exception>
    /// <exception cref="ArgumentException">A default layer is already registered.</exception>
    /// <remarks>When the factory is created, a connection string that does not fit the provider is SPO1032.</remarks>
    public SpoDataLayersBuilder Default(SpoModelDefinition definition, ISpoProvider provider, string? connectionString = null, Action<SpoDataLayerOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(provider);
        return AddLayer(null, definition, options =>
        {
            options.UseProvider(provider, connectionString);
            configure?.Invoke(options);
        });
    }

    /// <summary>Registers the default data layer, with options that also choose its provider (card P1.F9.2).</summary>
    /// <param name="definition">The model definition of the layer, full or a subset.</param>
    /// <param name="configure">Chooses the provider, exactly once (for example <c>o.UseSqlite(connectionString)</c>), and sets the layer's options.</param>
    /// <returns>This builder, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> or <paramref name="configure"/> is null.</exception>
    /// <exception cref="ArgumentException">A default layer is already registered.</exception>
    /// <remarks>When the factory is created, a layer that chose no provider, or more than one, is an <see cref="ArgumentException"/> that names the layer.</remarks>
    public SpoDataLayersBuilder Default(SpoModelDefinition definition, Action<SpoDataLayerOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        return AddLayer(null, definition, configure);
    }

    /// <summary>Registers a named data layer, for example an archive or a reporting database.</summary>
    /// <param name="name">The layer's name; names are compared without regard to case.</param>
    /// <param name="definition">The model definition of the layer, full or a subset.</param>
    /// <param name="provider">The provider; it stays owned by the application and is not disposed with the factory (D-59).</param>
    /// <param name="connectionString">The connection string, or null for a provider that owns its connection source. It never appears in a Frelis SPO message.</param>
    /// <param name="configure">Sets the layer's options; null keeps the definition's settings.</param>
    /// <returns>This builder, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/>, <paramref name="definition"/>, or <paramref name="provider"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> is empty, consists only of whitespace, or is already registered.</exception>
    /// <remarks>When the factory is created, a connection string that does not fit the provider is SPO1032.</remarks>
    public SpoDataLayersBuilder Add(string name, SpoModelDefinition definition, ISpoProvider provider, string? connectionString = null, Action<SpoDataLayerOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(provider);
        return AddNamed(name, definition, options =>
        {
            options.UseProvider(provider, connectionString);
            configure?.Invoke(options);
        });
    }

    /// <summary>Registers a named data layer, with options that also choose its provider (card P1.F9.2).</summary>
    /// <param name="name">The layer's name; names are compared without regard to case.</param>
    /// <param name="definition">The model definition of the layer, full or a subset.</param>
    /// <param name="configure">Chooses the provider, exactly once, and sets the layer's options.</param>
    /// <returns>This builder, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/>, <paramref name="definition"/>, or <paramref name="configure"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> is empty, consists only of whitespace, or is already registered.</exception>
    public SpoDataLayersBuilder Add(string name, SpoModelDefinition definition, Action<SpoDataLayerOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        return AddNamed(name, definition, configure);
    }
#pragma warning restore RS0026

    /// <summary>
    /// Registers the default data layer as one resolved at run time: its database is chosen by <paramref name="resolver"/> each time
    /// an ObjectSpace is created, for example a database per tenant (D-129, card P1.F10.13).
    /// </summary>
    /// <param name="definition">The model definition of the layer, full or a subset.</param>
    /// <param name="resolver">Chooses the target (a key and its database) from the execution context.</param>
    /// <param name="configure">Sets the layer's options (schema mode, seams, <see cref="SpoDataLayerOptions.MaxResolvedLayers"/>); it must not choose a provider; or null.</param>
    /// <returns>This builder, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> or <paramref name="resolver"/> is null.</exception>
    /// <exception cref="ArgumentException">A default layer is already registered, or <paramref name="configure"/> chose a provider.</exception>
    public SpoDataLayersBuilder DefaultResolved(SpoModelDefinition definition, ISpoDataLayerResolver resolver, Action<SpoDataLayerOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(resolver);
        return AddLayer(null, definition, new SpoDataLayerOptions(), configure, resolver);
    }

    /// <summary>
    /// Registers a named data layer resolved at run time: its database is chosen by <paramref name="resolver"/> each time an ObjectSpace
    /// is created, for example a database per tenant (D-129, card P1.F10.13).
    /// </summary>
    /// <param name="name">The layer's name; names are compared without regard to case.</param>
    /// <param name="definition">The model definition of the layer, full or a subset.</param>
    /// <param name="resolver">Chooses the target (a key and its database) from the execution context.</param>
    /// <param name="configure">Sets the layer's options (schema mode, seams, <see cref="SpoDataLayerOptions.MaxResolvedLayers"/>); it must not choose a provider; or null.</param>
    /// <returns>This builder, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/>, <paramref name="definition"/>, or <paramref name="resolver"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> is empty, consists only of whitespace, or is already registered, or <paramref name="configure"/> chose a provider.</exception>
    /// <remarks>
    /// The factory keeps one activated layer per target key: its schema is checked once per database (D-122) and it has its own
    /// statement cache. <see cref="ISpoObjectSpaceFactory.Activate()"/> leaves the layer out; the first use of a key activates it.
    /// </remarks>
    public SpoDataLayersBuilder AddResolved(string name, SpoModelDefinition definition, ISpoDataLayerResolver resolver, Action<SpoDataLayerOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(resolver);
        return AddNamed(name, definition, new SpoDataLayerOptions(), configure, resolver);
    }

    // A layer whose options are ready (P1.F9.3a: the hosting registration made them); a null name is the default layer.
    internal SpoDataLayersBuilder AddReady(string? name, SpoModelDefinition definition, SpoDataLayerOptions options, ISpoDataLayerResolver? resolver = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        return name is null ? AddLayer(null, definition, options, null, resolver) : AddNamed(name, definition, options, null, resolver);
    }

    private SpoDataLayersBuilder AddNamed(string name, SpoModelDefinition definition, Action<SpoDataLayerOptions> configure) =>
        AddNamed(name, definition, new SpoDataLayerOptions(), configure, null);

    private SpoDataLayersBuilder AddNamed(string name, SpoModelDefinition definition, SpoDataLayerOptions options, Action<SpoDataLayerOptions>? configure,
        ISpoDataLayerResolver? resolver)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (layers.Exists(layer => string.Equals(layer.Name, name, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException($"A data layer named '{name}' is already registered.", nameof(name));
        return AddLayer(name, definition, options, configure, resolver);
    }

    private SpoDataLayersBuilder AddLayer(string? name, SpoModelDefinition definition, Action<SpoDataLayerOptions> configure) =>
        AddLayer(name, definition, new SpoDataLayerOptions(), configure, null);

    private SpoDataLayersBuilder AddLayer(string? name, SpoModelDefinition definition, SpoDataLayerOptions options, Action<SpoDataLayerOptions>? configure,
        ISpoDataLayerResolver? resolver)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (name is null && layers.Exists(static layer => layer.Name is null))
            throw new ArgumentException("A default data layer is already registered.", nameof(definition));
        configure?.Invoke(options);
        if (resolver is not null && options.Choices > 0)
            throw new ArgumentException($"The data layer '{name ?? "default"}' is resolved at run time: its resolver chooses the database of each target, so its options choose no provider.", nameof(configure));
        layers.Add(new(name, definition, options, resolver));
        return this;
    }
}
