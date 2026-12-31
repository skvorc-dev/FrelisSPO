using Frelis.SPO.Abstractions.Availability;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Protection;

namespace Frelis.SPO.Hosting;

/// <summary>
/// The setup of one data layer for <see cref="SpoServiceCollectionExtensions.AddSpo(Microsoft.Extensions.DependencyInjection.IServiceCollection, SpoModelDefinition, Action{SpoHostingOptions})"/>
/// (D-85, D-113, card P1.F9.3a). The configuration section fills it first; the <c>configure</c> action runs after and may change
/// anything, or add what configuration cannot hold through <see cref="DataLayer"/>.
/// </summary>
/// <remarks>
/// Experimental (D-64). When <see cref="Database"/> is set, the layer's provider is chosen by that key with
/// <see cref="ConnectionString"/> and <see cref="ProviderOptions"/> when the factory of ObjectSpaces is created. A provider chosen in
/// code on <see cref="DataLayer"/> as well is an error that names the layer: set <see cref="Database"/> to null to use the one in code.
/// </remarks>
public sealed class SpoHostingOptions
{
    /// <summary>The layer's options; for a provider chosen in code, for example <c>o.DataLayer.UseSqlite(connectionString, hook)</c>.</summary>
    public SpoDataLayerOptions DataLayer { get; } = new();

    /// <summary>The provider key (<c>sqlite</c>, <c>postgresql</c>, <c>sqlserver</c>), or null when the provider is chosen in code. Configuration key <c>Database</c>.</summary>
    public string? Database { get; set; }

    /// <summary>
    /// The connection string given to the provider chosen by <see cref="Database"/>. Configuration key <c>ConnectionString</c>, or
    /// <c>ConnectionStringName</c> resolved from the configuration's <c>ConnectionStrings</c>. Frelis SPO omits its value from diagnostics.
    /// Without a <see cref="Database"/> key, the layer ignores this string and, where Warning logging is enabled, logs its
    /// setting name when the factory is created. A layer with <c>UseResolver</c> refuses it: creating the factory throws <see cref="ArgumentException"/>.
    /// </summary>
    public string? ConnectionString { get; set; }

    /// <summary>
    /// The provider's own settings, passed to its factory as they are; keys ignore case. Configuration section <c>Options</c>.
    /// Without a <see cref="Database"/> key, the layer ignores these settings and, where Warning logging is enabled, logs their names when the factory is created.
    /// </summary>
    public IDictionary<string, string?> ProviderOptions { get; } = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

    /// <summary>The layer's schema mode, or null for the definition's. Configuration key <c>SchemaMode</c>; the same as <see cref="SpoDataLayerOptions.SchemaMode"/>.</summary>
    public SpoSchemaMode? SchemaMode
    {
        get => DataLayer.SchemaMode;
        set => DataLayer.SchemaMode = value;
    }

    /// <summary>The layer's lock wait, or null for the definition's. Configuration key <c>LockWait</c>; the same as <see cref="SpoDataLayerOptions.LockWait"/>.</summary>
    public TimeSpan? LockWait
    {
        get => DataLayer.LockWait;
        set => DataLayer.LockWait = value;
    }

    /// <summary>Whether the layer loads explicitly, or null for the definition's. Configuration key <c>ExplicitLoading</c>; the same as <see cref="SpoDataLayerOptions.ExplicitLoading"/>.</summary>
    public bool? ExplicitLoading
    {
        get => DataLayer.ExplicitLoading;
        set => DataLayer.ExplicitLoading = value;
    }

    /// <summary>Whether the layer may create system ObjectSpaces; false by default (D-166). Configuration key <c>AllowSystemObjectSpace</c>; the same as <see cref="SpoDataLayerOptions.AllowSystemObjectSpace"/>.</summary>
    public bool AllowSystemObjectSpace
    {
        get => DataLayer.AllowSystemObjectSpace;
        set => DataLayer.AllowSystemObjectSpace = value;
    }

    /// <summary>The largest page size of the layer, or null for the definition's. Configuration key <c>MaxPageSize</c>; the same as <see cref="SpoDataLayerOptions.MaxPageSize"/>.</summary>
    public int? MaxPageSize
    {
        get => DataLayer.MaxPageSize;
        set => DataLayer.MaxPageSize = value;
    }

    /// <summary>
    /// How the layer's database is checked at start and watched while the host runs (D-185, card P1.F9.6): interval, retry delays,
    /// timeout, on or off. Set in code only; the same as <see cref="SpoDataLayerOptions.Availability"/>.
    /// </summary>
    /// <remarks>
    /// Experimental (D-64). For a layer on PostgreSQL or SQL Server the host checks the database before it starts, retries after a failure
    /// as <see cref="SpoAvailabilityOptions.RetryDelays"/> says, and fails <c>Host.StartAsync</c> with <c>SPO1351</c> after the last retry.
    /// A layer on SQLite is not checked.
    /// </remarks>
    public SpoAvailabilityOptions Availability => DataLayer.Availability;

    /// <summary>Sets the keys that sign the layer's <c>ToPageAfter</c> cursors; the first signs, every one verifies. Configuration key <c>Cursor:Keys</c>, a list of base64 keys.</summary>
    /// <param name="keys">One to eight distinct secrets of 32 to 1,024 bytes each. The method copies the keys.</param>
    /// <returns>These options, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="keys"/> is null.</exception>
    /// <exception cref="ArgumentException">The key count, size or uniqueness requirement was violated.</exception>
    public SpoHostingOptions UseCursorKeys(IEnumerable<ReadOnlyMemory<byte>> keys)
    {
        DataLayer.UseCursorKeys(keys);
        return this;
    }

    /// <summary>Sets where the layer gets the root keys of its tenants, which protect fields marked <c>[SpoGdpr]</c> or <c>[SpoPrivacy]</c> (D-93). Configuration section <c>Keys</c> (<c>Provider</c>: <c>Configuration</c> or <c>Database</c>; <c>Root</c>, <c>Tenants</c>, <c>ServerKey</c>); the same as <see cref="SpoDataLayerOptions.UseTenantKeys"/>.</summary>
    /// <param name="provider">The provider; see <see cref="SpoTenantKeys"/>.</param>
    /// <param name="cacheTime">How long an unwrapped key stays in memory; null takes 5 minutes.</param>
    /// <param name="checkInterval">How often a cache hit may check the tenant's key version in the database. Null uses 10 seconds. Zero checks at every use.</param>
    /// <returns>These options, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="provider"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="cacheTime"/> is outside one second to one day,
    /// or <paramref name="checkInterval"/> is outside zero to one day.</exception>
    public SpoHostingOptions UseTenantKeys(ISpoTenantKeyProvider provider, TimeSpan? cacheTime = null, TimeSpan? checkInterval = null)
    {
        DataLayer.UseTenantKeys(provider, cacheTime, checkInterval);
        return this;
    }

    /// <summary>Supplies the execution context of the layer's scoped ObjectSpace from the scope's services (card P1.F9.3b).</summary>
    /// <param name="context">Called once per scope, when the scope first resolves the ObjectSpace; returns the context, or null for the empty one.</param>
    /// <returns>These options, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="context"/> is null.</exception>
    /// <remarks>
    /// The context supplies the user, tenant and company scope for the request. An execution context supplied by the
    /// ASP.NET Core authentication or middle-tier server middleware takes precedence. Calling this method again
    /// replaces the earlier function.
    /// </remarks>
    public SpoHostingOptions UseScopeContext(Func<IServiceProvider, ISpoExecutionContext?> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        ScopeContext = context;
        return this;
    }

    /// <summary>Supplies the token that cancels the calls of the layer's scoped ObjectSpace, such as the aborted token of a web request (card P1.F9.3b).</summary>
    /// <param name="cancellation">Called once per scope, when the scope first resolves the ObjectSpace; returns the token.</param>
    /// <returns>These options, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="cancellation"/> is null.</exception>
    /// <remarks>
    /// In ASP.NET Core, after <c>services.AddHttpContextAccessor()</c>:
    /// <c>o.UseScopeCancellation(sp =&gt; sp.GetRequiredService&lt;IHttpContextAccessor&gt;().HttpContext?.RequestAborted ?? default)</c>.
    /// The token cancels in-progress calls (see <see cref="SpoObjectSpaceOptions.RequestAborted"/>). When the ASP.NET Core
    /// authentication or middle-tier server middleware supplies the request token, that token takes precedence.
    /// Calling this method again replaces the earlier function.
    /// </remarks>
    public SpoHostingOptions UseScopeCancellation(Func<IServiceProvider, CancellationToken> cancellation)
    {
        ArgumentNullException.ThrowIfNull(cancellation);
        ScopeCancellation = cancellation;
        return this;
    }

    /// <summary>
    /// Makes the layer one resolved at run time (D-129, card P1.F10.13): its database is chosen by <paramref name="resolver"/> each time
    /// an ObjectSpace is created, for example a database per tenant.
    /// </summary>
    /// <param name="resolver">Creates the resolver from the container's root services, once, when the factory is built.</param>
    /// <returns>These options, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="resolver"/> is null.</exception>
    /// <remarks>
    /// The scoped ObjectSpace is created with the context of <see cref="UseScopeContext"/>, so the resolver sees the request's tenant.
    /// The layer names no database itself: <see cref="Database"/>, <see cref="ConnectionString"/> or a provider chosen on
    /// <see cref="DataLayer"/> is an error when the factory is built. The startup check leaves the layer out (its databases are not known
    /// at startup); the first use of a key activates it. Calling it again replaces the earlier function.
    /// </remarks>
    public SpoHostingOptions UseResolver(Func<IServiceProvider, ISpoDataLayerResolver> resolver)
    {
        ArgumentNullException.ThrowIfNull(resolver);
        Resolver = resolver;
        return this;
    }

    internal Func<IServiceProvider, ISpoDataLayerResolver>? Resolver { get; private set; }

    internal Func<IServiceProvider, ISpoExecutionContext?>? ScopeContext { get; private set; }

    internal Func<IServiceProvider, CancellationToken>? ScopeCancellation { get; private set; }
}
