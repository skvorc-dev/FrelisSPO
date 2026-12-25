using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Hosting;
using Frelis.SPO.Security;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.Remote;

/// <summary>What site/security.md says a rule means: grants of a base class, Write rules, and a change beside a reference to a hidden row.</summary>
public abstract class RuleMeaningTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly ProviderFixture fixture = fixture;

    private static readonly SmFolderRow Hidden = new(Guid.CreateVersion7(), 0, 0, "hidden", 2);
    private static readonly SmItemRow Low = Item("low", 1);
    private static readonly SmItemRow High = Item("high", 7);

    private static SmItemRow Item(string name, int amount) =>
        new(Guid.CreateVersion7(), 0, 0, false, false, name, amount, null, null, null, null, Hidden, 0, 0, []);

    private static SmUser User(string name, params SmRule[] rules) =>
        new(name, 0, [0], [0], 0, new Dictionary<int, IReadOnlyList<SmRole>> { [0] = [new SmRole(name, rules, false, false)] }, Uniform: true);

    private static SmRule Rule(SpoOperations operations, SmCriterion? where = null) => new(SmClass.Item, operations, where);

    // Reads every item, writes those below five; sees only folders of kind 1, so the folder of every item is hidden.
    private static readonly SmUser Writer = User("writer", Rule(SpoOperations.Read),
        Rule(SpoOperations.Write, new SmCriterion.Number(SmField.Amount, SmOp.Lt, 5)), new SmRule(SmClass.Folder, SpoOperations.Read, null, 1));

    private Task<SmWorld> WorldAsync(bool remote) =>
        SmWorld.CreateAsync(fixture.CreateDatabase(), new SmData([], [Hidden], [], [Low, High]), [Writer], remote);

    [ConformanceTheory]
    [InlineData(false, "low", 7)]
    [InlineData(true, "low", 7)]
    [InlineData(false, "high", 1)]
    [InlineData(true, "high", 1)]
    public async Task AWriteRuleHoldsForTheOldAndTheNewValues(bool remote, string name, int amount)
    {
        await using var world = await WorldAsync(remote);
        var row = name == "low" ? Low : High;
        using (var space = await world.OpenAsync(Writer, remote))
        {
            space.GetObjectByKey<SmItem>(row.Id)!.Amount = amount;
            await Assert.ThrowsAsync<SpoAccessDeniedException>(async () => await space.CommitChangesAsync());
        }

        using var system = world.System(0);
        Assert.Equal(row.Amount, system.GetObjectByKey<SmItem>(row.Id)!.Amount);
    }

    [ConformanceTheory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task AChangeBesideAnUnchangedReferenceToAHiddenRowIsSavedAndKeepsIt(bool remote, bool loadTheReference)
    {
        await using var world = await WorldAsync(remote);
        using (var space = await world.OpenAsync(Writer, remote))
        {
            var item = space.GetObjectByKey<SmItem>(Low.Id)!;
            if (loadTheReference)
                Assert.Null(item.Folder);
            item.Amount = 2;
            await space.CommitChangesAsync();
        }

        using var system = world.System(0);
        var stored = system.GetObjectByKey<SmItem>(Low.Id)!;
        Assert.Equal((2, Hidden.Id), (stored.Amount, stored.Folder?.Id));
    }

    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AGrantOnABaseClassCoversDerivedClassesAndNotTheReverse(bool onBase)
    {
        var definition = new SpoModelBuilder().AddModule<SecurityModelModule>().UseTenantMode().UseCompanyMode().UseSecurity(o => o.ExternalIdentity()).Define();
        using var database = fixture.CreateDatabase();
        var provider = database.CreateProvider();
        using var factory = (IDisposable)SpoDataLayers.Create(d => d.Default(definition, provider,
            provider.HasConnectionSource ? null : database.ConnectionString, o => o.AllowSystemObjectSpace = true));
        var spaces = (ISpoObjectSpaceFactory)factory;
        var security = SpoSecurity.Create(definition, spaces);
        var tenant = SmWorld.Tenants[0];
        var company = SmWorld.Companies[0];
        using (var system = spaces.CreateSystemObjectSpace("test", SpoTenantScope.ForTenant(tenant, SmWorld.Companies)))
        {
            var item = system.CreateObject<SmItem>();
            item.Name = "item";
            var special = system.CreateObject<SmSpecial>();
            special.Name = "special";
            system.SetCompanyOf(item, company);
            system.SetCompanyOf(special, company);
            var role = system.CreateObject<SpoRole>();
            role.Name = "r";
            var rule = system.CreateObject<SpoAccessRule>();
            (rule.Role, rule.EntityId, rule.Operations) =
                (role, onBase ? SmItem.SpoMetadata.Id.Value : SmSpecial.SpoMetadata.Id.Value, (int)SpoOperations.Read);
            await system.CommitChangesAsync();
        }
        var context = security.CreateContext(new SpoExternalIdentity { UserId = "u", Roles = ["r"], TenantId = tenant, AllowedCompanyIds = [company] })
            .WithCompany(company);
        using var space = spaces.CreateObjectSpace(new SpoObjectSpaceOptions { Context = context });

        if (onBase)
        {
            Assert.Equal(["item", "special"], space.Query<SmItem>().ToList().Select(x => x.Name).Order(StringComparer.Ordinal));
            Assert.Equal("special", Assert.Single(space.Query<SmSpecial>().ToList()).Name);
        }
        else
        {
            Assert.Throws<SpoAccessDeniedException>(() => space.Query<SmItem>().ToList());
            Assert.Empty(space.Query<SmSpecial>().ToList());
        }
    }
}
