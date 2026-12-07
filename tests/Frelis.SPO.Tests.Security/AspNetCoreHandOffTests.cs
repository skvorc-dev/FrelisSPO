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
/// (<see cref="SecurityAuditAccess"/>, <see cref="SpoSecurityOperations"/>), and the ASP.NET Core external-identity hand-off
/// (<see cref="SpoAspNetCoreServiceCollectionExtensions.AddSpoAuthentication"/>) (card P1.F14.13, points 2, 3 and 4).
/// </summary>
public abstract class AspNetCoreHandOffTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly Guid TenantA = new("0195f3a0-0000-7000-8000-00000001413a");
    private static readonly Guid CompanyA = new("0195f3a0-0000-7000-8000-00000001413b");
    private static readonly Guid CompanyB = new("0195f3a0-0000-7000-8000-00000001413c");

    private ServiceProvider BuildServices(SecurityCase shape, bool tenantAndCompany = false, Action<SpoAuthenticationOptions>? auth = null)
    {
        var builder = new SpoModelBuilder().UseSecurity(o =>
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
        });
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
        });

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
}
