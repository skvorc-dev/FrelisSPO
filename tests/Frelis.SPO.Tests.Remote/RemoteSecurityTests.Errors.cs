using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.MiddleTier;
using Frelis.SPO.MiddleTier.Client;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Security;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.Remote;

/// <summary>The codes of the security package a middle-tier client gets: an expired sign-in (SPO1311), a refused security change (SPO1306) and a commit's rejection codes.</summary>
public abstract partial class RemoteSecurityTests
{
    [ConformanceFact]
    public async Task AContextThatExpiresDuringARequestTellsTheClientToSignInAgain()
    {
        SecurityHost? started = null;
        Guid userId = default;
        var deactivate = false;
        await using var host = await StartHostAsync(external: false, middleTier: o => o.UseRequestAuthenticator(async (_, _, ct) =>
        {
            // The context was sealed a moment ago; the user is deactivated before the request's first database call.
            if (deactivate)
            {
                using var system = started!.ServerFactory.CreateSystemObjectSpace("deactivate", SpoTenantScope.ForTenant(TenantA));
                system.GetObjectByKey<SpoUser>(userId)!.IsActive = false;
                await system.CommitChangesAsync(ct);
                deactivate = false;
            }
            return true;
        }));
        started = host;
        (userId, var stamp) = await SeedUserAsync(host, "expiring", "Rs.Manager");
        SpoRemoteIdentity Identity() => new()
        {
            UserId = userId.ToString("D", System.Globalization.CultureInfo.InvariantCulture), SecurityStamp = stamp, TenantId = TenantA,
            AllowedCompanyIds = [CompanyA],
        };
        host.Tokens["expiring"] = Identity();

        async Task ReactivateAsync()
        {
            using var system = host.ServerFactory.CreateSystemObjectSpace("reactivate", SpoTenantScope.ForTenant(TenantA));
            var user = system.GetObjectByKey<SpoUser>(userId)!;
            user.IsActive = true;
            await system.CommitChangesAsync();
            stamp = user.SecurityStamp;
            host.Tokens["expiring"] = Identity();
        }

        async Task ExpiresAsync(Func<ISpoObjectSpace, Task> request)
        {
            await using var space = await host.OpenClientAsync("expiring");
            var documents = await Frelis.SPO.Core.Query.SpoQueryableExtensions.ToListAsync(space.Query<RsDoc>().OrderBy(d => d.Title));
            Assert.Equal(2, documents.Count);
            var expected = documents.Select(d => (d.Id, d.Amount, d.Version)).ToArray();
            foreach (var document in documents)
                document.Amount++;
            deactivate = true;
            var refused = await Assert.ThrowsAsync<SpoMiddleTierClientException>(() => request(space));
            Assert.Equal((SpoSecurityContextExpiredException.ErrorCode, 401), (refused.Code, refused.StatusCode));
            await ReactivateAsync();

            await using var verify = await host.OpenClientAsync("expiring");
            var stored = await Frelis.SPO.Core.Query.SpoQueryableExtensions.ToListAsync(verify.Query<RsDoc>().OrderBy(d => d.Title));
            Assert.Equal(expected, stored.Select(d => (d.Id, d.Amount, d.Version)));
        }

        await ExpiresAsync(space => Frelis.SPO.Core.Query.SpoQueryableExtensions.ToListAsync(space.Query<RsDoc>()));
        await ExpiresAsync(space => space.CommitChangesAsync());
        await ExpiresAsync(_ => host.ClientFactory("expiring").RunServerActionAsync<RsEmptyRequest, RsCountResult>(
            "count-docs", new RsEmptyRequest(), RsActionJsonContext.Default, new SpoServerActionOptions { CompanyIds = [CompanyA] }));
    }

    [ConformanceFact]
    public async Task AnActionThatChangesSecurityDataWithoutTheRightGivesTheClientItsCode()
    {
        SecurityHost? started = null;
        await using var host = await StartHostAsync(external: false, middleTier: o => o.MapAction<RsEmptyRequest, RsCountResult>("new-user", async (ctx, _, ct) =>
        {
            await SpoSecurity.CreateUserService(started!.Definition).CreateUserAsync<SpoUser>(ctx.ObjectSpace, "another", cancellationToken: ct);
            return new RsCountResult(1, true);
        }, RsActionJsonContext.Default, "AnyAuth"));
        started = host;
        var (userId, stamp) = await SeedUserAsync(host, "clerk", "Rs.Clerk");
        host.Tokens["clerk"] = new SpoRemoteIdentity
        {
            UserId = userId.ToString("D", System.Globalization.CultureInfo.InvariantCulture), SecurityStamp = stamp, TenantId = TenantA,
            AllowedCompanyIds = [CompanyA],
        };

        var refused = await Assert.ThrowsAsync<SpoMiddleTierClientException>(() => host.ClientFactory("clerk").RunServerActionAsync<RsEmptyRequest, RsCountResult>(
            "new-user", new RsEmptyRequest(), RsActionJsonContext.Default, new SpoServerActionOptions { CompanyIds = [CompanyA] }));

        Assert.Equal((SpoSecurityException.SecurityDataDenied, 403), (refused.Code, refused.StatusCode));
    }

    // The server's own commit inside the action is the local commit the client's answer is held against.
    [ConformanceTheory]
    [InlineData("", SpoSecurityException.NameBlank)]
    [InlineData("another", SpoSecurityException.SecurityDataDenied)]
    public async Task ARejectionOfASecurityClassGivesTheClientTheCodeALocalCommitHas(string name, string code)
    {
        SpoCommitRejectedException? local = null;
        await using var host = await StartHostAsync(external: false, middleTier: o => o.MapAction<RsEmptyRequest, RsCountResult>("save-user", async (ctx, _, ct) =>
        {
            var user = ctx.ObjectSpace.CreateObject<SpoUser>();
            user.UserName = name;
            try
            {
                await ctx.ObjectSpace.CommitChangesAsync(ct);
            }
            catch (SpoCommitRejectedException rejected)
            {
                local = rejected;
                throw;
            }
            return new RsCountResult(1, true);
        }, RsActionJsonContext.Default, "AnyAuth"));
        var (userId, stamp) = await SeedUserAsync(host, "clerk", "Rs.Clerk");
        host.Tokens["clerk"] = new SpoRemoteIdentity
        {
            UserId = userId.ToString("D", System.Globalization.CultureInfo.InvariantCulture), SecurityStamp = stamp, TenantId = TenantA,
            AllowedCompanyIds = [CompanyA],
        };

        var refused = await Assert.ThrowsAsync<SpoMiddleTierClientException>(() => host.ClientFactory("clerk").RunServerActionAsync<RsEmptyRequest, RsCountResult>(
            "save-user", new RsEmptyRequest(), RsActionJsonContext.Default, new SpoServerActionOptions { CompanyIds = [CompanyA] }));

        Assert.Equal(code, local!.Rejections[0].Code);
        Assert.Equal((local.Rejections[0].Code, 422), (refused.Code, refused.StatusCode));
        Assert.Null(refused.Entity);
    }

    private static async Task<(Guid User, Guid Stamp)> SeedUserAsync(SecurityHost host, string name, string role)
    {
        using var system = host.ServerFactory.CreateSystemObjectSpace("seed-users", SpoTenantScope.ForTenant(TenantA));
        var user = system.CreateObject<SpoUser>();
        user.UserName = name;
        user.IsActive = true;
        var company = system.CreateObject<SpoUserCompany>();
        (company.User, company.Company) = (user, CompanyA);
        var assignment = system.CreateObject<SpoUserRole>();
        (assignment.User, assignment.Role, assignment.Company) = (user, system.Query<SpoRole>().Single(r => r.Name == role), CompanyA);
        await system.CommitChangesAsync();
        return (user.Id, user.SecurityStamp);
    }
}
