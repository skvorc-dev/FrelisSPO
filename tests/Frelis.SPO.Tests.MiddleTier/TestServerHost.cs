using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Frelis.SPO.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Remote;
using Frelis.SPO.Hosting;
using Frelis.SPO.MiddleTier;
using Frelis.SPO.MiddleTier.Pipeline;

namespace Frelis.SPO.Tests.MiddleTier;

/// <summary>
/// An in-process ASP.NET Core server with the middle tier over a real SQLite file of one test. The test scheme authenticates a request
/// that carries <c>Test-User</c>; <c>Test-Tenant</c>, <c>Test-Role</c> and <c>Test-Company</c> become claims.
/// </summary>
internal sealed class TestServerHost : IAsyncDisposable
{
    public const string Scheme = "Test";

    /// <summary>The cursor key of every test server: the same one, so a cursor works across two servers.</summary>
    public static readonly byte[] CursorKey = Enumerable.Range(1, 32).Select(static i => (byte)i).ToArray();
    private readonly string path;

    private TestServerHost(WebApplication app, string path, string fingerprint)
    {
        App = app;
        this.path = path;
        Fingerprint = fingerprint;
        Client = app.GetTestClient();
    }

    public WebApplication App { get; }

    /// <summary>The test's SQLite file, for a test that holds a lock from outside the server.</summary>
    public string DatabasePath => path;

    public HttpClient Client { get; }

    public string Fingerprint { get; }

    public RemoteOperations Operations => App.Services.GetRequiredService<RemoteOperations>();

    /// <param name="definition">The served model; the default classes of <see cref="MiddleTierModel"/> when null.</param>
    public static async Task<TestServerHost> StartAsync(Action<SpoMiddleTierOptions>? configure = null, string environment = "Production",
        bool authentication = true, Action<SpoHostingOptions>? layer = null, TimeProvider? clock = null, SpoModelDefinition? definition = null,
        Action<IServiceCollection>? services = null, bool cursorKeys = true, Action<WebApplication>? pipeline = null)
    {
        var (app, path) = Build(configure, environment, authentication, layer, clock: clock, definition: definition, services: services, cursorKeys: cursorKeys);
        pipeline?.Invoke(app);
        app.MapSpoMiddleTier("/spo");
        await app.StartAsync();
        return new TestServerHost(app, path, SpoModelFingerprint.Of(definition ?? MiddleTierModel.Definition(clock: clock)));
    }

    /// <summary>Builds the application without mapping, for the startup checks.</summary>
    public static (WebApplication App, string Path) Build(Action<SpoMiddleTierOptions>? configure = null, string environment = "Production",
        bool authentication = true, Action<SpoHostingOptions>? layer = null, bool addMiddleTier = true, bool addSpo = true, bool requestLog = true,
        TimeProvider? clock = null, SpoModelDefinition? definition = null, Action<IServiceCollection>? services = null,
        bool cursorKeys = true, bool useLoopback = false)
    {
        var path = Path.Combine(Path.GetTempPath(), $"spo-middletier-{Guid.CreateVersion7():N}.db");
        // No reload of appsettings: a watched configuration file takes an inotify instance per server on Linux that outlives the disposed host,
        // and a suite run starts thousands of servers. The test hosts read no configuration file anyway.
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = environment,
            Args = ["--hostBuilder:reloadConfigOnChange=false"],
        });
        if (useLoopback)
            builder.WebHost.UseUrls("http://127.0.0.1:0");
        else
            builder.WebHost.UseTestServer().UseTestRequestScopes();
        builder.Logging.ClearProviders();
        if (addSpo)
            builder.Services.AddSpo(definition ?? MiddleTierModel.Definition(requestLog, clock), o =>
            {
                (o.Database, o.ConnectionString) = ("sqlite", $"Data Source={path};Pooling=False");
                // The middle tier needs configured cursor keys outside Development (card P1.F26.17); a startup test leaves them out.
                if (cursorKeys)
                    o.UseCursorKeys([CursorKey]);
                layer?.Invoke(o);
            });
        if (authentication)
            builder.Services.AddAuthentication(Scheme).AddScheme<AuthenticationSchemeOptions, TestAuthenticationHandler>(Scheme, null);
        if (addMiddleTier)
            builder.Services.AddSpoMiddleTier(o =>
            {
                if (definition is null)
                    o.Expose<MtInvoice>().Expose<MtCountry>(SpoRemoteAccess.Read).Expose<MtOrder>().Expose<MtSale>().Expose<MtSaleLine>();
                o.MapIdentity(Identity);
                configure?.Invoke(o);
            });
        services?.Invoke(builder.Services);
        // An application may decompress request bodies (card P1.F26.27 tests that the body bound then holds for the decompressed bytes).
        builder.Services.AddRequestDecompression();
        var app = builder.Build();
        app.UseRequestDecompression();
        if (authentication)
            app.UseAuthentication();
        return (app, path);
    }

    public static SpoRemoteIdentity? Identity(ClaimsPrincipal user) => user.FindFirstValue("sub") is { } sub
        ? new SpoRemoteIdentity
        {
            UserId = sub,
            Roles = [.. user.FindAll("role").Select(c => c.Value)],
            TenantId = user.FindFirstValue("tenant") is { } tenant ? Guid.Parse(tenant) : null,
            AllowedCompanyIds = [.. user.FindAll("company").Select(c => Guid.Parse(c.Value))],
        }
        : null;

    /// <summary>A request with every header the protocol needs, from an authenticated user; change what a test needs.</summary>
    /// <remarks>A commit's <c>Spo-Request</c> header is the change set's own request id, as a client sends it, unless <paramref name="requestId"/> names another.</remarks>
    public HttpRequestMessage Request(string route, string body = "{}", string? user = "u1", string? companies = null, Guid? requestId = null,
        string? tenant = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/spo/v1/" + route) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        request.Headers.Add(SpoWireProtocol.ModelHeader, Fingerprint);
        request.Headers.Add(SpoWireProtocol.RequestHeader, (requestId ?? (route == SpoWireProtocol.CommitRoute ? ChangeSetId(body) : null) ?? Guid.CreateVersion7()).ToString());
        if (companies is not null)
            request.Headers.Add(SpoWireProtocol.CompaniesHeader, companies);
        if (user is not null)
            request.Headers.Add("Test-User", user);
        if (tenant is not null)
            request.Headers.Add("Test-Tenant", tenant);
        return request;
    }

    private static Guid? ChangeSetId(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            return document.RootElement.TryGetProperty("requestId", out var id) && id.TryGetGuid(out var guid) ? guid : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public async Task<(int Status, SpoWireError? Error, string Body)> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken = default)
    {
        using var response = await Client.SendAsync(request, cancellationToken);
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        var error = (int)response.StatusCode >= 400 && text.Length > 0
            ? SpoWireJson.Read(Encoding.UTF8.GetBytes(text), SpoWireJsonContext.Default.SpoWireError)
            : null;
        return ((int)response.StatusCode, error, text);
    }

    public static string Json<T>(T message, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> info) =>
        Encoding.UTF8.GetString(SpoWireJson.Write(message, info));

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await App.StopAsync();
        await App.DisposeAsync();
        foreach (var file in new[] { path, path + "-wal", path + "-shm", path + "-journal" })
            File.Delete(file);
    }
}

/// <summary>Authenticates a request that carries <c>Test-User</c>; a request without it has no user.</summary>
internal sealed class TestAuthenticationHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        // A credential that no longer works (expired, revoked): the scheme fails, as a JWT handler does.
        if (Request.Headers.ContainsKey("Test-Expired"))
            return Task.FromResult(AuthenticateResult.Fail("The credential has expired."));
        if (!Request.Headers.TryGetValue("Test-User", out var user))
            return Task.FromResult(AuthenticateResult.NoResult());
        var claims = new List<Claim> { new("sub", user.ToString()) };
        claims.AddRange(Request.Headers["Test-Tenant"].Select(t => new Claim("tenant", t!)));
        claims.AddRange(Request.Headers["Test-Role"].Select(r => new Claim("role", r!)));
        claims.AddRange(Request.Headers["Test-Company"].Select(c => new Claim("company", c!)));
        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, TestServerHost.Scheme));
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, TestServerHost.Scheme)));
    }
}
