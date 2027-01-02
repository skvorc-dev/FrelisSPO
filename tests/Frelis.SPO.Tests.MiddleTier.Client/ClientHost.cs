using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Frelis.SPO.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Hosting;
using Frelis.SPO.MiddleTier;
using Frelis.SPO.MiddleTier.Client;

namespace Frelis.SPO.Tests.MiddleTier.Client;

/// <summary>An in-process server over a real SQLite file; the bearer token is the user id (the test scheme trusts it).</summary>
internal sealed class ClientHost : IAsyncDisposable
{
    private readonly WebApplication app;
    private readonly string path;

    private ClientHost(WebApplication app, string path, bool loopback)
    {
        this.app = app;
        this.path = path;
        Server = loopback ? new SocketsHttpHandler { AllowAutoRedirect = false, MaxResponseDrainSize = 0 }
            : new SyncHandler(app.GetTestServer().CreateHandler());
        Address = loopback ? new Uri(app.Urls.Single() + "/spo/") : new Uri("https://server.test/spo/");
    }

    /// <summary>The server's handler with a synchronous <c>Send</c>, as the desktop handler has.</summary>
    public HttpMessageHandler Server { get; }

    /// <summary>The request base address for either transport.</summary>
    public Uri Address { get; }

    /// <summary>The server's services, to prepare and check data on its side.</summary>
    public IServiceProvider Services => app.Services;

    /// <param name="configure">Further middle-tier options; with <paramref name="definition"/> it also names the exposed classes.</param>
    /// <param name="services">Further services of the server.</param>
    /// <param name="definition">The served model; <see cref="ClientModel"/> with its classes exposed when null.</param>
    /// <param name="layer">Further options of the server's data layer.</param>
    /// <param name="loopback">Use Kestrel on a loopback socket so tests can observe a real HTTP connection ending.</param>
    public static async Task<ClientHost> StartAsync(Action<SpoMiddleTierOptions>? configure = null, Action<IServiceCollection>? services = null,
        SpoModelDefinition? definition = null, Action<SpoHostingOptions>? layer = null, bool loopback = false)
    {
        var path = Path.Combine(Path.GetTempPath(), $"spo-client-{Guid.CreateVersion7():N}.db");
        // No reload of appsettings: a watched configuration file takes an inotify instance per server on Linux that outlives the disposed host,
        // and a suite run starts thousands of servers. The test hosts read no configuration file anyway.
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = "Production",
            Args = ["--hostBuilder:reloadConfigOnChange=false"],
        });
        if (loopback)
            builder.WebHost.UseUrls("http://127.0.0.1:0");
        else
            builder.WebHost.UseTestServer().UseTestRequestScopes();
        builder.Logging.ClearProviders();
        builder.Services.AddSpo(definition ?? ClientModel.Definition(), o =>
        {
            (o.Database, o.ConnectionString) = ("sqlite", $"Data Source={path};Pooling=False");
            o.UseCursorKeys([Enumerable.Range(1, 32).Select(static i => (byte)i).ToArray()]); // the middle tier needs cursor keys outside Development
            layer?.Invoke(o);
        });
        builder.Services.AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions, BearerAsUserHandler>("Test", null);
        builder.Services.AddSpoMiddleTier(o =>
        {
            if (definition is null)
                o.Expose<ClInvoice>().Expose<ClOrder>().Expose<ClShipment>().Expose<ClTyped>();
            o.MapIdentity(user => user.FindFirstValue("sub") is { } sub
                ? new SpoRemoteIdentity { UserId = sub, Roles = [], AllowedCompanyIds = [] }
                : null);
            configure?.Invoke(o);
        });
        services?.Invoke(builder.Services);
        var app = builder.Build();
        app.UseAuthentication();
        app.MapSpoMiddleTier("/spo");
        await app.StartAsync();
        return new ClientHost(app, path, loopback);
    }

    /// <summary>A service provider with the client registered over <paramref name="handler"/>; the token callbacks come from the test.</summary>
    public static ServiceProvider Client(HttpMessageHandler handler, Action<SpoMiddleTierClientOptions>? configure = null, Action<IServiceCollection>? services = null,
        SpoModelDefinition? definition = null)
    {
        var collection = new ServiceCollection();
        services?.Invoke(collection);
        collection.AddSpoMiddleTierClient(definition ?? ClientModel.Definition(), o =>
        {
            o.BaseAddress = new Uri("https://server.test/spo/");
            o.Handler = handler;
            o.AccessToken = static (_, _) => ValueTask.FromResult<string?>("alice");
            o.AccessTokenSync = static _ => "alice";
            configure?.Invoke(o);
        });
        return collection.BuildServiceProvider();
    }

    public async ValueTask DisposeAsync()
    {
        await app.StopAsync();
        await app.DisposeAsync();
        Server.Dispose();
        // Windows refuses to delete a file a connection still holds: a request the test cancelled can still be closing its connection.
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var file in new[] { path, path + "-wal", path + "-shm", path + "-journal" })
            await DeleteAsync(file);
    }

    // The file is in the temp folder: when it stays locked after a second, it is left there rather than failing the test that already passed.
    private static async Task DeleteAsync(string file)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                File.Delete(file);
                return;
            }
            catch (IOException) when (attempt < 20)
            {
                await Task.Delay(50);
            }
            catch (IOException)
            {
                return;
            }
        }
    }
}

/// <summary>Makes <c>Send</c> work over a handler that only has <c>SendAsync</c> (the test server's); the server runs in process, so blocking is safe.</summary>
internal class SyncHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
{
    protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken) =>
        SendAsync(request, cancellationToken).GetAwaiter().GetResult();
}

/// <summary>A test double between the client and the server: records requests and can drop, cut, redirect or inflate an answer.</summary>
internal sealed class ScriptedHandler(HttpMessageHandler server) : SyncHandler(server)
{
    public List<(string Route, string? Authorization)> Requests { get; } = [];

    /// <summary>Decides per route what happens; null forwards to the server.</summary>
    /// <param name="route">The route of the request, its last path segment.</param>
    /// <param name="request">The request itself.</param>
    /// <param name="cancellationToken">The token of the request; it is cancelled when the client gives up, so a script waits on it and ends with the call.</param>
    public Func<string, HttpRequestMessage, CancellationToken, ValueTask<HttpResponseMessage?>>? Before { get; set; }

    /// <summary>Runs after the server answered: may throw to lose the answer.</summary>
    public Func<string, HttpResponseMessage, HttpResponseMessage>? After { get; set; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var route = request.RequestUri!.AbsolutePath[(request.RequestUri.AbsolutePath.LastIndexOf('/') + 1)..];
        lock (Requests)
            Requests.Add((route, request.Headers.Authorization?.Parameter));
        if (Before is not null && await Before(route, request, cancellationToken) is { } early)
            return early;
        var response = await base.SendAsync(request, cancellationToken);
        var after = After;
        if (after is null)
            return response;

        HttpResponseMessage? forwarded = null;
        try
        {
            forwarded = after(route, response);
            return forwarded;
        }
        finally
        {
            if (!ReferenceEquals(response, forwarded))
                response.Dispose();
        }
    }

    public int Count(string route)
    {
        lock (Requests)
            return Requests.Count(r => r.Route == route);
    }
}

internal sealed class BearerAsUserHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var header = Request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.Ordinal))
            return Task.FromResult(AuthenticateResult.NoResult());
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", header["Bearer ".Length..])], "Test"));
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, "Test")));
    }
}
