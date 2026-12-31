using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Resources;
using Frelis.SPO.Hosting.Resources;

namespace Frelis.SPO.Hosting;

/// <summary>The data layers that <c>AddSpo</c> registered on one service collection, and the factory of ObjectSpaces built from them.</summary>
internal sealed class SpoHostingRegistrations
{
    private readonly List<Layer> layers = [];
    private static readonly Action<ILogger, string, string, Exception?> IgnoredProviderSettings =
        LoggerMessage.Define<string, string>(LogLevel.Warning, new EventId(2800, nameof(IgnoredProviderSettings)),
            "Data layer '{DataLayer}' has no Database key. Ignored provider settings: {IgnoredSettings}.");

    /// <summary>One registered layer: its name (null for the default), definition, options and the section it was read from, if any.</summary>
    internal sealed record Layer(string? Name, SpoModelDefinition Definition, SpoHostingOptions Options, IConfigurationSection? Section, bool FilesRead = false);

    internal IReadOnlyList<Layer> Layers => layers;

    public void Add(Layer layer)
    {
        if (layers.Exists(existing => string.Equals(existing.Name, layer.Name, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException(layer.Name is null
                ? "AddSpo already registered the default data layer."
                : $"AddSpo already registered a data layer named '{layer.Name}'.", nameof(layer));
        layers.Add(layer);
    }

    /// <summary>
    /// Builds the factory. The unknown keys of every section are refused first, now that every layer is known: a section may hold
    /// the sections of other layers (<c>Spo:Archive</c> inside <c>Spo</c>), whatever path they were given. With a logger factory, every
    /// layer's trace also writes to the logger <c>Frelis.SPO</c> (P1.F9.3b).
    /// </summary>
    public ISpoObjectSpaceFactory Build(IServiceProvider services, ILoggerFactory? loggerFactory)
    {
        var sections = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var layer in layers)
            if (layer.Section is { } section)
                sections.Add(section.Path);
        foreach (var layer in layers)
            if (layer.Section is { } section)
                SpoConfigurationReader.RefuseUnknownKeys(section, sections, layer.FilesRead);

        var logger = loggerFactory is null ? null : new SpoLoggerTrace(loggerFactory);
        var configurationLogger = loggerFactory?.CreateLogger("Frelis.SPO.Hosting");
        return SpoDataLayers.Create(builder =>
        {
            foreach (var layer in layers)
            {
                var options = OptionsOf(layer, configurationLogger);
                if (logger is not null)
                    options.Trace = layer.Definition.Options.Trace is { } own ? new SpoTraceFanOut(logger, own) : logger;
                builder.AddReady(layer.Name, layer.Definition, options, ResolverOf(layer, services));
            }
        });
    }

    // Card P1.F10.13: a resolved layer names no database of its own; its resolver is made once, from the root services.
    private static ISpoDataLayerResolver? ResolverOf(Layer layer, IServiceProvider services)
    {
        if (layer.Options.Resolver is not { } make)
            return null;
        return make(services) ?? throw new InvalidOperationException($"UseResolver of the data layer '{layer.Name ?? CoreMessages.DefaultDataLayer}' returned null.");
    }

    // A copy for this factory, with the provider chosen by key when Database is set.
    private static SpoDataLayerOptions OptionsOf(Layer layer, ILogger? logger)
    {
        if (layer.Options.Resolver is not null && (layer.Options.Database is { Length: > 0 } || layer.Options.ConnectionString is not null))
            throw new ArgumentException(HostingMessages.ResolverWithDatabase(layer.Name ?? CoreMessages.DefaultDataLayer), nameof(layer));
        var options = layer.Options.DataLayer.Copy();
        if (layer.Options.Database is not { Length: > 0 } key)
        {
            if (logger?.IsEnabled(LogLevel.Warning) == true)
            {
                var ignored = new List<string>();
                if (layer.Options.ConnectionString is not null)
                    ignored.Add(SpoConfigurationReader.ConnectionString);
                foreach (var setting in layer.Options.ProviderOptions.Keys.Order(StringComparer.OrdinalIgnoreCase))
                    ignored.Add(SpoConfigurationReader.Options + ":" + setting);
                if (ignored.Count != 0)
                    IgnoredProviderSettings(logger, layer.Name ?? CoreMessages.DefaultDataLayer, string.Join(", ", ignored), null);
            }
            if (layer.Section is not null && options.Choices == 0 && layer.Options.Resolver is null)
                throw new ArgumentException(HostingMessages.DatabaseMissing(PathOf(layer, SpoConfigurationReader.Database)), "configure");
            return options;
        }
        if (options.Choices > 0)
            throw new ArgumentException(HostingMessages.ProviderTwice(layer.Name ?? CoreMessages.DefaultDataLayer), nameof(layer));

        var settings = new List<KeyValuePair<string, string?>>();
        foreach (var setting in layer.Options.ProviderOptions)
        {
            if (string.Equals(setting.Key, SpoProviderSettings.ConnectionStringKey, StringComparison.OrdinalIgnoreCase) && layer.Options.ConnectionString is not null)
                throw SpoConfigurationReader.Twice(PathOf(layer, SpoConfigurationReader.ConnectionString), PathOf(layer, SpoConfigurationReader.Options + ":" + setting.Key));
            settings.Add(setting);
        }
        if (layer.Options.ConnectionString is { } connectionString)
            settings.Add(new(SpoProviderSettings.ConnectionStringKey, connectionString));
        if (SpoProviderRegistry.Find(key) is not { } factory)
        {
            var known = SpoProviderRegistry.Keys;
            throw new SpoModelException(SpoModelException.UnknownProviderKey,
                HostingMessages.DatabaseNotRegistered(PathOf(layer, SpoConfigurationReader.Database),
                    known.Count == 0 ? "-" : string.Join(", ", known)));
        }
        return options.UseProvider(factory, new SpoProviderSettings(settings));
    }

    private static string PathOf(Layer layer, string key) => layer.Section is { } section ? ConfigurationPath.Combine(section.Path, key) : key;
}
