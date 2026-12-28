using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Hosting;
using Frelis.SPO.Security;
using Frelis.SPO.Security.AspNetCore;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.Security;

/// <summary>
/// Hosting registration (<see cref="SecurityServiceCollectionExtensions.AddSpoSecurity"/>), audit and privacy named operations
/// (<see cref="SpoSecurity.CreateAuditAccess"/>, <see cref="SpoSecurityOperations"/>), and the ASP.NET Core external-identity hand-off
/// (<see cref="SpoAspNetCoreServiceCollectionExtensions.AddSpoAuthentication"/>) (card P1.F14.13, points 2, 3 and 4).
/// </summary>
public abstract class AspNetCoreHandOffTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly Guid TenantA = new("0195f3a0-0000-7000-8000-00000001413a");
    private static readonly Guid CompanyA = new("0195f3a0-0000-7000-8000-00000001413b");
    private static readonly Guid CompanyB = new("0195f3a0-0000-7000-8000-00000001413c");

    private ServiceProvider BuildServices(SecurityCase shape, bool tenantAndCompany = false, Action<SpoAuthenticationOptions>? auth = null, bool passwords = false,
        Action<SpoSecurityOptions>? extraSecurity = null)
    {
        Action<SpoSecurityOptions> security = o =>
        {
            if (shape == SecurityCase.External)
                o.ExternalIdentity();
            if (tenantAndCompany)
                o.ProtectField<QfDoc>(d => d.Secret);
            o.Roles(r =>
            {
                r.Add("Ho.Admin").Administrative();
                r.Add("Ho.Auditor").AllowOperation(SpoSecurityOperations.AuditRead);
                r.Add("Ho.Decryptor").AllowOperation(SpoSecurityOperations.AuditRead).AllowOperation(SpoSecurityOperations.AuditDecrypt);
                r.Add("Ho.Impersonator").AllowOperation(SpoSecurityOperations.Impersonate);
                r.Add("Ho.PrivacyOfficer")
                    .AllowOperation(SpoSecurityOperations.PrivacyExport)
                    .AllowOperation(SpoSecurityOperations.PrivacyErase)
                    .AllowOperation(SpoSecurityOperations.PrivacyRestrict)
                    .AllowOperation(SpoSecurityOperations.PrivacyPolicy);
                if (tenantAndCompany)
                {
                    r.Add("Ho.Clerk").Allow<QfDoc>(SpoOperations.Read, d => d.Amount < 100);
                    r.Add("Ho.Manager").Allow<QfDoc>(SpoOperations.All).AllowField<QfDoc>(d => d.Secret, SpoOperations.Read | SpoOperations.Write);
                }
                else
                {
                    r.Add("Ho.Clerk").Allow<RuleEmployee>(SpoOperations.Read);
                }
            });
            extraSecurity?.Invoke(o);
        };
        var builder = passwords ? new SpoModelBuilder().UseSecurity(SpoPasswordPolicy.Default, security) : new SpoModelBuilder().UseSecurity(security);
        if (tenantAndCompany)
            builder.AddModule<QueryFilterModelModule>().UseTenantMode().UseCompanyMode();
        else
            builder.AddModule<RuleModelModule>();
        var definition = builder.Define();

        var provider = NewProvider();
        var services = new ServiceCollection();
        services.AddSpo(definition, o =>
        {
            o.DataLayer.AllowSystemObjectSpace = true;
            o.DataLayer.UseProvider(provider, provider.HasConnectionSource ? null : Db.ConnectionString);
        });
        if (auth is not null)
            services.AddSpoAuthentication(auth);
        else
            services.AddSpoSecurity();
        return services.BuildServiceProvider();
    }

    private static async Task<SpoSecurityContext> ActorAsync(IServiceProvider sp, SecurityCase shape, params string[] roles)
    {
        var security = sp.GetRequiredService<ISpoSecurity>();
        if (shape == SecurityCase.External)
        {
            return security.CreateContext(new SpoExternalIdentity
            {
                UserId = "u-" + Guid.CreateVersion7().ToString("N"),
                Roles = roles,
            });
        }
        var factory = sp.GetRequiredService<ISpoObjectSpaceFactory>();
        Guid id, stamp;
        using (var sys = factory.CreateSystemObjectSpace("test"))
        {
            var user = sys.CreateObject<SpoUser>();
            user.UserName = "user-" + Guid.CreateVersion7().ToString("N");
            user.IsActive = true;
            foreach (var roleName in roles)
            {
                var assign = sys.CreateObject<SpoUserRole>();
                assign.User = user;
                assign.Role = sys.Query<SpoRole>().Single(r => r.Name == roleName);
                assign.Company = Guid.Empty;
            }
            await sys.CommitChangesAsync();
            id = user.Id;
            stamp = user.SecurityStamp;
        }
        return await security.CreateContextAsync(null, id, stamp);
    }

    // ---- Point 2 & Point 3: Hosting registration, ISpoAuditAccess, audit and privacy named operations ----

    [ConformanceTheory]
    [InlineData(SecurityCase.BuiltIn)]
    [InlineData(SecurityCase.External)]
    public async Task HostingRegistersSecurityAndAuditAccessAndEnforcesAuditAndPrivacyPermissions(SecurityCase shape)
    {
        await using var sp = BuildServices(shape);
        var security = sp.GetRequiredService<ISpoSecurity>();
        var auditAccess = sp.GetRequiredService<ISpoAuditAccess>();
        Assert.IsType<SecurityAuditAccess>(auditAccess);
        await security.SeedRolesAsync(null);

        var clerk = await ActorAsync(sp, shape, "Ho.Clerk");
        var auditor = await ActorAsync(sp, shape, "Ho.Auditor");
        var decryptor = await ActorAsync(sp, shape, "Ho.Decryptor");
        var impersonator = await ActorAsync(sp, shape, "Ho.Impersonator");
        var privacy = await ActorAsync(sp, shape, "Ho.PrivacyOfficer");
        var admin = await ActorAsync(sp, shape, "Ho.Admin");

        // Audit permissions: Read, Decrypt, Impersonate
        Assert.False(await auditAccess.IsAllowedAsync(clerk, SpoAuditPermission.Read));
        Assert.False(await auditAccess.IsAllowedAsync(clerk, SpoAuditPermission.Decrypt));
        Assert.False(await auditAccess.IsAllowedAsync(clerk, SpoAuditPermission.Impersonate));

        Assert.True(await auditAccess.IsAllowedAsync(auditor, SpoAuditPermission.Read));
        Assert.False(await auditAccess.IsAllowedAsync(auditor, SpoAuditPermission.Decrypt));
        Assert.False(await auditAccess.IsAllowedAsync(auditor, SpoAuditPermission.Impersonate));

        Assert.True(await auditAccess.IsAllowedAsync(decryptor, SpoAuditPermission.Read));
        Assert.True(await auditAccess.IsAllowedAsync(decryptor, SpoAuditPermission.Decrypt));
        Assert.False(await auditAccess.IsAllowedAsync(decryptor, SpoAuditPermission.Impersonate));

        Assert.False(await auditAccess.IsAllowedAsync(impersonator, SpoAuditPermission.Read));
        Assert.True(await auditAccess.IsAllowedAsync(impersonator, SpoAuditPermission.Impersonate));

        // Administrative role holds all three; system context holds all three; unsealed context fails closed.
        Assert.True(await auditAccess.IsAllowedAsync(admin, SpoAuditPermission.Read));
        Assert.True(await auditAccess.IsAllowedAsync(admin, SpoAuditPermission.Decrypt));
        Assert.True(await auditAccess.IsAllowedAsync(admin, SpoAuditPermission.Impersonate));

        using var sys = sp.GetRequiredService<ISpoObjectSpaceFactory>().CreateSystemObjectSpace("audit-test");
        var systemCtx = sys.Context;
        Assert.True(await auditAccess.IsAllowedAsync(systemCtx, SpoAuditPermission.Read));
        Assert.True(await auditAccess.IsAllowedAsync(systemCtx, SpoAuditPermission.Decrypt));
        Assert.True(await auditAccess.IsAllowedAsync(systemCtx, SpoAuditPermission.Impersonate));

        var unsealed = SpoExecutionContext.Create(b => b.UserId = "forged");
        Assert.False(await auditAccess.IsAllowedAsync(unsealed, SpoAuditPermission.Read));
        Assert.False(await auditAccess.IsAllowedAsync(clerk, (SpoAuditPermission)999));

        // Privacy named operations: export, erase, restrict, policy
        foreach (var op in new[]
        {
            SpoSecurityOperations.PrivacyExport,
            SpoSecurityOperations.PrivacyErase,
            SpoSecurityOperations.PrivacyRestrict,
            SpoSecurityOperations.PrivacyPolicy,
        })
        {
            Assert.False(await security.HasPermissionAsync(clerk, op));
            Assert.True(await security.HasPermissionAsync(privacy, op));
            Assert.True(await security.HasPermissionAsync(admin, op));
        }
    }

    // ---- Point 4: ASP.NET Core external-identity hand-off ----

    [ConformanceFact]
    public async Task ExternalIdentityHandOffSealsContextAndAppliesRulesToScopedObjectSpace()
    {
        await using var sp = BuildServices(SecurityCase.External, tenantAndCompany: true, auth: o =>
        {
            o.ExternalIdentity(principal =>
            {
                var sub = principal.FindFirst("sub")?.Value;
                if (sub is null)
                    return null;
                var roles = principal.FindAll("role").Select(c => c.Value).ToArray();
                return new SpoExternalIdentity
                {
                    UserId = sub,
                    TenantId = TenantA,
                    Roles = roles,
                    AllowedCompanyIds = [CompanyA],
                };
            });
            o.SelectCompany(http =>
            {
                var raw = http.Request.Headers["X-Company"].FirstOrDefault();
                return Guid.TryParse(raw, out var g) ? g : CompanyA;
            });
        }, extraSecurity: o => o.ContextItems((context, items) => items.SetItem("handoff.company", context.CurrentCompanyId!.Value)));

        var security = sp.GetRequiredService<ISpoSecurity>();
        var factory = sp.GetRequiredService<ISpoObjectSpaceFactory>();
        await security.SeedRolesAsync(TenantA);

        using (var sys = factory.CreateSystemObjectSpace("seed", SpoTenantScope.ForTenant(TenantA, [CompanyA])))
        {
            var small = sys.CreateObject<QfDoc>();
            small.Title = "small-doc";
            small.Amount = 10;
            small.Secret = 42;
            sys.SetCompanyOf(small, CompanyA);

            var big = sys.CreateObject<QfDoc>();
            big.Title = "big-doc";
            big.Amount = 500;
            big.Secret = 99;
            sys.SetCompanyOf(big, CompanyA);

            await sys.CommitChangesAsync();
        }

        // Build the ASP.NET Core middleware pipeline with UseSpoAuthentication().
        var app = new ApplicationBuilder(sp);
        app.UseSpoAuthentication();
        var endpointReached = false;
        List<string>? seenTitles = null;
        bool secretWithheld = false;
        app.Run(ctx =>
        {
            endpointReached = true;
            var space = ctx.RequestServices.GetRequiredService<ISpoObjectSpace>();
            Assert.IsType<SpoSecurityContext>(space.Context);
            Assert.True(space.Context.TryGetItem<Guid>("handoff.company", out var activeCompany));
            Assert.Equal(CompanyA, activeCompany);
            var docs = space.Query<QfDoc>().OrderBy(d => d.Title).ToList();
            seenTitles = docs.Select(d => d.Title).ToList();
            try
            {
                _ = docs[0].Secret;
                secretWithheld = false;
            }
            catch (SpoFieldNotGrantedException)
            {
                secretWithheld = true;
            }
            ctx.Response.StatusCode = StatusCodes.Status200OK;
            return Task.CompletedTask;
        });
        var pipeline = app.Build();

        async Task<int> RunRequestAsync(ClaimsPrincipal user, string? companyHeader = null)
        {
            endpointReached = false;
            seenTitles = null;
            secretWithheld = false;
            await using var scope = sp.CreateAsyncScope();
            var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider, User = user };
            if (companyHeader is not null)
                http.Request.Headers["X-Company"] = companyHeader;
            await pipeline(http);
            return http.Response.StatusCode;
        }

        // 1. Validated Clerk claims -> 200 OK, sealed context, query filter hides big-doc, protected Secret withheld.
        var clerkPrincipal = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "u-clerk"), new Claim("role", "Ho.Clerk")], "Bearer"));
        Assert.Equal(StatusCodes.Status200OK, await RunRequestAsync(clerkPrincipal));
        Assert.True(endpointReached);
        Assert.Equal(["small-doc"], seenTitles);
        Assert.True(secretWithheld);

        // 2. Validated Manager claims -> 200 OK, sees both docs and can read Secret.
        var managerPrincipal = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "u-mgr"), new Claim("role", "Ho.Manager")], "Bearer"));
        Assert.Equal(StatusCodes.Status200OK, await RunRequestAsync(managerPrincipal));
        Assert.True(endpointReached);
        Assert.Equal(["big-doc", "small-doc"], seenTitles);
        Assert.False(secretWithheld);

        // 3. Map returns null (no "sub" claim) -> 403 Forbidden before endpoint/ObjectSpace.
        var anonymous = new ClaimsPrincipal(new ClaimsIdentity());
        Assert.Equal(StatusCodes.Status403Forbidden, await RunRequestAsync(anonymous));
        Assert.False(endpointReached);

        // 4. Blank user id -> refused by CreateContext -> 403 Forbidden before endpoint/ObjectSpace.
        var blankSub = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "   "), new Claim("role", "Ho.Clerk")], "Bearer"));
        Assert.Equal(StatusCodes.Status403Forbidden, await RunRequestAsync(blankSub));
        Assert.False(endpointReached);

        // 5. Company outside AllowedCompanyIds -> refused by WithCompany -> 403 Forbidden before endpoint/ObjectSpace.
        Assert.Equal(StatusCodes.Status403Forbidden, await RunRequestAsync(clerkPrincipal, companyHeader: CompanyB.ToString("D")));
        Assert.False(endpointReached);
    }

    [ConformanceFact]
    public void AddSpoAuthenticationRequiresExternalIdentityMapper()
    {
        var services = new ServiceCollection();
        Assert.Throws<InvalidOperationException>(() => services.AddSpoAuthentication(_ => { }));
    }

    [ConformanceFact]
    public void AddSpoAuthenticationRefusesBothModes()
    {
        var services = new ServiceCollection();
        Assert.Throws<InvalidOperationException>(() => services.AddSpoAuthentication(o =>
            o.ExternalIdentity(_ => null).BuiltInIdentity(_ => null)));
    }

    // ---- Built-in mode ----

    private sealed record BuiltInEnv(ServiceProvider Services, RequestDelegate Pipeline, BuiltInProbe Probe);

    private sealed class BuiltInProbe
    {
        public bool EndpointReached { get; set; }

        public SpoSecurityContext? Context { get; set; }
    }

    private BuiltInEnv BuildBuiltIn(Func<ClaimsPrincipal, SpoBuiltInIdentity?>? map = null, bool passwords = false,
        Action<SpoSecurityOptions>? extraSecurity = null)
    {
        var sp = BuildServices(SecurityCase.BuiltIn, tenantAndCompany: true, passwords: passwords, auth: o =>
        {
            o.BuiltInIdentity(map ?? SpoBuiltInIdentity.FromPrincipal);
            o.SelectCompany(http =>
                Guid.TryParse(http.Request.Headers["X-Company"].FirstOrDefault(), out var g) ? g : null);
        }, extraSecurity: extraSecurity);
        var probe = new BuiltInProbe();
        var app = new ApplicationBuilder(sp);
        app.UseSpoAuthentication();
        app.Run(ctx =>
        {
            probe.EndpointReached = true;
            probe.Context = Assert.IsType<SpoSecurityContext>(ctx.RequestServices.GetRequiredService<ISpoObjectSpace>().Context);
            return Task.CompletedTask;
        });
        return new BuiltInEnv(sp, app.Build(), probe);
    }

    private static async Task<SpoBuiltInIdentity> NewBuiltInUserAsync(BuiltInEnv env)
    {
        var factory = env.Services.GetRequiredService<ISpoObjectSpaceFactory>();
        using var space = factory.CreateSystemObjectSpace("test", SpoTenantScope.ForTenant(TenantA));
        var user = space.CreateObject<SpoUser>();
        user.UserName = "user-" + Guid.CreateVersion7().ToString("N");
        user.IsActive = true;
        var link = space.CreateObject<SpoUserCompany>();
        link.User = user;
        link.Company = CompanyA;
        await space.CommitChangesAsync();
        return new SpoBuiltInIdentity(user.Id, user.SecurityStamp, TenantA);
    }

    private static async Task ChangeUserAsync(BuiltInEnv env, SpoBuiltInIdentity identity, Action<SpoUser> change)
    {
        var factory = env.Services.GetRequiredService<ISpoObjectSpaceFactory>();
        using var space = factory.CreateSystemObjectSpace("test", SpoTenantScope.ForTenant(TenantA));
        change(space.Query<SpoUser>().Single(u => u.Id == identity.UserKey));
        await space.CommitChangesAsync();
    }

    private static async Task<int> RunBuiltInAsync(BuiltInEnv env, SpoBuiltInIdentity? identity, string? companyHeader = null)
    {
        env.Probe.EndpointReached = false;
        env.Probe.Context = null;
        await using var scope = env.Services.CreateAsyncScope();
        var principal = identity is null
            ? new ClaimsPrincipal(new ClaimsIdentity())
            : new ClaimsPrincipal(new ClaimsIdentity(identity.ToClaims(), "Cookies"));
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider, User = principal };
        if (companyHeader is not null)
            http.Request.Headers["X-Company"] = companyHeader;
        await env.Pipeline(http);
        return http.Response.StatusCode;
    }

    [ConformanceFact]
    public async Task BuiltInIdentityWithCurrentStampPassesAndSetsContext()
    {
        await using var env = Wrap(BuildBuiltIn());
        await env.Value.Services.GetRequiredService<ISpoSecurity>().SeedRolesAsync(TenantA);
        var identity = await NewBuiltInUserAsync(env.Value);

        Assert.Equal(StatusCodes.Status200OK, await RunBuiltInAsync(env.Value, identity, CompanyA.ToString("D")));
        Assert.True(env.Value.Probe.EndpointReached);
        Assert.Equal(identity.UserKey, env.Value.Probe.Context!.UserKey);
        Assert.Equal(TenantA, env.Value.Probe.Context.TenantId);
        Assert.Equal(CompanyA, env.Value.Probe.Context.CurrentCompanyId);
    }

    [ConformanceFact]
    public async Task BuiltInContextItemsSeeTheSelectedCompany()
    {
        await using var env = Wrap(BuildBuiltIn(extraSecurity: o =>
            o.ContextItems((context, items) => items.SetItem("handoff.company", context.CurrentCompanyId ?? Guid.Empty))));
        await env.Value.Services.GetRequiredService<ISpoSecurity>().SeedRolesAsync(TenantA);
        var identity = await NewBuiltInUserAsync(env.Value);

        Assert.Equal(StatusCodes.Status200OK, await RunBuiltInAsync(env.Value, identity, CompanyA.ToString("D")));
        Assert.True(env.Value.Probe.Context!.TryGetItem<Guid>("handoff.company", out var company));
        Assert.Equal(CompanyA, company);
    }

    [ConformanceFact]
    public async Task BuiltInIdentityWithRotatedStampIsUnauthorized()
    {
        await using var env = Wrap(BuildBuiltIn());
        await env.Value.Services.GetRequiredService<ISpoSecurity>().SeedRolesAsync(TenantA);
        var identity = await NewBuiltInUserAsync(env.Value);
        // Deactivating and reactivating rotates the stamp twice; the user is active again but the session's stamp is old.
        await ChangeUserAsync(env.Value, identity, u => u.IsActive = false);
        await ChangeUserAsync(env.Value, identity, u => u.IsActive = true);

        Assert.Equal(StatusCodes.Status401Unauthorized, await RunBuiltInAsync(env.Value, identity));
        Assert.False(env.Value.Probe.EndpointReached);
    }

    [ConformanceFact]
    public async Task BuiltInIdentityOfInactiveUserIsUnauthorized()
    {
        await using var env = Wrap(BuildBuiltIn());
        await env.Value.Services.GetRequiredService<ISpoSecurity>().SeedRolesAsync(TenantA);
        var identity = await NewBuiltInUserAsync(env.Value);
        await ChangeUserAsync(env.Value, identity, u => u.IsActive = false);

        Assert.Equal(StatusCodes.Status401Unauthorized, await RunBuiltInAsync(env.Value, identity));
        Assert.False(env.Value.Probe.EndpointReached);
    }

    [ConformanceFact]
    public async Task BuiltInIdentityWithDisallowedCompanyIsForbidden()
    {
        await using var env = Wrap(BuildBuiltIn());
        await env.Value.Services.GetRequiredService<ISpoSecurity>().SeedRolesAsync(TenantA);
        var identity = await NewBuiltInUserAsync(env.Value);

        Assert.Equal(StatusCodes.Status403Forbidden, await RunBuiltInAsync(env.Value, identity, CompanyB.ToString("D")));
        Assert.False(env.Value.Probe.EndpointReached);
    }

    [ConformanceFact]
    public async Task BuiltInIdentityMapReturningNullIsUnauthorized()
    {
        await using var env = Wrap(BuildBuiltIn(_ => null));
        Assert.Equal(StatusCodes.Status401Unauthorized, await RunBuiltInAsync(env.Value, null));
        Assert.False(env.Value.Probe.EndpointReached);
    }

    [ConformanceFact]
    public async Task BuiltInIdentityOfUnknownUserIsUnauthorized()
    {
        await using var env = Wrap(BuildBuiltIn());
        await env.Value.Services.GetRequiredService<ISpoSecurity>().SeedRolesAsync(TenantA);
        var stranger = new SpoBuiltInIdentity(Guid.CreateVersion7(), Guid.CreateVersion7(), TenantA);

        Assert.Equal(StatusCodes.Status401Unauthorized, await RunBuiltInAsync(env.Value, stranger));
        Assert.False(env.Value.Probe.EndpointReached);
    }

    private const string SignInName = "cookie-user";
    private const string SignInPassword = "conformance password 37556";

    private static async Task<SpoSignInResult> SignInAsync(BuiltInEnv env)
    {
        var factory = env.Services.GetRequiredService<ISpoObjectSpaceFactory>();
        var users = env.Services.GetRequiredService<ISpoUserService>();
        await env.Services.GetRequiredService<ISpoSecurity>().SeedRolesAsync(TenantA);
        using (var space = factory.CreateSystemObjectSpace("test", SpoTenantScope.ForTenant(TenantA)))
        {
            var user = await users.CreateUserAsync<SpoUser>(space, SignInName, SignInPassword);
            var link = space.CreateObject<SpoUserCompany>();
            link.User = user;
            link.Company = CompanyA;
            await space.CommitChangesAsync();
        }
        var result = await env.Services.GetRequiredService<ISpoSecurity>().SignInWithPasswordAsync(TenantA, SignInName, SignInPassword);
        Assert.Equal(SpoSignInStatus.Succeeded, result.Status);
        return result;
    }

    [ConformanceFact]
    public async Task BuiltInIdentityFromSignInContextIsAcceptedUntilThePasswordChanges()
    {
        await using var env = Wrap(BuildBuiltIn(passwords: true));
        var result = await SignInAsync(env.Value);
        var identity = SpoBuiltInIdentity.FromContext(result.Context!)!;
        Assert.Equal(result.Context!.UserKey, identity.UserKey);
        Assert.Equal(result.Context.SecurityStamp, identity.SecurityStamp);
        Assert.Equal(TenantA, identity.TenantId);

        var read = SpoBuiltInIdentity.FromPrincipal(new ClaimsPrincipal(new ClaimsIdentity(identity.ToClaims(), "Cookies")))!;
        Assert.Equal(identity.UserKey, read.UserKey);
        Assert.Equal(identity.SecurityStamp, read.SecurityStamp);
        Assert.Equal(identity.TenantId, read.TenantId);

        Assert.Equal(StatusCodes.Status200OK, await RunBuiltInAsync(env.Value, identity, CompanyA.ToString("D")));
        Assert.True(env.Value.Probe.EndpointReached);

        var factory = env.Value.Services.GetRequiredService<ISpoObjectSpaceFactory>();
        using (var space = factory.CreateSystemObjectSpace("test", SpoTenantScope.ForTenant(TenantA)))
        {
            var user = space.Query<SpoUser>().Single(u => u.Id == identity.UserKey);
            await env.Value.Services.GetRequiredService<ISpoUserService>()
                .ChangePasswordAsync(space, user, SignInPassword, "another conformance password 81342");
            await space.CommitChangesAsync();
        }

        Assert.Equal(StatusCodes.Status401Unauthorized, await RunBuiltInAsync(env.Value, identity, CompanyA.ToString("D")));
        Assert.False(env.Value.Probe.EndpointReached);
    }

    [ConformanceFact]
    public async Task BuiltInIdentityFromExternalContextIsNull()
    {
        await using var sp = BuildServices(SecurityCase.External);
        var context = sp.GetRequiredService<ISpoSecurity>().CreateContext(new SpoExternalIdentity { UserId = "u-ext" });
        Assert.Null(context.SecurityStamp);
        Assert.Null(SpoBuiltInIdentity.FromContext(context));
    }

    [ConformanceFact]
    public void BuiltInIdentityClaimsRoundTrip()
    {
        var identity = new SpoBuiltInIdentity(Guid.CreateVersion7(), Guid.CreateVersion7(), TenantA);
        var read = SpoBuiltInIdentity.FromPrincipal(new ClaimsPrincipal(new ClaimsIdentity(identity.ToClaims(), "Cookies")));
        Assert.NotNull(read);
        Assert.Equal(identity.UserKey, read.UserKey);
        Assert.Equal(identity.SecurityStamp, read.SecurityStamp);
        Assert.Equal(TenantA, read.TenantId);

        var noTenant = new SpoBuiltInIdentity(Guid.CreateVersion7(), Guid.CreateVersion7());
        Assert.Null(SpoBuiltInIdentity.FromPrincipal(new ClaimsPrincipal(new ClaimsIdentity(noTenant.ToClaims(), "Cookies")))!.TenantId);

        // Unauthenticated, repeated or malformed claims read as no identity.
        Assert.Null(SpoBuiltInIdentity.FromPrincipal(new ClaimsPrincipal(new ClaimsIdentity(identity.ToClaims()))));
        Assert.Null(SpoBuiltInIdentity.FromPrincipal(new ClaimsPrincipal(new ClaimsIdentity(
            [.. identity.ToClaims(), new Claim(SpoBuiltInIdentity.UserKeyClaimType, Guid.CreateVersion7().ToString("D"))], "Cookies"))));
        Assert.Null(SpoBuiltInIdentity.FromPrincipal(new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(SpoBuiltInIdentity.UserKeyClaimType, "not-a-guid"), new Claim(SpoBuiltInIdentity.SecurityStampClaimType, identity.SecurityStamp.ToString("D"))], "Cookies"))));
        // Claims of a further identity that no scheme authenticated do not count.
        Assert.Null(SpoBuiltInIdentity.FromPrincipal(new ClaimsPrincipal([new ClaimsIdentity([new Claim("name", "a")], "Cookies"), new ClaimsIdentity(identity.ToClaims())])));
        Assert.Throws<ArgumentException>(() => new SpoBuiltInIdentity(Guid.Empty, identity.SecurityStamp));
        Assert.Throws<ArgumentException>(() => new SpoBuiltInIdentity(identity.UserKey, Guid.Empty));
    }

    [ConformanceFact]
    public async Task SignInEndpointStaysReachableWhenMiddlewareCoversOnlyProtectedPaths()
    {
        // The documented host layout (site/security.md): the middleware is applied to /api only.
        await using var env = Wrap(BuildBuiltIn());
        var reached = new List<string>();
        var app = new ApplicationBuilder(env.Value.Services);
        app.UseWhen(c => c.Request.Path.StartsWithSegments("/api"), b => b.UseSpoAuthentication());
        app.Run(ctx =>
        {
            reached.Add(ctx.Request.Path.Value!);
            return Task.CompletedTask;
        });
        var pipeline = app.Build();

        async Task<int> SendAsync(string path)
        {
            await using var scope = env.Value.Services.CreateAsyncScope();
            var http = new DefaultHttpContext
            {
                RequestServices = scope.ServiceProvider,
                User = new ClaimsPrincipal(new ClaimsIdentity()),
            };
            http.Request.Path = path;
            await pipeline(http);
            return http.Response.StatusCode;
        }

        Assert.Equal(StatusCodes.Status200OK, await SendAsync("/signin"));
        Assert.Equal(StatusCodes.Status401Unauthorized, await SendAsync("/api/orders"));
        Assert.Equal(["/signin"], reached);
    }

    private static AsyncDisposable<BuiltInEnv> Wrap(BuiltInEnv env) => new(env, env.Services);

    private readonly struct AsyncDisposable<T>(T value, IAsyncDisposable inner) : IAsyncDisposable
    {
        public T Value { get; } = value;

        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }
}
