using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Security;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.Security;

/// <summary>
/// Several instances seeding the roles of one tenant at once (card P1.F14.3, D-89) on every provider: the row lock of the tenant's version row takes
/// turns, so the roles and their edges are written once and no instance fails.
/// </summary>
public abstract class RoleSeedingConcurrencyTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private const int Instances = 4;

    private static void Roles(SpoSecurityRolesBuilder r)
    {
        r.Add("Sales.User");
        r.Add("Sales.Manager", implies: "Sales.User");
        r.Add("Sales.Admin").Administrative().Implies("Sales.Manager", "Sales.User");
        r.Add("Support.Agent");
    }

    private ISpoObjectSpaceFactory Factory(SpoModelDefinition definition)
    {
        var provider = NewProvider();
        return SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString, o => o.AllowSystemObjectSpace = true));
    }

    [ConformanceTheory]
    [InlineData(SecurityCase.External)]
    [InlineData(SecurityCase.BuiltIn)]
    public async Task SeedingFromSeveralInstancesAtOnceWritesTheRolesOnce(SecurityCase shape)
    {
        var tenants = new[] { Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7() };
        var definition = new SpoModelBuilder().UseSecurity(o =>
        {
            if (shape == SecurityCase.External)
                o.ExternalIdentity();
            o.Roles(Roles);
        }).UseTenantMode().UseAudit(SpoAuditLevel.Security, audit => audit.NoSeals()).Define();
        // Each instance is its own data layer on the same database, as two processes would be. The schema exists before they race.
        var factories = Enumerable.Range(0, Instances).Select(_ => Factory(definition)).ToList();
        try
        {
            using (var first = factories[0].CreateSystemObjectSpace("test", SpoTenantScope.ForTenant(tenants[0])))
                Assert.Empty(first.Query<SpoRole>().ToList());
            var services = factories.Select(f => SpoSecurity.Create(definition, f)).ToList();

            foreach (var tenant in tenants)
                await Task.WhenAll(services.Select(async s =>
                {
                    await Task.Yield();
                    await s.SeedRolesAsync(tenant);
                }));

            foreach (var tenant in tenants)
            {
                using var space = factories[0].CreateSystemObjectSpace("test", SpoTenantScope.ForTenant(tenant));
                var roles = space.Query<SpoRole>().ToList();
                Assert.Equal(["Sales.Admin", "Sales.Manager", "Sales.User", "Support.Agent"], roles.Select(r => r.Name).Order(StringComparer.Ordinal));
                Assert.All(roles, r => Assert.True(r.IsCodeDefined));
                Assert.Equal(3, space.Query<SpoRoleImplies>().Count());
                Assert.Single(space.Query<SpoSecurityVersion>().ToList());
                Assert.Single(await space.Audit.Query().ToListAsync(), entry => entry.Kind == SpoAuditKind.SecuritySeed);
            }
        }
        finally
        {
            foreach (var factory in factories)
                factory.Dispose();
        }
    }
}
