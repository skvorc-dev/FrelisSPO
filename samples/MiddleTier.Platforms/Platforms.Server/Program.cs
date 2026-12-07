using Frelis.SPO.Core.Model;
using SpoExample.Module;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using Frelis.SPO.Hosting;
using Frelis.SPO.MiddleTier;
using Frelis.SPO.Samples.Platforms;

// A throwaway test server for the platform round trips: SQLite in a temp file, a bearer token that IS the user id
// (a sample scheme: never for real use), optional static files (the Blazor WebAssembly host) and, for a phone,
// a listen address on all interfaces. Usage: Platforms.Server [--urls http://127.0.0.1:5080] [--static <folder>]
var staticRoot = args.SkipWhile(a => a != "--static").Skip(1).FirstOrDefault();
var builder = WebApplication.CreateBuilder(args);
var db = Path.Combine(Path.GetTempPath(), $"spo-platform-{Guid.CreateVersion7():N}.db");
builder.Services.AddSpo(new SpoModelBuilder().AddModule<SampleModule>().UseMiddleTierRequestLog().Define(), o =>
{
    (o.Database, o.ConnectionString) = ("sqlite", $"Data Source={db};Pooling=False");
    o.UseCursorKeys([Enumerable.Range(1, 32).Select(static i => (byte)i).ToArray()]); // a fixed sample key
});
builder.Services.AddAuthentication("Sample").AddScheme<AuthenticationSchemeOptions, SampleTokenHandler>("Sample", null);
builder.Services.AddSpoMiddleTier(o => o.Expose<PlatformTicket>().MapIdentity(user =>
    user.FindFirstValue("sub") is { } sub ? new SpoRemoteIdentity { UserId = sub, Roles = [], AllowedCompanyIds = [] } : null));
var app = builder.Build();
app.UseAuthentication();
if (staticRoot is not null)
{
    var files = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(Path.GetFullPath(staticRoot));
    app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = files });
    app.UseStaticFiles(new StaticFileOptions { FileProvider = files, ServeUnknownFileTypes = true });
}
app.MapSpoMiddleTier("/spo");
app.Lifetime.ApplicationStopped.Register(() =>
{
    foreach (var f in new[] { db, db + "-wal", db + "-shm", db + "-journal" })
        File.Delete(f);
});
app.Run();

internal sealed class SampleTokenHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var header = Request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.Ordinal))
            return Task.FromResult(AuthenticateResult.NoResult());
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", header["Bearer ".Length..])], "Sample"));
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, "Sample")));
    }
}
