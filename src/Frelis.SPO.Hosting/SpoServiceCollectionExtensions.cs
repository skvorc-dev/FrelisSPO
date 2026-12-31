using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Hosting.Resources;

namespace Frelis.SPO.Hosting;

/// <summary>
/// Registers the Frelis SPO data layers, the factory of ObjectSpaces and one ObjectSpace per scope, from configuration or code
/// (D-85, D-113, cards P1.F9.3a and P1.F9.3b).
/// </summary>
/// <remarks>
/// <para>
/// Experimental (D-64). Each call registers one data layer: the default one, or a named one. Configuration is read once, at the call;
/// there is no reload. A value that cannot be used is a <see cref="SpoConfigurationException"/> at the call. The factory
/// (<see cref="ISpoObjectSpaceFactory"/>, a singleton disposed with the container) is built from every registered layer when it is
/// first resolved; unknown keys are refused then, because a section may hold the sections of layers registered later.
/// </para>
/// <para>
/// A section's keys ignore case: <c>Mode</c> (<c>Direct</c> for this registration), <c>Database</c> (a provider key),
/// <c>ConnectionString</c> or <c>ConnectionStringName</c> (a name in the configuration's <c>ConnectionStrings</c>), <c>SchemaMode</c>,
/// <c>LockWait</c> (<c>[d.]hh:mm:ss[.fffffff]</c>, invariant culture), <c>ExplicitLoading</c> (<c>true</c> or <c>false</c>), <c>AllowSystemObjectSpace</c> (<c>true</c> or <c>false</c>), and the
/// provider's own settings under <c>Options</c>.
/// </para>
/// <para>
/// Services: <see cref="ISpoObjectSpaceFactory"/> (singleton); the default layer's <see cref="SpoModelDefinition"/> (singleton) and
/// a named layer's under its name as key; the default layer's <see cref="ISpoObjectSpace"/> (scoped), and a named layer's under its
/// name as key (<c>[FromKeyedServices("archive")]</c>; the key is the name as it was registered). <c>IEnumerable&lt;ISpoObjectSpace&gt;</c>
/// holds the default one only. A system ObjectSpace is never a service: create it from the factory, with a reason.
/// </para>
/// <para>
/// The scoped ObjectSpace is created when the scope first resolves it, with the context and token of
/// <see cref="SpoHostingOptions.UseScopeContext"/> and <see cref="SpoHostingOptions.UseScopeCancellation"/>, or the context and
/// token supplied by ASP.NET Core authentication or middle-tier server middleware. The ObjectSpace is disposed with the
/// scope: asynchronously under an <c>AsyncServiceScope</c>. It never commits: changes not committed by the end of the scope are
/// discarded, and with logging on one <c>Warning</c> names their count and classes. It serves one flow at a time; a second call while
/// one runs is SPO1010, so parallel work creates its own ObjectSpaces from the factory.
/// </para>
/// <para>
/// With a generic host, a hosted service activates every layer when the host starts (<c>IHostedLifecycleService.StartingAsync</c>),
/// so a wrong or old schema makes <c>Host.StartAsync</c> throw; without one, call <see cref="ISpoObjectSpaceFactory.ActivateAsync(CancellationToken)"/>
/// or let a layer activate at its first database call. A layer resolved at run time (<see cref="SpoHostingOptions.UseResolver"/>, card
/// P1.F10.13) is left out of that check: the first use of each target key activates its database. With an <c>ILoggerFactory</c> in the container, the trace writes to the
/// logger <c>Frelis.SPO</c>, never with a value or a connection string.
/// </para>
/// </remarks>
public static class SpoServiceCollectionExtensions
{
    /// <summary>The default configuration section of the default data layer.</summary>
    public const string DefaultSection = "Spo";

#pragma warning disable RS0026 // P1.F9.3a: the configuration forms and the code forms differ in a required parameter's type, so no call is ambiguous
    /// <summary>Registers the default data layer from a configuration section, then <paramref name="configure"/>.</summary>
    /// <param name="services">The service collection.</param>
    /// <param name="definition">The model definition of the layer.</param>
    /// <param name="configuration">The root configuration; it resolves <c>ConnectionStringName</c>.</param>
    /// <param name="section">The section of the layer.</param>
    /// <param name="configure">Runs after the section is read; may change anything, or choose the provider in code; or null.</param>
    /// <returns><paramref name="services"/>, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/>, <paramref name="definition"/>, <paramref name="configuration"/> or <paramref name="section"/> is null.</exception>
    /// <exception cref="ArgumentException">The section is empty or whitespace, or the default layer is already registered.</exception>
    /// <exception cref="SpoConfigurationException">A value of the section cannot be used.</exception>
    public static IServiceCollection AddSpo(this IServiceCollection services, SpoModelDefinition definition, IConfiguration configuration,
        string section = DefaultSection, Action<SpoHostingOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentException.ThrowIfNullOrWhiteSpace(section);
        return Register(services, null, definition, configuration, section, configure);
    }

    /// <summary>Registers the default data layer from code.</summary>
    /// <param name="services">The service collection.</param>
    /// <param name="definition">The model definition of the layer.</param>
    /// <param name="configure">Sets the layer up, for example <c>o.Database</c> and <c>o.ConnectionString</c>, or <c>o.DataLayer.UseSqlite(…)</c>.</param>
    /// <returns><paramref name="services"/>, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/>, <paramref name="definition"/> or <paramref name="configure"/> is null.</exception>
    /// <exception cref="ArgumentException">The default layer is already registered.</exception>
    public static IServiceCollection AddSpo(this IServiceCollection services, SpoModelDefinition definition, Action<SpoHostingOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        return Register(services, null, definition, null, null, configure);
    }

    /// <summary>Registers a named data layer from a configuration section, then <paramref name="configure"/> (D-113).</summary>
    /// <param name="services">The service collection.</param>
    /// <param name="name">The layer's name, unique ignoring case.</param>
    /// <param name="definition">The model definition of the layer: the full model or a module subset.</param>
    /// <param name="configuration">The root configuration; it resolves <c>ConnectionStringName</c>.</param>
    /// <param name="section">The section of the layer; null is <c>Spo:</c> followed by <paramref name="name"/>.</param>
    /// <param name="configure">Runs after the section is read; or null.</param>
    /// <returns><paramref name="services"/>, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/>, <paramref name="name"/>, <paramref name="definition"/> or <paramref name="configuration"/> is null.</exception>
    /// <exception cref="ArgumentException">The name is empty or whitespace, or the layer name is already registered.</exception>
    /// <exception cref="SpoConfigurationException">A value of the section cannot be used.</exception>
    public static IServiceCollection AddSpo(this IServiceCollection services, string name, SpoModelDefinition definition, IConfiguration configuration,
        string? section = null, Action<SpoHostingOptions>? configure = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(configuration);
        return Register(services, name, definition, configuration, section ?? ConfigurationPath.Combine(DefaultSection, name), configure);
    }

    /// <summary>Registers a named data layer from code (D-113).</summary>
    /// <param name="services">The service collection.</param>
    /// <param name="name">The layer's name, unique ignoring case.</param>
    /// <param name="definition">The model definition of the layer: the full model or a module subset.</param>
    /// <param name="configure">Sets the layer up.</param>
    /// <returns><paramref name="services"/>, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/>, <paramref name="name"/>, <paramref name="definition"/> or <paramref name="configure"/> is null.</exception>
    /// <exception cref="ArgumentException">The name is empty or whitespace, or the layer name is already registered.</exception>
    public static IServiceCollection AddSpo(this IServiceCollection services, string name, SpoModelDefinition definition, Action<SpoHostingOptions> configure)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(configure);
        return Register(services, name, definition, null, null, configure);
    }

    /// <summary>
    /// Registers the default data layer from a model builder and a configuration section, which may hold <c>Files</c> (card P1.F5d.13).
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="model">The model builder, not yet defined: the section <c>Files</c> shapes the file tables, so it must be read before the model is.</param>
    /// <param name="configuration">The root configuration; it resolves <c>ConnectionStringName</c>.</param>
    /// <param name="section">The section of the layer.</param>
    /// <param name="configure">Runs after the section is read; may change anything, or choose the provider in code; or null.</param>
    /// <returns><paramref name="services"/>, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/>, <paramref name="model"/>, <paramref name="configuration"/> or <paramref name="section"/> is null.</exception>
    /// <exception cref="ArgumentException">The section is empty or whitespace, or the default layer is already registered.</exception>
    /// <exception cref="SpoConfigurationException">A value of the section cannot be used, or it has <c>Files</c> and the model has no file storage.</exception>
    /// <remarks>
    /// <para>
    /// The section <c>Files</c> has the keys <c>SoftDelete:File</c>, <c>SoftDelete:Image</c>, <c>Versioning:File</c>, <c>Versioning:Image</c>, <c>MaxSize</c>
    /// (<c>"20MB"</c>), <c>MaxPixels</c>, <c>AllowedTypes</c> (a list of media types), <c>StagingRoot</c> and <c>Stores:&lt;name&gt;:Root</c>, where the name
    /// is a member of the enum of <c>UseFileStorage</c> and the store becomes a file-system store. A key not listed is an error, not ignored.
    /// </para>
    /// <para>
    /// The code of <c>UseFileStorage</c> wins over the configuration, and the configuration over the model-wide switches: a switch, the staging folder
    /// or a store the code set is not changed. Limits only add up: the stricter of the code and the configuration holds.
    /// A definition made earlier has no <c>Files</c> section: the other overloads refuse the key (SPO1136). Experimental (D-64).
    /// </para>
    /// </remarks>
    public static IServiceCollection AddSpo(this IServiceCollection services, SpoModelBuilder model, IConfiguration configuration,
        string section = DefaultSection, Action<SpoHostingOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentException.ThrowIfNullOrWhiteSpace(section);
        return Register(services, null, model, configuration, section, configure);
    }

    /// <summary>Registers a named data layer from a model builder and a configuration section, which may hold <c>Files</c> (card P1.F5d.13).</summary>
    /// <param name="services">The service collection.</param>
    /// <param name="name">The layer's name, unique ignoring case.</param>
    /// <param name="model">The model builder, not yet defined; see <see cref="AddSpo(IServiceCollection, SpoModelBuilder, IConfiguration, string, Action{SpoHostingOptions})"/>.</param>
    /// <param name="configuration">The root configuration; it resolves <c>ConnectionStringName</c>.</param>
    /// <param name="section">The section of the layer; null is <c>Spo:</c> followed by <paramref name="name"/>.</param>
    /// <param name="configure">Runs after the section is read; or null.</param>
    /// <returns><paramref name="services"/>, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/>, <paramref name="name"/>, <paramref name="model"/> or <paramref name="configuration"/> is null.</exception>
    /// <exception cref="ArgumentException">The name is empty or whitespace, or the layer name is already registered.</exception>
    /// <exception cref="SpoConfigurationException">A value of the section cannot be used, or it has <c>Files</c> and the model has no file storage.</exception>
    public static IServiceCollection AddSpo(this IServiceCollection services, string name, SpoModelBuilder model, IConfiguration configuration,
        string? section = null, Action<SpoHostingOptions>? configure = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(configuration);
        return Register(services, name, model, configuration, section ?? ConfigurationPath.Combine(DefaultSection, name), configure);
    }
#pragma warning restore RS0026

    // Card P1.F5d.13: the file settings of the configuration are applied to the builder first, then the model is defined from it.
    private static IServiceCollection Register(IServiceCollection services, string? name, SpoModelBuilder model, IConfiguration configuration,
        string section, Action<SpoHostingOptions>? configure)
    {
        ArgumentNullException.ThrowIfNull(model);
        var files = configuration.GetSection(ConfigurationPath.Combine(section, SpoFilesConfigurationReader.Section));
        if (files.Exists())
        {
            var storeNames = model.FileStoreNames
                ?? throw new SpoConfigurationException(SpoConfigurationException.UnknownKey, files.Path, HostingMessages.UnknownKey(files.Path));
            model.UseFileConfiguration(SpoFilesConfigurationReader.Read(files, storeNames));
        }
        return Register(services, name, model.Define(), configuration, section, configure, filesRead: true);
    }

    private static IServiceCollection Register(IServiceCollection services, string? name, SpoModelDefinition definition, IConfiguration? configuration,
        string? section, Action<SpoHostingOptions>? configure, bool filesRead = false)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(definition);
        var options = new SpoHostingOptions();
        var read = configuration is null ? null : configuration.GetSection(section!); // Safe: a configuration comes with a section.
        if (read is not null)
            SpoConfigurationReader.Read(configuration!, read, options); // Safe: read is set only with a configuration.
        configure?.Invoke(options);

        Registrations(services).Add(new SpoHostingRegistrations.Layer(name, definition, options, read, filesRead));
        if (name is null)
        {
            services.AddSingleton(definition);
            services.AddScoped(sp => Scoped(sp, null, options));
        }
        else
        {
            services.AddKeyedSingleton(name, definition);
            services.AddKeyedScoped(name, (sp, _) => Scoped(sp, name, options));
        }
        return services;
    }

    // The scope's ObjectSpace: options from the scope's services, never a commit of its own; the container disposes it.
    // A middle-tier request (card P1.F26.7) sets its mapped identity and request token on the scope; they win over the layer's functions.
    private static ISpoObjectSpace Scoped(IServiceProvider services, string? name, SpoHostingOptions options)
    {
        var factory = services.GetRequiredService<ISpoObjectSpaceFactory>();
        var remote = services.GetService<SpoScopeOverride>();
        var context = remote is { IsSet: true } ? remote.Context : options.ScopeContext?.Invoke(services);
        var cancellation = remote is { IsSet: true } ? remote.Cancellation : options.ScopeCancellation?.Invoke(services) ?? default;
        var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = context, RequestAborted = cancellation }, name);
        if (remote is { ServerSide: true } && space is Core.ObjectSpace.SpoObjectSpace server)
            server.RunningSide = SpoHookSide.Server;
        return space;
    }

    private static SpoHostingRegistrations Registrations(IServiceCollection services)
    {
        foreach (var descriptor in services)
            if (descriptor.ServiceType == typeof(SpoHostingRegistrations) && descriptor.ImplementationInstance is SpoHostingRegistrations existing)
                return existing;
        var registrations = new SpoHostingRegistrations();
        services.AddSingleton(registrations);
        services.TryAddSingleton<ISpoObjectSpaceFactory>(sp => registrations.Build(sp, sp.GetService<ILoggerFactory>()));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, SpoStartupCheckService>());
        return registrations;
    }
}
