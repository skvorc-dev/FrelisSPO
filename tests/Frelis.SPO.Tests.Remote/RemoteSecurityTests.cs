using System.Globalization;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Frelis.SPO.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Remote;
using Frelis.SPO.Hosting;
using Frelis.SPO.MiddleTier;
using Frelis.SPO.MiddleTier.Client;
using Frelis.SPO.Security;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.Remote;

/// <summary>A company-owned document with a protected field, served over the middle tier with security (card P1.F14.15).</summary>
[SpoCompanyOwned]
[SpoEntity("5c1d7e90-3a4b-4c25-8d6f-0e1a2b3c4d99")]
public sealed partial class RsDoc : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(60)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";

    [SpoField(2)] public int Amount { get => field; set => SetPropertyValue(nameof(Amount), ref field, value); }

    [SpoField(3)] public int Secret { get => GetPropertyValue(nameof(Secret), ref field); set => SetPropertyValue(nameof(Secret), ref field, value); }
}

public sealed class RemoteSecurityModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [RsDoc.SpoMetadata];
}

public sealed record RsEmptyRequest;

public sealed record RsCountResult(int Count, bool ContextIsSealed);

public sealed record RsItemsResult(bool Sealed, bool Shared, bool ServerOnly, string? UserKey, bool NarrowedHasItems);

/// <summary>An application type that stays on the server.</summary>
public sealed record RsServerGrant(string User);

[JsonSerializable(typeof(RsEmptyRequest))]
[JsonSerializable(typeof(RsCountResult))]
[JsonSerializable(typeof(RsItemsResult))]
internal sealed partial class RsActionJsonContext : JsonSerializerContext;

/// <summary>
/// Card P1.F14.15 over the wire (a real middle-tier server, SQLite and PostgreSQL): the middle tier seals every mapped
/// identity through the security service instead of building a context itself, rules travel over the wire in external and
/// built-in modes, named actions share the sealed context, and a served model with security but no service fails at start.
/// </summary>
public abstract partial class RemoteSecurityTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private const string Scheme = "RemoteSecTest";
    private const string SentinelTitle = "SENTINEL-WIRE-SECRET-883";
    private static readonly Guid TenantA = new("0195f3a0-0000-7000-8000-00000001415a");
    private static readonly Guid CompanyA = new("0195f3a0-0000-7000-8000-00000001415b");
    private static readonly byte[] CursorKey = [.. Enumerable.Range(1, 32).Select(static i => (byte)i)];

    private sealed class ManualClock : TimeProvider
    {
        private DateTimeOffset now = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => now;

        public void Advance(TimeSpan by) => now += by;
    }

    private sealed class TokenAuthHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var header = Request.Headers.Authorization.ToString();
            if (!header.StartsWith("Bearer ", StringComparison.Ordinal))
                return Task.FromResult(AuthenticateResult.NoResult());
            var token = header["Bearer ".Length..];
            var identity = new ClaimsIdentity([new Claim("token", token)], Scheme.Name);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }

    private sealed class CommitCaptureHandler(HttpMessageHandler inner, Action<Guid> capture) : DelegatingHandler(inner)
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri?.AbsolutePath.EndsWith("/commit", StringComparison.Ordinal) == true
                && request.Headers.TryGetValues(SpoWireProtocol.RequestHeader, out var values)
                && Guid.TryParse(values.Single(), out var id))
                capture(id);
            return base.SendAsync(request, cancellationToken);
        }
    }

    private sealed class SecurityHost(WebApplication app, SpoModelDefinition definition, ISpoSecurity security, ManualClock clock,
        Dictionary<string, SpoRemoteIdentity> tokens) : IAsyncDisposable
    {
        private readonly List<ServiceProvider> clients = [];

        public WebApplication App => app;

        public SpoModelDefinition Definition => definition;

        public ISpoSecurity Security => security;

        public ManualClock Clock => clock;

        public Dictionary<string, SpoRemoteIdentity> Tokens => tokens;

        public ISpoObjectSpaceFactory ServerFactory => app.Services.GetRequiredService<ISpoObjectSpaceFactory>();

        public SpoMiddleTierObjectSpaceFactory ClientFactory(string token, Action<Guid>? captureCommit = null)
        {
            var services = new ServiceCollection();
            services.AddSpoMiddleTierClient(definition, o =>
            {
                o.BaseAddress = new Uri("https://server.test/spo/");
                var handler = app.GetTestServer().CreateHandler();
                o.Handler = captureCommit is null ? handler : new CommitCaptureHandler(handler, captureCommit);
                o.AccessToken = (_, _) => ValueTask.FromResult<string?>(token);
                o.AccessTokenSync = _ => token;
            });
            var sp = services.BuildServiceProvider();
            clients.Add(sp);
            return sp.GetRequiredService<SpoMiddleTierObjectSpaceFactory>();
        }

        public ValueTask<ISpoObjectSpace> OpenClientAsync(string token, params Guid[] companies) =>
            ClientFactory(token).CreateObjectSpaceAsync(new SpoMiddleTierObjectSpaceOptions { CompanyIds = companies.Length > 0 ? companies : [CompanyA] });

        public async ValueTask DisposeAsync()
        {
            foreach (var sp in clients)
                await sp.DisposeAsync();
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }

    private async Task<SecurityHost> StartHostAsync(bool external, bool createService = true, TimeSpan? refreshInterval = null,
        Action<SpoMiddleTierOptions>? middleTier = null, Action<SpoSecurityOptions>? localSecurity = null)
    {
        var clock = new ManualClock();
        var tokens = new Dictionary<string, SpoRemoteIdentity>(StringComparer.Ordinal);
        var builder = new SpoModelBuilder()
            .AddModule<RemoteSecurityModule>()
            .UseTenantMode()
            .UseCompanyMode()
            .UseTimeProvider(clock)
            .UseMiddleTierRequestLog()
            .UseSecurity(o =>
            {
                if (external)
                    o.ExternalIdentity();
                if (refreshInterval is { } interval)
                    o.SecurityRefreshInterval(interval);
                o.ProtectField<RsDoc>(d => d.Secret);
                o.Roles(r =>
                {
                    r.Add("Rs.Manager").Allow<RsDoc>(SpoOperations.All).AllowField<RsDoc>(d => d.Secret, SpoOperations.Read | SpoOperations.Write);
                    r.Add("Rs.Clerk").Allow<RsDoc>(SpoOperations.Read | SpoOperations.Write, d => d.Amount < 100);
                    r.Add("Rs.Restorer").Allow<RsDoc>(SpoOperations.Read)
                        .Allow<RsDoc>(SpoOperations.Restore, d => d.Amount < 100);
                });
                localSecurity?.Invoke(o);
            });
        var definition = builder.Define();

        var web = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = "Production",
            Args = ["--hostBuilder:reloadConfigOnChange=false"],
        });
        web.WebHost.UseTestServer().UseTestRequestScopes();
        web.Logging.ClearProviders();
        web.Services.AddSingleton<TimeProvider>(clock);
        var provider = NewProvider();
        web.Services.AddSpo(definition, o =>
        {
            o.DataLayer.AllowSystemObjectSpace = true;
            o.DataLayer.UseProvider(provider, provider.HasConnectionSource ? null : Db.ConnectionString);
            o.DataLayer.UseCursorKeys([CursorKey]);
        });
        web.Services.AddAuthentication(Scheme).AddScheme<AuthenticationSchemeOptions, TokenAuthHandler>(Scheme, null);
        web.Services.AddAuthorizationBuilder().AddPolicy("AnyAuth", p => p.RequireAuthenticatedUser());
        web.Services.AddSpoMiddleTier(o =>
        {
            o.Expose<RsDoc>();
            o.MapIdentity(user =>
            {
                var tok = user.FindFirst("token")?.Value;
                return tok is not null && tokens.TryGetValue(tok, out var id) ? id : null;
            });
            o.MapAction<RsEmptyRequest, RsCountResult>("count-docs", (ctx, _, _) =>
            {
                var count = ctx.ObjectSpace.Query<RsDoc>().Count();
                return Task.FromResult(new RsCountResult(count, ctx.ObjectSpace.Context is SpoSecurityContext));
            }, RsActionJsonContext.Default, "AnyAuth");
            middleTier?.Invoke(o);
        });

        var app = web.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapSpoMiddleTier();

        ISpoSecurity? security = null;
        if (createService)
        {
            var factory = app.Services.GetRequiredService<ISpoObjectSpaceFactory>();
            security = SpoSecurity.Create(definition, factory);
        }

        await app.StartAsync();

        if (security is not null)
        {
            await security.SeedRolesAsync(TenantA);
            using var sys = app.Services.GetRequiredService<ISpoObjectSpaceFactory>()
                .CreateSystemObjectSpace("seed", SpoTenantScope.ForTenant(TenantA, [CompanyA]));
            var small = sys.CreateObject<RsDoc>();
            (small.Title, small.Amount, small.Secret) = ("small", 10, 111);
            sys.SetCompanyOf(small, CompanyA);

            var big = sys.CreateObject<RsDoc>();
            (big.Title, big.Amount, big.Secret) = ("big", 500, 222);
            sys.SetCompanyOf(big, CompanyA);

            var dyn = sys.CreateObject<SpoRole>();
            dyn.Name = "Rs.Dynamic";
            var dynRule = sys.CreateObject<SpoAccessRule>();
            dynRule.Role = dyn;
            dynRule.EntityId = RsDoc.SpoMetadata.Id.Value;
            dynRule.Operations = (int)(SpoOperations.Read | SpoOperations.Write);
            dynRule.Criteria = SpoFilter.FromLambda<RsDoc>(d => d.Amount < 100).ToJson();

            await sys.CommitChangesAsync();
        }

        return new SecurityHost(app, definition, security!, clock, tokens);
    }

    [ConformanceFact]
    public async Task ARestoreOnlyGrantAppliesOverTheWire()
    {
        await using var host = await StartHostAsync(external: true);
        using (var setup = host.ServerFactory.CreateSystemObjectSpace("seed", SpoTenantScope.ForTenant(TenantA, [CompanyA])))
        {
            foreach (var doc in setup.Query<RsDoc>().ToList())
                setup.Delete(doc);
            await setup.CommitChangesAsync();
        }
        host.Tokens["restorer"] = new SpoRemoteIdentity
        {
            UserId = "u-restorer", TenantId = TenantA, Roles = ["Rs.Restorer"], AllowedCompanyIds = [CompanyA],
        };

        await using (var denied = await host.OpenClientAsync("restorer"))
        {
            var big = await denied.Query<RsDoc>().OnlyDeleted().Where(d => d.Title == "big").SingleAsync();
            denied.Restore(big);
            await Assert.ThrowsAsync<SpoAccessDeniedException>(() => denied.CommitChangesAsync());
        }
        await using var allowed = await host.OpenClientAsync("restorer");
        var small = await allowed.Query<RsDoc>().OnlyDeleted().Where(d => d.Title == "small").SingleAsync();
        allowed.Restore(small);
        await allowed.CommitChangesAsync();
        Assert.Equal("small", (await allowed.Query<RsDoc>().SingleAsync()).Title);
    }

    [ConformanceFact]
    public async Task ExternalModeEnforcesReadsWritesProtectedFieldsAndNamedActionsOverTheWire()
    {
        await using var host = await StartHostAsync(external: true);
        host.Tokens["clerk"] = new SpoRemoteIdentity { UserId = "u-clerk", TenantId = TenantA, Roles = ["Rs.Clerk"], AllowedCompanyIds = [CompanyA] };
        host.Tokens["manager"] = new SpoRemoteIdentity { UserId = "u-mgr", TenantId = TenantA, Roles = ["Rs.Manager"], AllowedCompanyIds = [CompanyA] };
        host.Tokens["unknown"] = new SpoRemoteIdentity { UserId = "u-unk", TenantId = TenantA, Roles = ["NoSuch.Role"], AllowedCompanyIds = [CompanyA] };

        Guid smallId, bigId;
        await using (var mgr = await host.OpenClientAsync("manager"))
        {
            var all = await Frelis.SPO.Core.Query.SpoQueryableExtensions.ToListAsync(mgr.Query<RsDoc>().OrderBy(d => d.Title));
            Assert.Equal(["big", "small"], all.Select(d => d.Title).ToList());
            Assert.Equal(222, all[0].Secret); // Manager can read protected field
            bigId = all[0].Id;
            smallId = all[1].Id;
        }

        // Clerk reads only small; keyed read of big answers as missing (null); protected field throws SPO1169.
        await using (var clerk = await host.OpenClientAsync("clerk"))
        {
            var visible = await Frelis.SPO.Core.Query.SpoQueryableExtensions.ToListAsync(clerk.Query<RsDoc>());
            var doc = Assert.Single(visible);
            Assert.Equal("small", doc.Title);
            Assert.Null(await clerk.GetObjectByKeyAsync<RsDoc>(bigId));
            Assert.Throws<SpoFieldNotGrantedException>(() => { _ = doc.Secret; });

            // Allowed update saves.
            doc.Amount = 25;
            await clerk.CommitChangesAsync();

            // Denied update (moving Amount outside criteria) throws SpoAccessDeniedException, writes nothing, no sentinel value leaked.
            doc.Title = SentinelTitle;
            doc.Amount = 500;
            var deniedUpdate = await Assert.ThrowsAsync<SpoAccessDeniedException>(() => clerk.CommitChangesAsync());
            Assert.Equal("SPO1168", deniedUpdate.Code);
            Assert.DoesNotContain(SentinelTitle, deniedUpdate.Message, StringComparison.Ordinal);
            clerk.Rollback();

            // Denied protected field write throws SpoAccessDeniedException.
            var reload = (await clerk.GetObjectByKeyAsync<RsDoc>(smallId))!;
            reload.Secret = 999;
            var deniedField = await Assert.ThrowsAsync<SpoAccessDeniedException>(() => clerk.CommitChangesAsync());
            Assert.Equal("SPO1168", deniedField.Code);
            clerk.Rollback();

            // Denied delete throws SpoAccessDeniedException.
            clerk.Delete((await clerk.GetObjectByKeyAsync<RsDoc>(smallId))!);
            var deniedDelete = await Assert.ThrowsAsync<SpoAccessDeniedException>(() => clerk.CommitChangesAsync());
            Assert.Equal("SPO1168", deniedDelete.Code);
        }

        // Verify none of the denied commits persisted anything (still 2 rows, small retains allowed update only).
        await using (var mgr = await host.OpenClientAsync("manager"))
        {
            var all = await Frelis.SPO.Core.Query.SpoQueryableExtensions.ToListAsync(mgr.Query<RsDoc>().OrderBy(d => d.Title));
            Assert.Equal(["big", "small"], all.Select(d => d.Title).ToList());
            Assert.Equal(25, all[1].Amount);
            Assert.Equal(111, all[1].Secret);
        }

        // Unknown role names only -> direct read denied (no read grant on RsDoc).
        await using (var unk = await host.OpenClientAsync("unknown"))
        {
            await Assert.ThrowsAsync<SpoAccessDeniedException>(() => Frelis.SPO.Core.Query.SpoQueryableExtensions.ToListAsync(unk.Query<RsDoc>()));
        }

        // Named server action runs under the sealed context and sees only the caller's allowed rows.
        var clerkAction = await host.ClientFactory("clerk").RunServerActionAsync<RsEmptyRequest, RsCountResult>(
            "count-docs", new RsEmptyRequest(), RsActionJsonContext.Default, new SpoServerActionOptions { CompanyIds = [CompanyA] });
        Assert.Equal(1, clerkAction.Count);
        Assert.True(clerkAction.ContextIsSealed);

        var mgrAction = await host.ClientFactory("manager").RunServerActionAsync<RsEmptyRequest, RsCountResult>(
            "count-docs", new RsEmptyRequest(), RsActionJsonContext.Default, new SpoServerActionOptions { CompanyIds = [CompanyA] });
        Assert.Equal(2, mgrAction.Count);
        Assert.True(mgrAction.ContextIsSealed);
    }

    [ConformanceFact]
    public async Task RuleChangeAppliesToNextRemoteCommitAtOnceAndToReadsWithinRefreshInterval()
    {
        await using var host = await StartHostAsync(external: true, refreshInterval: TimeSpan.FromSeconds(5));
        host.Tokens["dyn"] = new SpoRemoteIdentity { UserId = "u-dyn", TenantId = TenantA, Roles = ["Rs.Dynamic"], AllowedCompanyIds = [CompanyA] };

        Guid smallId;
        await using (var space = await host.OpenClientAsync("dyn"))
        {
            var doc = Assert.Single(await Frelis.SPO.Core.Query.SpoQueryableExtensions.ToListAsync(space.Query<RsDoc>()));
            smallId = doc.Id;
        }

        // Simulate a rule change from another instance (direct DB update so local change sink doesn't fire): widen Rs.Dynamic to all rows and bump spo_security_version.
        Db.Execute("UPDATE \"spo_access_rule\" SET \"Criteria\" = NULL WHERE \"Criteria\" IS NOT NULL");
        Db.Execute("UPDATE \"spo_security_version\" SET \"Counter\" = \"Counter\" + 1");

        // Before advancing the clock: remote read still uses cached set (1 row).
        await using (var before = await host.OpenClientAsync("dyn"))
            Assert.Single(await Frelis.SPO.Core.Query.SpoQueryableExtensions.ToListAsync(before.Query<RsDoc>()));

        // Remote commit sees the new rule AT ONCE (commit re-check reads stored version under lock).
        await using (var writer = await host.OpenClientAsync("dyn"))
        {
            var doc = (await writer.GetObjectByKeyAsync<RsDoc>(smallId))!;
            doc.Amount = 750; // was denied under Amount < 100, now allowed
            await writer.CommitChangesAsync();
        }

        // Advance injected clock past the 5s refresh interval -> remote read now sees both rows.
        host.Clock.Advance(TimeSpan.FromSeconds(6));
        await using (var after = await host.OpenClientAsync("dyn"))
            Assert.Equal(2, await Frelis.SPO.Core.Query.SpoQueryableExtensions.CountAsync(after.Query<RsDoc>()));
    }

    [ConformanceFact]
    public async Task ARemoteCommitWithWithdrawnWriteAccessLeavesTheRowUnchanged()
    {
        await using var host = await StartHostAsync(external: true);
        host.Tokens["dyn"] = new SpoRemoteIdentity
        {
            UserId = "u-dyn", TenantId = TenantA, Roles = ["Rs.Dynamic"], AllowedCompanyIds = [CompanyA],
        };
        await using var writer = await host.OpenClientAsync("dyn");
        var doc = await Frelis.SPO.Core.Query.SpoQueryableExtensions.SingleAsync(writer.Query<RsDoc>());
        var expected = (doc.Id, doc.Amount, doc.Version);
        doc.Amount++;

        using (var admin = host.ServerFactory.CreateSystemObjectSpace("update assigned role", SpoTenantScope.ForTenant(TenantA)))
        {
            admin.Query<SpoAccessRule>().Single(r => r.Role.Name == "Rs.Dynamic").Operations = (int)SpoOperations.Read;
            await admin.CommitChangesAsync();
        }

        var denied = await Assert.ThrowsAsync<SpoAccessDeniedException>(() => writer.CommitChangesAsync());
        Assert.Equal("SPO1168", denied.Code);
        await using var reader = await host.OpenClientAsync("dyn");
        var stored = await Frelis.SPO.Core.Query.SpoQueryableExtensions.SingleAsync(reader.Query<RsDoc>());
        Assert.Equal(expected, (stored.Id, stored.Amount, stored.Version));
    }

    [ConformanceFact]
    public async Task AdministratorLockedUserCanRecoverOnlyAnExistingOwnCommitOutcome()
    {
        await using var host = await StartHostAsync(external: false);
        Guid userId, otherId, userStamp, otherStamp;
        using (var sys = host.ServerFactory.CreateSystemObjectSpace("seed-users", SpoTenantScope.ForTenant(TenantA)))
        {
            var user = sys.CreateObject<SpoUser>();
            user.UserName = "outcome-user";
            user.IsActive = true;
            var company = sys.CreateObject<SpoUserCompany>();
            (company.User, company.Company) = (user, CompanyA);
            var role = sys.CreateObject<SpoUserRole>();
            (role.User, role.Role, role.Company) = (user, sys.Query<SpoRole>().Single(r => r.Name == "Rs.Manager"), CompanyA);
            var other = sys.CreateObject<SpoUser>();
            other.UserName = "another-outcome-user";
            other.IsActive = true;
            other.IsLocked = true;
            await sys.CommitChangesAsync();
            (userId, userStamp) = (user.Id, user.SecurityStamp);
            (otherId, otherStamp) = (other.Id, other.SecurityStamp);
        }
        host.Tokens["outcome-user"] = new SpoRemoteIdentity
        {
            UserId = userId.ToString("D", CultureInfo.InvariantCulture), SecurityStamp = userStamp, TenantId = TenantA, AllowedCompanyIds = [CompanyA],
        };
        host.Tokens["other-outcome-user"] = new SpoRemoteIdentity
        {
            UserId = otherId.ToString("D", CultureInfo.InvariantCulture), SecurityStamp = otherStamp, TenantId = TenantA, AllowedCompanyIds = [CompanyA],
        };
        Guid requestId = default;
        var client = host.ClientFactory("outcome-user", id => requestId = id);
        await using (var space = await client.CreateObjectSpaceAsync(new SpoMiddleTierObjectSpaceOptions { CompanyIds = [CompanyA] }))
        {
            var document = await space.Query<RsDoc>().Where(d => d.Title == "small").SingleAsync();
            document.Title = "outcome-committed";
            await space.CommitChangesAsync();
        }
        Assert.NotEqual(Guid.Empty, requestId);
        using (var sys = host.ServerFactory.CreateSystemObjectSpace("lock-user", SpoTenantScope.ForTenant(TenantA)))
        {
            sys.GetObjectByKey<SpoUser>(userId)!.IsLocked = true;
            await sys.CommitChangesAsync();
        }

        // The lock rotated the stamp, so this token's stamp is stale; the status-only outcome read does not check it, a new session does.
        Assert.Equal(SpoCommitOutcome.Committed, await client.GetCommitOutcomeAsync(requestId));
        var unrelated = await Assert.ThrowsAnyAsync<Exception>(() => host.ClientFactory("other-outcome-user").GetCommitOutcomeAsync(requestId).AsTask());
        Assert.Contains("SPO1207", unrelated.Message, StringComparison.Ordinal);
        var unavailable = await Assert.ThrowsAnyAsync<Exception>(() => client.GetCommitOutcomeAsync(Guid.CreateVersion7()).AsTask());
        Assert.Contains("SPO1207", unavailable.Message, StringComparison.Ordinal);
        var refusal = await Assert.ThrowsAnyAsync<Exception>(() => host.OpenClientAsync("outcome-user").AsTask());
        Assert.Contains("SPO1207", refusal.Message, StringComparison.Ordinal);
    }

    [ConformanceFact]
    public async Task BuiltInModeUsesStoredUserRolesIgnoresMappedRolesAndRefusesInactiveUsers()
    {
        await using var host = await StartHostAsync(external: false);

        Guid activeId, inactiveId, activeStamp, inactiveStamp;
        using (var sys = host.ServerFactory.CreateSystemObjectSpace("seed-users", SpoTenantScope.ForTenant(TenantA)))
        {
            var clerkRole = sys.Query<SpoRole>().Single(r => r.Name == "Rs.Clerk");
            var mgrRole = sys.Query<SpoRole>().Single(r => r.Name == "Rs.Manager");

            var active = sys.CreateObject<SpoUser>();
            active.UserName = "active-clerk";
            active.IsActive = true;
            var allowActive = sys.CreateObject<SpoUserCompany>();
            (allowActive.User, allowActive.Company) = (active, CompanyA);
            var assignActive = sys.CreateObject<SpoUserRole>();
            (assignActive.User, assignActive.Role, assignActive.Company) = (active, clerkRole, CompanyA);

            var inactive = sys.CreateObject<SpoUser>();
            inactive.UserName = "inactive-mgr";
            inactive.IsActive = false;
            var allowInactive = sys.CreateObject<SpoUserCompany>();
            (allowInactive.User, allowInactive.Company) = (inactive, CompanyA);
            var assignInactive = sys.CreateObject<SpoUserRole>();
            (assignInactive.User, assignInactive.Role, assignInactive.Company) = (inactive, mgrRole, CompanyA);

            await sys.CommitChangesAsync();
            (activeId, activeStamp) = (active.Id, active.SecurityStamp);
            (inactiveId, inactiveStamp) = (inactive.Id, inactive.SecurityStamp);
        }

        // Mapped identity tries to escalate by claiming "Rs.Manager", but built-in mode ignores mapped roles and uses stored Rs.Clerk!
        host.Tokens["active"] = new SpoRemoteIdentity
        {
            UserId = activeId.ToString("D", CultureInfo.InvariantCulture),
            SecurityStamp = activeStamp,
            TenantId = TenantA,
            Roles = ["Rs.Manager"],
            AllowedCompanyIds = [CompanyA],
        };
        host.Tokens["inactive"] = new SpoRemoteIdentity
        {
            UserId = inactiveId.ToString("D", CultureInfo.InvariantCulture),
            SecurityStamp = inactiveStamp,
            TenantId = TenantA,
            Roles = ["Rs.Manager"],
            AllowedCompanyIds = [CompanyA],
        };

        await using (var activeSpace = await host.OpenClientAsync("active"))
        {
            var docs = await Frelis.SPO.Core.Query.SpoQueryableExtensions.ToListAsync(activeSpace.Query<RsDoc>());
            var doc = Assert.Single(docs);
            Assert.Equal("small", doc.Title);
            Assert.Throws<SpoFieldNotGrantedException>(() => { _ = doc.Secret; });
        }

        var ex = await Assert.ThrowsAnyAsync<Exception>(() => host.OpenClientAsync("inactive").AsTask());
        Assert.Contains("SPO1207", ex.Message, StringComparison.Ordinal);
    }

    [ConformanceFact]
    public async Task BuiltInModeRefusesAMissingOrStaleSecurityStampAndExternalModeIgnoresIt()
    {
        await using var host = await StartHostAsync(external: false);
        Guid userId, stamp;
        using (var sys = host.ServerFactory.CreateSystemObjectSpace("seed-users", SpoTenantScope.ForTenant(TenantA)))
        {
            var user = sys.CreateObject<SpoUser>();
            user.UserName = "stamp-clerk";
            user.IsActive = true;
            var company = sys.CreateObject<SpoUserCompany>();
            (company.User, company.Company) = (user, CompanyA);
            var role = sys.CreateObject<SpoUserRole>();
            (role.User, role.Role, role.Company) = (user, sys.Query<SpoRole>().Single(r => r.Name == "Rs.Clerk"), CompanyA);
            await sys.CommitChangesAsync();
            (userId, stamp) = (user.Id, user.SecurityStamp);
        }
        var id = userId.ToString("D", CultureInfo.InvariantCulture);
        host.Tokens["fresh"] = new SpoRemoteIdentity { UserId = id, SecurityStamp = stamp, TenantId = TenantA, AllowedCompanyIds = [CompanyA] };
        host.Tokens["missing"] = new SpoRemoteIdentity { UserId = id, TenantId = TenantA, AllowedCompanyIds = [CompanyA] };

        await using (var space = await host.OpenClientAsync("fresh"))
            Assert.Equal("small", Assert.Single(await Frelis.SPO.Core.Query.SpoQueryableExtensions.ToListAsync(space.Query<RsDoc>())).Title);
        var missing = await Assert.ThrowsAnyAsync<Exception>(() => host.OpenClientAsync("missing").AsTask());
        Assert.Contains("SPO1207", missing.Message, StringComparison.Ordinal);

        // A stamp rotation (password change, sign-out everywhere) ends every token issued before it.
        using (var sys = host.ServerFactory.CreateSystemObjectSpace("rotate-stamp", SpoTenantScope.ForTenant(TenantA)))
        {
            sys.GetObjectByKey<SpoUser>(userId)!.SecurityStamp = Guid.CreateVersion7();
            await sys.CommitChangesAsync();
        }
        var stale = await Assert.ThrowsAnyAsync<Exception>(() => host.OpenClientAsync("fresh").AsTask());
        Assert.Contains("SPO1207", stale.Message, StringComparison.Ordinal);
    }

    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ContextItemsAreAddedToTheSealedContextAndDroppedWhenItIsNarrowed(bool external)
    {
        static bool HasCountPermission(ISpoExecutionContext context) =>
            context.TryGetItem<IReadOnlySet<string>>("rs.permissions", out var granted) && granted!.Contains("docs.count");

        var localCalls = 0;
        await using var host = await StartHostAsync(external, middleTier: o =>
        {
            o.UseContextItems((request, _) =>
            {
                request.SetSharedItem("rs.permissions", new HashSet<string> { "docs.count" });
                request.SetItem("rs.server", new RsServerGrant(request.Identity.UserId!));
                return ValueTask.CompletedTask;
            });
            o.MapAction<RsEmptyRequest, RsItemsResult>("items", (ctx, _, _) =>
            {
                var context = ctx.ObjectSpace.Context;
                var narrowed = (context as SpoSecurityContext)?.WithCompany(CompanyA);
                return Task.FromResult(new RsItemsResult(
                    context is SpoSecurityContext,
                    HasCountPermission(context),
                    context.TryGetItem<RsServerGrant>("rs.server", out var server) && server!.User == ctx.Identity.UserId,
                    context.TryGetItem<Guid>("spo.user_key", out var key) ? key.ToString("D") : null,
                    narrowed is not null && (narrowed.TryGetItem<object>("rs.permissions", out _) || narrowed.TryGetItem<object>("rs.server", out _))));
            }, RsActionJsonContext.Default, "AnyAuth");
        }, localSecurity: o => o.ContextItems((context, items) =>
        {
            localCalls++;
            Assert.Equal(CompanyA, context.CurrentCompanyId);
            items.SetItem("rs.permissions", new HashSet<string> { "docs.count" });
        }));
        var user = "u-external";
        SpoSecurityContext local;
        Guid? stamp = null;
        if (!external)
        {
            using var sys = host.ServerFactory.CreateSystemObjectSpace("seed-users", SpoTenantScope.ForTenant(TenantA));
            var stored = sys.CreateObject<SpoUser>();
            (stored.UserName, stored.IsActive) = ("items-clerk", true);
            var allow = sys.CreateObject<SpoUserCompany>();
            (allow.User, allow.Company) = (stored, CompanyA);
            var assign = sys.CreateObject<SpoUserRole>();
            (assign.User, assign.Role, assign.Company) = (stored, sys.Query<SpoRole>().Single(r => r.Name == "Rs.Clerk"), CompanyA);
            await sys.CommitChangesAsync();
            user = stored.Id.ToString("D", CultureInfo.InvariantCulture);
            stamp = stored.SecurityStamp;
            local = await host.Security.CreateContextAsync(TenantA, stored.Id, stored.SecurityStamp, CompanyA);
        }
        else
        {
            local = host.Security.CreateContext(new SpoExternalIdentity
            {
                UserId = user,
                TenantId = TenantA,
                Roles = ["Rs.Clerk"],
                AllowedCompanyIds = [CompanyA],
            }, CompanyA);
        }
        Assert.True(HasCountPermission(local));
        Assert.False(HasCountPermission(local.WithCompany(CompanyA)));
        host.Tokens["items"] = new SpoRemoteIdentity { UserId = user, SecurityStamp = stamp, TenantId = TenantA, Roles = ["Rs.Clerk"], AllowedCompanyIds = [CompanyA] };

        // The sealed context with items still passes the model's admission on reads, the permissions route and actions.
        await using (var space = await host.OpenClientAsync("items"))
        {
            Assert.True(HasCountPermission(space.Context));
            Assert.False(space.Context.TryGetItem<object>("rs.server", out _));
            Assert.Equal("small", Assert.Single(await Frelis.SPO.Core.Query.SpoQueryableExtensions.ToListAsync(space.Query<RsDoc>())).Title);
        }
        Assert.NotNull((await host.ClientFactory("items").GetPermissionsAsync([CompanyA])).For<RsDoc>());

        var result = await host.ClientFactory("items").RunServerActionAsync<RsEmptyRequest, RsItemsResult>(
            "items", new RsEmptyRequest(), RsActionJsonContext.Default, new SpoServerActionOptions { CompanyIds = [CompanyA] });

        Assert.Equal(new RsItemsResult(true, true, true, external ? null : user, false), result);
        Assert.Equal(1, localCalls);
    }

    [ConformanceFact]
    public async Task ServedModelWithSecurityButNoSecurityServiceStopsAtStartWithSpo1370()
    {
        var ex = await Assert.ThrowsAsync<SpoMiddleTierException>(() => StartHostAsync(external: true, createService: false));
        Assert.Equal(SpoMiddleTierException.SecurityServiceMissing, ex.Code);
    }
}
