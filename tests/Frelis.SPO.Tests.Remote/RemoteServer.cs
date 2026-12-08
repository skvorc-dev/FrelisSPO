using System.Reflection;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Frelis.SPO.Core.Remote;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Hosting;
using Frelis.SPO.MiddleTier;
using Frelis.SPO.MiddleTier.Client;

namespace Frelis.SPO.Tests.Remote;

/// <summary>
/// One in-process middle-tier server for one suite model over one test database, and the clients that reach it (card P1.F26.12a).
/// </summary>
/// <remarks>
/// The server serves the suite's own definition (with the request log the middle tier requires) on the provider instance the suite built its model
/// with, and exposes every entity of the model for every operation and for substring search, with limits high enough that the suites' data fits:
/// the suites test the ORM, the middle tier's own limits and allowlist are tested in the middle-tier test projects. The identity of a client is the
/// execution context the suite opened with (user, tenant, roles, companies), carried as the bearer token the test scheme trusts.
/// </remarks>
internal sealed class RemoteServer : IDisposable
{
    private const string Scheme = "RemoteConformance";
    private static readonly byte[] CursorKey = [.. Enumerable.Range(1, 32).Select(static i => (byte)i)];

    private readonly WebApplication app;
    private readonly SpoModelDefinition definition;
    private readonly Dictionary<string, ServiceProvider> clients = new(StringComparer.Ordinal);
    private readonly Lock gate = new();
    private long syncRoundTrips;

    private RemoteServer(WebApplication app, SpoModelDefinition definition)
    {
        this.app = app;
        this.definition = definition;
    }

    /// <summary>Starts a server for <paramref name="model"/>'s definition over the database of the model's provider.</summary>
    /// <param name="model">The suite's model, built with the real provider.</param>
    /// <param name="connectionString">The connection string for each open, or null where the provider carries the database.</param>
    /// <remarks>The server signs and checks cursors with the model's key ring, so a suite that counts or rotates the keys of its model sees the server's.</remarks>
    /// <param name="sharesTheTestFlow">Whether each request runs in the async flow of the call that sent it (<c>ProviderDatabase.ServerSharesTheTestFlow</c>).</param>
    public static RemoteServer Start(SpoModel model, string? connectionString, bool sharesTheTestFlow = false) =>
        Start(model.Definition ?? throw new InvalidOperationException("The model was not bound from a definition."), model.Provider, connectionString,
            layer: o => o.UseCursorKeyRing(model.CursorKeys), sharesTheTestFlow: sharesTheTestFlow);

    /// <summary>
    /// Starts a server for <paramref name="definition"/> over the database <paramref name="provider"/> reaches (card P1.F26.12b): with the data layer's own
    /// options (a write gate, field access), an allowlist of the test's own (every entity for every operation and search when null), and middleware
    /// that runs before the routes.
    /// </summary>
    public static RemoteServer Start(SpoModelDefinition definition, Frelis.SPO.Abstractions.Providers.ISpoProvider provider, string? connectionString,
        Action<SpoDataLayerOptions>? layer = null, Action<SpoMiddleTierOptions>? expose = null, Action<IApplicationBuilder>? pipeline = null,
        bool sharesTheTestFlow = false)
    {
        // No reload of appsettings: a watched configuration file takes an inotify instance per server on Linux that outlives the disposed host
        // (measured: every server disposed, yet hundreds of instances open under load), and a suite run starts thousands of servers; three suites in parallel reached the per-user limit (1024) and every
        // further start failed with an IOException (P1.F26.29). The servers read no configuration file anyway.
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = "Production",
            Args = ["--hostBuilder:reloadConfigOnChange=false"],
        });
        // Where the test asks for it, a request runs in the caller's execution context, so the per-test script of a suite's hooks (an AsyncLocal of
        // the test's flow) is the one the server's copies of the hooks read and write (ProviderDatabase.ServerSharesTheTestFlow).
        builder.WebHost.UseTestServer(o => o.PreserveExecutionContext = sharesTheTestFlow);
        builder.Logging.ClearProviders();
        if (Environment.GetEnvironmentVariable("SPO_REMOTE_DIAG") is { Length: > 0 } diagFile)
            builder.Logging.AddProvider(new DiagLoggerProvider(diagFile));
        // A frozen clock: the server stamps every cursor with its issue time, so two cursors of the same position must be equal on a slow provider too.
        builder.Services.AddSingleton<TimeProvider>(new FrozenClock());
        builder.Services.AddSpo(definition.WithRemoteRequestLog(), o =>
        {
            o.DataLayer.UseProvider(provider, connectionString);
            // The suite's own key ring where its model has one (the server signs and checks with it, as the suite's model would); a fixed key else.
            if (definition.Options.CursorKeys is null)
                o.DataLayer.UseCursorKeys([CursorKey]);
            layer?.Invoke(o.DataLayer);
        });
        builder.Services.AddAuthentication(Scheme).AddScheme<AuthenticationSchemeOptions, IdentityTokenHandler>(Scheme, null);
        builder.Services.AddSpoMiddleTier(o =>
        {
            if (expose is null)
                foreach (var type in EntityTypes(definition))
                    Expose(o, type);
            else
                expose(o);
            o.MapIdentity(IdentityToken.Identity);
            o.MaxBodyBytes = 256L * 1024 * 1024;
            o.MaxChangeSetEntries = 1_000_000;
            o.MaxChangeSetFields = 100_000;
            o.MaxFilterDepth = 256;
            o.MaxFilterNodes = 100_000;
            o.MaxInItems = 1_000_000;
            o.MaxFilterLiteralLength = 1_000_000;
            o.MaxPageSize = int.MaxValue - 1; // the model's own MaxPageSize still applies
            o.MaxIncludeDepth = 64;
            o.MaxCompanies = 1024;
            o.MinSearchTermLength = 1;
            o.MaxSearchClauses = 1024;
            o.Timeout = TimeSpan.FromMinutes(10);
        });
        var app = builder.Build();
        // TestServer completes the response body before its OnCompleted callbacks dispose the automatic request scope.
        // Own the scope inside the pipeline so a finished response lets the fixture safely delete its SQLite database.
        app.Use(async (http, next) =>
        {
            await using var scope = app.Services.CreateAsyncScope();
            http.RequestServices = scope.ServiceProvider;
            await next(http);
        });
        app.UseAuthentication();
        pipeline?.Invoke(app);
        app.MapSpoMiddleTier("/spo");
        try
        {
            Run(() => app.StartAsync());
        }
        catch
        {
            // A start the test expects to fail (a schema the server's check refuses) must not leave the host and its data layer behind: their
            // connections would stay open on a database file the test then deletes.
            Run(() => app.DisposeAsync().AsTask());
            throw;
        }
        return new RemoteServer(app, definition);
    }

    /// <summary>How many requests the clients of this server sent synchronously.</summary>
    public long SyncRoundTrips => Interlocked.Read(ref syncRoundTrips);

    /// <summary>The definition the server serves (without its request log) and the clients use.</summary>
    public SpoModelDefinition Definition => definition;

    /// <summary>The middle-tier client of the identity of <paramref name="context"/> (a default user when null), for <c>GetCommitOutcomeAsync</c>.</summary>
    public SpoMiddleTierObjectSpaceFactory Client(ISpoExecutionContext? context) =>
        ClientOf(IdentityToken.Of(context, definition.Options.TenantMode, definition.Options.CompanyMode)).GetRequiredService<SpoMiddleTierObjectSpaceFactory>();

    /// <summary>
    /// Sends a raw request to <paramref name="route"/> as a hostile client could (card P1.F26.12b): the identity of <paramref name="context"/>, the model
    /// fingerprint, a fresh request id unless one is given, and the company selection of the context unless <paramref name="companies"/> names another.
    /// </summary>
    public async Task<(int Status, SpoWireError? Error, string Body)> SendAsync(string route, string body, ISpoExecutionContext? context,
        Guid? requestId = null, string? companies = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/spo/v1/" + route) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer",
            IdentityToken.Of(context, definition.Options.TenantMode, definition.Options.CompanyMode));
        request.Headers.Add(SpoWireProtocol.ModelHeader, SpoModelFingerprint.Of(definition));
        request.Headers.Add(SpoWireProtocol.RequestHeader, (requestId ?? Guid.CreateVersion7()).ToString());
        var selection = companies ?? (context is null || !definition.Options.CompanyMode ? null : SpoWireProtocol.FormatCompanies(Companies(context)));
        if (!string.IsNullOrEmpty(selection))
            request.Headers.Add(SpoWireProtocol.CompaniesHeader, selection);
        using var client = new HttpClient(app.GetTestServer().CreateHandler()) { BaseAddress = new Uri("https://server.test/") };
        using var response = await client.SendAsync(request).ConfigureAwait(false);
        var text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
        var error = (int)response.StatusCode >= 400 && text.Length > 0
            ? SpoWireJson.Read(Encoding.UTF8.GetBytes(text), SpoWireJsonContext.Default.SpoWireError)
            : null;
        return ((int)response.StatusCode, error, text);
    }

    /// <summary>Opens a client ObjectSpace for the identity of <paramref name="context"/> (a default user when null).</summary>
    public ISpoObjectSpace Open(ISpoExecutionContext? context, SpoObjectSpaceOptions? options)
    {
        var client = ClientOf(IdentityToken.Of(context, definition.Options.TenantMode, definition.Options.CompanyMode));

        // The client chooses its companies from the identity's list, the current one first; the server builds the context, so none is passed.
        var companies = context is null || !definition.Options.CompanyMode ? [] : Companies(context);
        var objectSpace = options is null
            ? null
            : new SpoObjectSpaceOptions { Timeout = options.Timeout, RequestAborted = options.RequestAborted, ExplicitLoading = options.ExplicitLoading };
        return client.GetRequiredService<SpoMiddleTierObjectSpaceFactory>()
            .CreateObjectSpace(new SpoMiddleTierObjectSpaceOptions { CompanyIds = companies, ObjectSpace = objectSpace });
    }

    private ServiceProvider ClientOf(string token)
    {
        lock (gate)
        {
            if (!clients.TryGetValue(token, out var client))
            {
                var services = new ServiceCollection();
                services.AddSpoMiddleTierClient(definition, o =>
                {
                    o.BaseAddress = new Uri("https://server.test/spo/");
                    o.Handler = new SyncHandler(app.GetTestServer().CreateHandler(), this);
                    o.AccessToken = (_, _) => ValueTask.FromResult<string?>(token);
                    o.AccessTokenSync = _ => token;
                    o.MaxResponseBytes = 256L * 1024 * 1024;
                    o.Timeout = TimeSpan.FromMinutes(10);
                });
                client = services.BuildServiceProvider();
                clients.Add(token, client);
            }
            return client;
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            foreach (var client in clients.Values)
                client.Dispose();
            clients.Clear();
        }
        Run(() => app.StopAsync());
        Run(() => app.DisposeAsync().AsTask());
    }

    private static Guid[] Companies(ISpoExecutionContext context)
    {
        var list = new List<Guid>();
        if (context.CurrentCompanyId is { } current)
            list.Add(current);
        list.AddRange(context.ActiveCompanyIds.Where(id => id != context.CurrentCompanyId).Order());
        return [.. list];
    }

    // Test infrastructure, so reflection is fine here: the middle tier exposes a class by its type, and a definition names its entities by name.
    // Every class of the suite's model except security tables, which the middle tier refuses to expose (card P1.F14.21):
    // a suite whose model contains one still runs remotely on its other classes.
    private static IEnumerable<Type> EntityTypes(SpoModelDefinition definition)
    {
        var byId = definition.Entities.ToDictionary(static e => e.Id);
        foreach (var entity in definition.Entities)
            if (!(entity.Hierarchy is { } hierarchy && byId.TryGetValue(hierarchy.RootId, out var root) ? root : entity).SecurityRelevant)
                yield return FindType(entity.ClrName) ?? throw new InvalidOperationException($"The entity class '{entity.ClrName}' was not found.");
    }

    private static Type? FindType(string clrName)
    {
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            // A nested class is named with dots in the model and with '+' by the runtime.
            var name = clrName;
            while (true)
            {
                if (assembly.GetType(name, throwOnError: false) is { } type)
                    return type;
                var dot = name.LastIndexOf('.');
                if (dot < 0)
                    break;
                name = name[..dot] + "+" + name[(dot + 1)..];
            }
        }
        return null;
    }

    private static readonly MethodInfo ExposeMethod = typeof(SpoMiddleTierOptions).GetMethod(nameof(SpoMiddleTierOptions.Expose))!; // Safe: a public method of the middle tier.

    private static void Expose(SpoMiddleTierOptions options, Type type)
    {
        if (!typeof(SPOLiteObject).IsAssignableFrom(type))
            throw new InvalidOperationException($"'{type.FullName}' is not an entity class.");
        ExposeMethod.MakeGenericMethod(type).Invoke(options, [SpoRemoteAccess.All | SpoRemoteAccess.Search]);
    }

    // The test server's handlers are async; the server runs in this process, so blocking a thread pool thread on them cannot deadlock.
    private static void Run(Func<Task> work) => Task.Run(work).GetAwaiter().GetResult();

    /// <summary>Gives the test server's handler a synchronous <c>Send</c>, which the synchronous ObjectSpace members use.</summary>
    private sealed class SyncHandler(HttpMessageHandler inner, RemoteServer server) : DelegatingHandler(inner)
    {
        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref server.syncRoundTrips);
            return Task.Run(() => SendAsync(request, cancellationToken), CancellationToken.None).GetAwaiter().GetResult();
        }
    }
}

/// <summary>The identity of a suite's execution context as a bearer token: user, tenant, roles and companies, base64 of a line each.</summary>
internal static class IdentityToken
{
    // A tenant or companies outside their mode would not fit the client's model (the session check), so they travel only with the mode.
    public static string Of(ISpoExecutionContext? context, bool tenantMode, bool companyMode)
    {
        var user = context?.UserId is { Length: > 0 } id ? id : "conformance";
        var tenant = tenantMode ? context?.TenantId?.ToString() ?? "" : "";
        var roles = context is null ? "" : string.Join('\u001f', context.Roles.Order(StringComparer.Ordinal));
        var companies = context is null || !companyMode ? "" : string.Join(',', context.ActiveCompanyIds.Append(context.CurrentCompanyId ?? Guid.Empty).Where(c => c != Guid.Empty).Distinct().Order());
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(string.Join('\n', user, tenant, roles, companies)));
    }

    public static ClaimsPrincipal Principal(string token)
    {
        var parts = Encoding.UTF8.GetString(Convert.FromBase64String(token)).Split('\n');
        var claims = new List<Claim> { new("sub", parts[0]) };
        if (parts[1].Length > 0)
            claims.Add(new Claim("tenant", parts[1]));
        claims.AddRange(parts[2].Split('\u001f', StringSplitOptions.RemoveEmptyEntries).Select(static r => new Claim("role", r)));
        claims.AddRange(parts[3].Split(',', StringSplitOptions.RemoveEmptyEntries).Select(static c => new Claim("company", c)));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, "RemoteConformance"));
    }

    public static SpoRemoteIdentity? Identity(ClaimsPrincipal user) => user.FindFirstValue("sub") is { } sub
        ? new SpoRemoteIdentity
        {
            UserId = sub,
            Roles = [.. user.FindAll("role").Select(static c => c.Value)],
            TenantId = user.FindFirstValue("tenant") is { } tenant ? Guid.Parse(tenant) : null,
            AllowedCompanyIds = [.. user.FindAll("company").Select(static c => Guid.Parse(c.Value))],
        }
        : null;
}

/// <summary>Trusts the bearer token of <see cref="IdentityToken"/>: test infrastructure only.</summary>
internal sealed class IdentityTokenHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var header = Request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.Ordinal))
            return Task.FromResult(AuthenticateResult.NoResult());
        var principal = IdentityToken.Principal(header["Bearer ".Length..]);
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name)));
    }
}

/// <summary>With <c>SPO_REMOTE_DIAG</c> set to a file path, the test servers append their errors (the exception behind an SPO1225) to that file.</summary>
internal sealed class DiagLoggerProvider(string path) : ILoggerProvider
{
    public ILogger CreateLogger(string categoryName) => new DiagLogger(path);

    public void Dispose()
    {
    }

    private sealed class DiagLogger(string path) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Error;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= LogLevel.Error)
                lock (typeof(DiagLoggerProvider)) File.AppendAllText(path, "### LOG " + formatter(state, exception) + "\n" + exception?.ToString().Split('\n').Take(14).Aggregate("", (a, b) => a + b + "\n"));
        }
    }
}

/// <summary>A clock that never moves, so cursors issued at different moments of a test are equal.</summary>
internal sealed class FrozenClock : TimeProvider
{
    private static readonly DateTimeOffset Now = new(2026, 11, 24, 12, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => Now;
}
