using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Hosting;
using Frelis.SPO.Security;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.Remote;

[SpoEntity("7d1e4a10-5b2c-4d31-9e6f-1a2b3c4d5021")]
public sealed partial class VgPerson : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(20)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

[SpoCompanyOwned]
[SpoEntity("7d1e4a10-5b2c-4d31-9e6f-1a2b3c4d5022", Table = "vg_doc")]
public sealed partial class VgDoc : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(20)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";
    [SpoField(2)] public int Amount { get => field; set => SetPropertyValue(nameof(Amount), ref field, value); }
    [SpoField(3)] public int Salary { get => GetPropertyValue(nameof(Salary), ref field); set => SetPropertyValue(nameof(Salary), ref field, value); }
    [SpoField(4), SpoAssociation("VgDoc-Person")] public partial VgPerson? Person { get; set; }
    [SpoAssociation("VgLine-Doc")] public partial SpoCollection<VgLine> Lines { get; }
}

[SpoCompanyOwned]
[SpoEntity("7d1e4a10-5b2c-4d31-9e6f-1a2b3c4d502a")]
public sealed partial class VgLine : SPOBaseObject
{
    [SpoField(1)] public int Quantity { get => field; set => SetPropertyValue(nameof(Quantity), ref field, value); }
    [SpoField(2), SpoAssociation("VgLine-Doc")] public partial VgDoc? Doc { get; set; }
}

[SpoEntity("7d1e4a10-5b2c-4d31-9e6f-1a2b3c4d502b")]
public partial class VgAnimal : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(20)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

[SpoEntity("7d1e4a10-5b2c-4d31-9e6f-1a2b3c4d502c"), SpoMapInheritance(SpoInheritance.ParentTable)]
public sealed partial class VgDog : VgAnimal
{
    [SpoField(2)] public int Age { get => field; set => SetPropertyValue(nameof(Age), ref field, value); }
}

/// <summary>A view with a row rule of its own: a declaration.</summary>
[SpoView("7d1e4a10-5b2c-4d31-9e6f-1a2b3c4d5023")]
public sealed partial class VgDocView : SPOBaseView<Guid>, ISpoView<VgDocView>
{
    public partial string Title { get; init; }
    public partial int Amount { get; init; }
    public partial int Salary { get; init; }
    public partial string? PersonName { get; init; }

    [SpoViewFilter]
    public static SpoFilter All => SpoFilter.FromLambda<VgDocView>(v => v.Amount >= 0);

    public static IQueryable<VgDocView> Define(ISpoViewSource s) =>
        s.Query<VgDoc>().Select(d => new VgDocView { Id = d.Id, Title = d.Title, Amount = d.Amount, Salary = d.Salary, PersonName = d.Person!.Name });
}

[SpoView("7d1e4a10-5b2c-4d31-9e6f-1a2b3c4d5024"), SpoViewUnrestricted("test")]
public sealed partial class VgOpenView : SPOBaseView<Guid>, ISpoView<VgOpenView>
{
    public partial string Title { get; init; }
    public partial int Salary { get; init; }

    public static IQueryable<VgOpenView> Define(ISpoViewSource s) => s.Query<VgDoc>().Select(d => new VgOpenView { Id = d.Id, Title = d.Title, Salary = d.Salary });
}

/// <summary>No declaration: shows only what every source shows. It joins a second class.</summary>
[SpoView("7d1e4a10-5b2c-4d31-9e6f-1a2b3c4d5025")]
public sealed partial class VgPlainView : SPOBaseView<Guid>, ISpoView<VgPlainView>
{
    public partial string Title { get; init; }
    public partial int Amount { get; init; }
    public partial string? PersonName { get; init; }

    public static IQueryable<VgPlainView> Define(ISpoViewSource s) =>
        s.Query<VgDoc>().Select(d => new VgPlainView { Id = d.Id, Title = d.Title, Amount = d.Amount, PersonName = d.Person!.Name });
}

[SpoView("7d1e4a10-5b2c-4d31-9e6f-1a2b3c4d5026")]
public sealed partial class VgOverView : SPOBaseView<Guid>, ISpoView<VgOverView>
{
    public partial string Title { get; init; }

    public static IQueryable<VgOverView> Define(ISpoViewSource s) => s.Query<VgPlainView>().Select(v => new VgOverView { Id = v.Id, Title = v.Title });
}

/// <summary>Reads the lines of a document only in its condition, through a collection.</summary>
[SpoView("7d1e4a10-5b2c-4d31-9e6f-1a2b3c4d5027")]
public sealed partial class VgLineFlagView : SPOBaseView<Guid>, ISpoView<VgLineFlagView>
{
    public partial string Title { get; init; }

    public static IQueryable<VgLineFlagView> Define(ISpoViewSource s) =>
        s.Query<VgDoc>().Where(d => d.Lines.Any(l => l.Quantity > 5)).Select(d => new VgLineFlagView { Id = d.Id, Title = d.Title });
}

[SpoView("7d1e4a10-5b2c-4d31-9e6f-1a2b3c4d5028")]
public sealed partial class VgDogView : SPOBaseView<Guid>, ISpoView<VgDogView>
{
    public partial string Name { get; init; }

    public static IQueryable<VgDogView> Define(ISpoViewSource s) => s.Query<VgDog>().Select(d => new VgDogView { Id = d.Id, Name = d.Name });
}

/// <summary>Over the base class of a hierarchy, without a declaration.</summary>
[SpoView("7d1e4a10-5b2c-4d31-9e6f-1a2b3c4d502d")]
public sealed partial class VgAnimalView : SPOBaseView<Guid>, ISpoView<VgAnimalView>
{
    public partial string Name { get; init; }

    public static IQueryable<VgAnimalView> Define(ISpoViewSource s) => s.Query<VgAnimal>().Select(a => new VgAnimalView { Id = a.Id, Name = a.Name });
}

[SpoView("7d1e4a10-5b2c-4d31-9e6f-1a2b3c4d5029", Existing = true, Name = "vg_existing", IdColumn = "item_key")]
public sealed partial class VgExistingView : SPOBaseView<Guid>
{
    public partial string Title { get; init; }
}

public sealed class ViewGrantModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
        [VgPerson.SpoMetadata, VgDoc.SpoMetadata, VgLine.SpoMetadata, VgAnimal.SpoMetadata, VgDog.SpoMetadata];

    public IEnumerable<ViewMetadata> Views =>
    [
        VgDocView.SpoMetadata, VgOpenView.SpoMetadata, VgPlainView.SpoMetadata, VgOverView.SpoMetadata, VgLineFlagView.SpoMetadata,
        VgDogView.SpoMetadata, VgAnimalView.SpoMetadata,
    ];
}

/// <summary>A view the application made in the database itself, apart from the others because the database must hold it first.</summary>
public sealed class ViewGrantExistingModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [];

    public IEnumerable<ViewMetadata> Views => [VgExistingView.SpoMetadata];
}

/// <summary>What a grant on a view shows (site/security.md, Views): never more than its sources allow, unless the view declares that itself.</summary>
public abstract class ViewGrantTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly Guid Tenant = Guid.CreateVersion7(), OtherTenant = Guid.CreateVersion7();
    private static readonly Guid Company = Guid.CreateVersion7(), OtherCompany = Guid.CreateVersion7();

    private static readonly Guid Doc = VgDoc.SpoMetadata.Id.Value, Person = VgPerson.SpoMetadata.Id.Value, Line = VgLine.SpoMetadata.Id.Value;
    private static readonly Guid Animal = VgAnimal.SpoMetadata.Id.Value, Dog = VgDog.SpoMetadata.Id.Value;
    private static readonly Guid DocView = VgDocView.SpoMetadata.Id.Value, OpenView = VgOpenView.SpoMetadata.Id.Value;
    private static readonly Guid PlainView = VgPlainView.SpoMetadata.Id.Value, OverView = VgOverView.SpoMetadata.Id.Value;
    private static readonly Guid FlagView = VgLineFlagView.SpoMetadata.Id.Value, DogView = VgDogView.SpoMetadata.Id.Value;
    private static readonly Guid Existing = VgExistingView.SpoMetadata.Id.Value;

    private static readonly Guid AnimalView = VgAnimalView.SpoMetadata.Id.Value;

    private const string OnlyOne = """{"field":"Amount","op":"eq","value":1}""";

    private readonly ProviderFixture fixture = fixture;

    private sealed record Grant(Guid Entity, string? Criteria = null, bool Salary = false)
    {
        public SpoOperations Operations { get; init; } = SpoOperations.Read;
    }

    private sealed class World(ProviderDatabase database, IDisposable factory, ISpoObjectSpaceFactory spaces, ISpoSecurity security, SpoModelDefinition definition)
        : IDisposable
    {
        public ProviderDatabase Database => database;

        public ISpoSecurity Security => security;

        public SpoModelDefinition Definition => definition;

        public ISpoObjectSpaceFactory Spaces => spaces;

        public ISpoObjectSpace System() => spaces.CreateSystemObjectSpace("test", SpoTenantScope.ForTenant(Tenant, [Company, OtherCompany]));

        public ISpoObjectSpace Open(string role = "r", params Guid[] companies)
        {
            var active = companies.Length == 0 ? [Company] : companies;
            var context = security.CreateContext(new SpoExternalIdentity { UserId = "u", Roles = [role], TenantId = Tenant, AllowedCompanyIds = active })
                .WithCompany(active[0]).WithActiveCompanies(active);
            return spaces.CreateObjectSpace(new SpoObjectSpaceOptions { Context = context });
        }

        public void Dispose()
        {
            factory.Dispose();
            database.Dispose();
        }
    }

    /// <summary>The name of an object of the test database as a raw statement writes it.</summary>
    protected virtual string Qualified(ProviderDatabase database, string name) => $"\"{name}\"";

    private static SpoModelDefinition Define(Action<SpoSecurityRolesBuilder>? roles, bool existing = false)
    {
        var builder = new SpoModelBuilder().AddModule<ViewGrantModule>().UseTenantMode().UseCompanyMode();
        if (existing)
            builder.AddModule<ViewGrantExistingModule>();
        return builder.UseSecurity(o =>
        {
            o.ExternalIdentity().ProtectField<VgDoc>(x => x.Salary);
            o.Roles(r =>
            {
                r.Add("admin").Administrative();
                roles?.Invoke(r);
            });
        }).Define();
    }

    private async Task<World> WorldAsync(Grant[] grants, Action<SpoSecurityRolesBuilder>? roles = null)
    {
        var definition = Define(roles);
        var database = fixture.CreateDatabase();
        var provider = database.CreateProvider();
        var factory = SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : database.ConnectionString, o => o.AllowSystemObjectSpace = true));
        var security = SpoSecurity.Create(definition, factory);
        await security.SeedRolesAsync(Tenant);
        foreach (var (tenant, mine) in new[] { (Tenant, true), (OtherTenant, false) })
        {
            using var system = factory.CreateSystemObjectSpace("test", SpoTenantScope.ForTenant(tenant, [Company, OtherCompany]));
            var person = system.CreateObject<VgPerson>();
            person.Name = "secret person";
            foreach (var (title, amount, company, deleted) in new[] { ("granted", 1, Company, false), ("other row", 2, Company, false), ("deleted", 1, Company, true), ("other company", 1, OtherCompany, false) })
            {
                var doc = system.CreateObject<VgDoc>();
                (doc.Title, doc.Amount, doc.Salary, doc.Person) = (mine ? title : "other tenant", amount, 100, person);
                system.SetCompanyOf(doc, company);
                var line = system.CreateObject<VgLine>();
                (line.Doc, line.Quantity) = (doc, 10);
                system.SetCompanyOf(line, company);
                if (deleted)
                {
                    await system.CommitChangesAsync();
                    system.Delete(doc);
                }
            }
            var dog = system.CreateObject<VgDog>();
            dog.Name = "rex";
            if (mine && grants.Length > 0)
            {
                var role = system.CreateObject<SpoRole>();
                role.Name = "r";
                foreach (var grant in grants)
                    Add(system, role, grant);
            }
            await system.CommitChangesAsync();
        }
        return new World(database, (IDisposable)factory, factory, security, definition);
    }

    private static void Add(ISpoObjectSpace system, SpoRole role, Grant grant)
    {
        var rule = system.CreateObject<SpoAccessRule>();
        (rule.Role, rule.EntityId, rule.Operations, rule.Criteria) = (role, grant.Entity, (int)grant.Operations, grant.Criteria);
        if (!grant.Salary)
            return;
        var member = system.CreateObject<SpoMemberGrant>();
        (member.Role, member.EntityId, member.FieldNumber, member.Operations) = (role, grant.Entity, 3, (int)SpoOperations.Read);
    }

    private static string Titles(IEnumerable<string> titles) => string.Join(",", titles.Order(StringComparer.Ordinal));

    private static string Plain(ISpoObjectSpace user) => Titles(user.Query<VgPlainView>().ToList().Select(v => v.Title));

    private static string Docs(ISpoObjectSpace user) => Titles(user.Query<VgDocView>().Select(v => new { v.Title }).ToList().Select(v => v.Title));

    [ConformanceFact]
    public async Task AViewShowsItsRowsOfTheTenantAndTheCompanyWithoutSoftDeletedOnes()
    {
        using var world = await WorldAsync([new Grant(DocView)]);
        using var user = world.Open();
        Assert.Equal("granted,other row", Docs(user));
        Assert.Equal(2, user.Query<VgDocView>().Count());
    }

    [ConformanceFact]
    public async Task AGrantOnAViewCountsOnlyInTheCompanyItIsHeldIn()
    {
        // The role names the view in one company only: its rows of the other company stay hidden although both companies are active.
        var definition = Define(null);
        using var database = fixture.CreateDatabase();
        var provider = database.CreateProvider();
        using var factory = (IDisposable)SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : database.ConnectionString, o => o.AllowSystemObjectSpace = true));
        var spaces = (ISpoObjectSpaceFactory)factory;
        var security = SpoSecurity.Create(definition, spaces);
        using (var system = spaces.CreateSystemObjectSpace("test", SpoTenantScope.ForTenant(Tenant, [Company, OtherCompany])))
        {
            foreach (var (title, company) in new[] { ("here", Company), ("there", OtherCompany) })
            {
                var doc = system.CreateObject<VgDoc>();
                doc.Title = title;
                system.SetCompanyOf(doc, company);
            }
            foreach (var (name, entity) in new[] { ("views", DocView), ("nothing", Person) })
            {
                var role = system.CreateObject<SpoRole>();
                role.Name = name;
                Add(system, role, new Grant(entity));
            }
            await system.CommitChangesAsync();
        }
        var identity = new SpoExternalIdentity
        {
            UserId = "u",
            TenantId = Tenant,
            AllowedCompanyIds = [Company, OtherCompany],
            CompanyRoles = new Dictionary<Guid, IReadOnlyCollection<string>> { [Company] = ["views"], [OtherCompany] = ["nothing"] },
        };
        foreach (var current in new[] { Company, OtherCompany })
        {
            using var user = spaces.CreateObjectSpace(new SpoObjectSpaceOptions { Context = security.CreateContext(identity).WithCompany(current).WithActiveCompanies([Company, OtherCompany]) });
            Assert.Equal("here", Docs(user));
        }
    }

    [ConformanceFact]
    public async Task AProtectedSourceFieldNeedsItsMemberGrantAndReadOnItsClass()
    {
        using (var world = await WorldAsync([new Grant(DocView), new Grant(Doc)]))
        {
            using var user = world.Open();
            Assert.Throws<SpoFieldNotGrantedException>(() => user.Query<VgDocView>().Select(v => new { v.Salary }).ToList());
            Assert.Throws<SpoFieldNotGrantedException>(() => user.Query<VgDocView>().Where(v => v.Salary > 0).Count());
        }
        using (var world = await WorldAsync([new Grant(DocView), new Grant(Doc, Salary: true) { Operations = SpoOperations.Write }]))
        {
            using var user = world.Open();
            Assert.Throws<SpoFieldNotGrantedException>(() => user.Query<VgDocView>().Select(v => new { v.Salary }).ToList());
        }
        using (var world = await WorldAsync([new Grant(DocView), new Grant(Doc, Salary: true)]))
        {
            using var user = world.Open();
            Assert.All(user.Query<VgDocView>().Select(v => new { v.Salary }).ToList(), v => Assert.Equal(100, v.Salary));
        }
    }

    // A declaration of the view: its rows are decided by it, so the sources need no grant.
    [ConformanceFact]
    public async Task AViewWithAViewFilterShowsItsRowsWithoutARightToItsSources()
    {
        using var world = await WorldAsync([new Grant(DocView)]);
        using var user = world.Open();
        Assert.Throws<SpoAccessDeniedException>(() => user.Query<VgDoc>().ToList());
        Assert.Throws<SpoAccessDeniedException>(() => user.Query<VgPerson>().ToList());
        Assert.Contains(user.Query<VgDocView>().Select(v => new { v.Title, v.PersonName }).ToList(), r => r is { Title: "granted", PersonName: "secret person" });
    }

    [ConformanceFact]
    public async Task CriteriaOfTheGrantNarrowADeclaredView()
    {
        using var world = await WorldAsync([new Grant(DocView, OnlyOne)]);
        using var user = world.Open();
        Assert.Equal("granted", Docs(user));
    }

    [ConformanceFact]
    public async Task WithoutADeclarationEveryRowOfEverySourceMustBeGranted()
    {
        using (var world = await WorldAsync([new Grant(PlainView), new Grant(Doc), new Grant(Person)]))
        {
            using var user = world.Open();
            Assert.Equal("granted,other row", Plain(user));
        }
        foreach (var missing in new[] { new[] { new Grant(PlainView) }, [new Grant(PlainView), new Grant(Doc)], [new Grant(PlainView), new Grant(Person)] })
        {
            using var world = await WorldAsync(missing);
            using var user = world.Open();
            Assert.Empty(user.Query<VgPlainView>().ToList());
            Assert.Equal(0, user.Query<VgPlainView>().Count());
        }
    }

    [ConformanceFact]
    public async Task ARowRuleOfASourceEmptiesAViewWithoutADeclarationWhateverTheCriteriaOfTheGrant()
    {
        const string anything = """{"field":"Title","op":"ne","value":"nothing"}""";
        foreach (var criteria in new[] { null, anything })
        {
            using var world = await WorldAsync([new Grant(PlainView, criteria), new Grant(Doc, OnlyOne), new Grant(Person)]);
            using var user = world.Open();
            Assert.Equal("granted", Titles(user.Query<VgDoc>().ToList().Select(d => d.Title)));
            Assert.Empty(user.Query<VgPlainView>().ToList());
        }
    }

    [ConformanceFact]
    public async Task CriteriaOfTheGrantOnlyNarrowAViewWhoseSourcesAreGranted()
    {
        using var world = await WorldAsync([new Grant(PlainView, OnlyOne), new Grant(Doc), new Grant(Person)]);
        using var user = world.Open();
        Assert.Equal("granted", Plain(user));
    }

    [ConformanceFact]
    public async Task AViewOverAViewAsksForTheClassesUnderneath()
    {
        using (var world = await WorldAsync([new Grant(OverView), new Grant(Doc), new Grant(Person)]))
        {
            using var user = world.Open();
            Assert.Equal("granted,other row", Titles(user.Query<VgOverView>().ToList().Select(v => v.Title)));
        }
        using (var world = await WorldAsync([new Grant(OverView), new Grant(PlainView)]))
        {
            using var user = world.Open();
            Assert.Empty(user.Query<VgOverView>().ToList());
        }
    }

    [ConformanceFact]
    public async Task AClassReadOnlyInTheConditionOfTheViewIsASourceToo()
    {
        using (var world = await WorldAsync([new Grant(FlagView), new Grant(Doc), new Grant(Line)]))
        {
            using var user = world.Open();
            Assert.Equal("granted,other row", Titles(user.Query<VgLineFlagView>().ToList().Select(v => v.Title)));
        }
        using (var world = await WorldAsync([new Grant(FlagView), new Grant(Doc)]))
        {
            using var user = world.Open();
            Assert.Empty(user.Query<VgLineFlagView>().ToList());
        }
    }

    [ConformanceFact]
    public async Task ASourceOfAHierarchyIsRestrictedByTheClassesAboveIt()
    {
        using (var world = await WorldAsync([new Grant(DogView), new Grant(Animal)]))
        {
            using var user = world.Open();
            Assert.Equal("rex", Assert.Single(user.Query<VgDogView>().ToList()).Name);
        }
        // A rule on the derived class alone does not show its rows, so it does not show them through a view either.
        using (var world = await WorldAsync([new Grant(DogView), new Grant(Dog)]))
        {
            using var user = world.Open();
            Assert.Empty(user.Query<VgDogView>().ToList());
        }
        using (var world = await WorldAsync([new Grant(DogView), new Grant(Animal, """{"field":"Name","op":"eq","value":"nobody"}"""), new Grant(Dog)]))
        {
            using var user = world.Open();
            Assert.Empty(user.Query<VgDogView>().ToList());
        }
    }

    // A grant on a base class covers the derived classes; a grant on a derived class alone does not let anybody read the base class, so no rule
    // of the security package restricts a derived class below a readable base.
    [ConformanceFact]
    public async Task AViewOverABaseClassNeedsTheGrantOnTheBaseClass()
    {
        using (var world = await WorldAsync([new Grant(AnimalView), new Grant(Animal)]))
        using (var user = world.Open())
            Assert.Equal("rex", Assert.Single(user.Query<VgAnimalView>().ToList()).Name);
        using (var world = await WorldAsync([new Grant(AnimalView), new Grant(Dog)]))
        using (var user = world.Open())
            Assert.Empty(user.Query<VgAnimalView>().ToList());
    }

    [ConformanceFact]
    public async Task AnUnrestrictedViewShowsEveryRowAndProtectedFieldWhenTheCodeGrantsIt()
    {
        using var world = await WorldAsync([], r => r.Add("open").AllowView<VgOpenView>());
        using var user = world.Open("open");
        var rows = user.Query<VgOpenView>().ToList();
        Assert.Equal("granted,other row", Titles(rows.Select(r => r.Title)));
        Assert.All(rows, r => Assert.Equal(100, r.Salary));
        Assert.True(await world.Security.CanAsync(world.Security.CreateContext(new SpoExternalIdentity { UserId = "u", Roles = ["open"], TenantId = Tenant, AllowedCompanyIds = [Company] })
            .WithCompany(Company), SpoOperations.Read, typeof(VgOpenView)));
    }

    [ConformanceFact]
    public async Task ARoleOfTheCodeGrantsAViewWithCriteria()
    {
        using var world = await WorldAsync([], r => r.Add("code").AllowView<VgDocView>(v => v.Amount == 1));
        using var user = world.Open("code");
        Assert.Equal("granted", Docs(user));
    }

    [ConformanceFact]
    public async Task AViewWithoutAGrantStaysClosedAndAnAdministratorReadsIt()
    {
        using var world = await WorldAsync([new Grant(Doc, Salary: true)]);
        using (var user = world.Open())
        {
            Assert.Throws<SpoAccessDeniedException>(() => user.Query<VgDocView>().ToList());
            Assert.Throws<SpoAccessDeniedException>(() => user.Query<VgOpenView>().ToList());
            Assert.Throws<SpoAccessDeniedException>(() => user.Query<VgPlainView>().Count());
        }
        using var admin = world.Open("admin");
        Assert.Equal(2, admin.Query<VgDocView>().Select(v => new { v.Title, v.Salary }).ToList().Count(v => v.Salary == 100));
        var context = world.Security.CreateContext(new SpoExternalIdentity { UserId = "u", Roles = ["admin"], TenantId = Tenant, AllowedCompanyIds = [Company] }).WithCompany(Company);
        Assert.True(await world.Security.CanAsync(context, SpoOperations.Read, typeof(VgPlainView)));
        Assert.False(await world.Security.CanAsync(context, SpoOperations.Write, typeof(VgPlainView)));
    }

    [ConformanceFact]
    public async Task ARemovedRightTakesEffect()
    {
        using var world = await WorldAsync([new Grant(PlainView), new Grant(Doc), new Grant(Person)]);
        using (var user = world.Open())
            Assert.Equal("granted,other row", Plain(user));
        await DeleteRuleAsync(world, Person);
        using (var user = world.Open())
            Assert.Empty(user.Query<VgPlainView>().ToList());
        await DeleteRuleAsync(world, PlainView);
        using (var user = world.Open())
            Assert.Throws<SpoAccessDeniedException>(() => user.Query<VgPlainView>().ToList());
    }

    private static async Task DeleteRuleAsync(World world, Guid entity)
    {
        using var system = world.System();
        system.Delete(system.Query<SpoAccessRule>().Where(r => r.EntityId == entity).ToList().Single());
        await system.CommitChangesAsync();
    }

    [ConformanceTheory]
    [InlineData("x' OR '1'='1")]
    [InlineData("x'; DROP TABLE \"vg_doc\"; --")]
    [InlineData("%")]
    public async Task ValuesOfStoredCriteriaStayValues(string value)
    {
        var criteria = System.Text.Json.JsonSerializer.Serialize(new { field = "Title", op = "eq", value });
        using var world = await WorldAsync([new Grant(DocView, criteria)]);
        using var user = world.Open();
        Assert.Empty(user.Query<VgDocView>().ToList());
        using var system = world.System();
        Assert.Equal(3, system.Query<VgDoc>().Count());
    }

    [ConformanceFact]
    public async Task ADataRuleOnAViewIsForReadingAndNeverForAnUnrestrictedOrUndeclaredExistingView()
    {
        using var world = await WorldAsync([new Grant(Doc)]);
        foreach (var grant in new[]
        {
            new Grant(DocView) { Operations = SpoOperations.Write },
            new Grant(DocView) { Operations = SpoOperations.Read | SpoOperations.Delete },
            new Grant(DocView, Salary: true),
            new Grant(OpenView),
        })
        {
            using var system = world.System();
            Add(system, system.Query<SpoRole>().ToList().Single(r => r.Name == "r"), grant);
            var error = await Assert.ThrowsAsync<SpoCommitRejectedException>(async () => await system.CommitChangesAsync());
            Assert.Contains(error.Rejections, e => e.Code == SpoSecurityException.RuleViewNotAllowed);
        }
        Assert.Empty(await world.Security.CheckRulesAsync(Tenant));
    }

    [ConformanceFact]
    public async Task AStoredRuleThatGivesMoreThanReadingAViewIsIgnoredAndReported()
    {
        var criteria = SpoFilter.FromLambda<VgDocView>(v => v.Amount > 0).ToJson();
        using var world = await WorldAsync([new Grant(Doc, Salary: true), new Grant(DocView) { Criteria = criteria }]);
        // Rows that a save refuses, written past the library: the view rule now asks for writing too, and the member grant names the view.
        var rules = Qualified(world.Database, "spo_access_rule");
        world.Database.Execute($"UPDATE {Qualified(world.Database, "spo_member_grant")} SET \"EntityId\" = (SELECT \"EntityId\" FROM {rules} WHERE \"Criteria\" IS NOT NULL)");
        world.Database.Execute($"UPDATE {rules} SET \"Operations\" = {(int)(SpoOperations.Read | SpoOperations.Write)} WHERE \"Criteria\" IS NOT NULL");
        var problems = await world.Security.CheckRulesAsync(Tenant);
        Assert.Equal(["spo_access_rule", "spo_member_grant"], problems.Select(p => p.Table).Order(StringComparer.Ordinal));
        Assert.All(problems, p => Assert.Equal(SpoRuleProblemKind.ViewRuleNotAllowed, p.Kind));
        using var user = world.Open("r");
        Assert.Throws<SpoAccessDeniedException>(() => user.Query<VgDocView>().ToList());
    }

    [ConformanceFact]
    public async Task AnExistingViewWithoutARuleOfItsOwnIsForAdministratorsOnly()
    {
        using var world = await WorldAsync([new Grant(Doc)]);
        world.Database.Execute($"CREATE VIEW {Qualified(world.Database, "vg_existing")} AS SELECT d.\"Id\" AS \"item_key\", d.\"Title\", d.\"TenantId\", d.\"CompanyId\" FROM {Qualified(world.Database, "vg_doc")} d");
        var definition = Define(null, existing: true);
        var provider = world.Database.CreateProvider();
        using var factory = (IDisposable)SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : world.Database.ConnectionString,
            o => o.AllowSystemObjectSpace = true));
        var spaces = (ISpoObjectSpaceFactory)factory;
        var security = SpoSecurity.Create(definition, spaces);
        using (var system = spaces.CreateSystemObjectSpace("test", SpoTenantScope.ForTenant(Tenant, [Company, OtherCompany])))
        {
            Add(system, system.Query<SpoRole>().ToList().Single(r => r.Name == "r"), new Grant(Existing));
            var error = await Assert.ThrowsAsync<SpoCommitRejectedException>(async () => await system.CommitChangesAsync());
            Assert.Contains(error.Rejections, e => e.Code == SpoSecurityException.RuleViewNotAllowed);
        }
        SpoObjectSpaceOptions Options(string role) => new()
        {
            Context = security.CreateContext(new SpoExternalIdentity { UserId = "u", Roles = [role], TenantId = Tenant, AllowedCompanyIds = [Company] }).WithCompany(Company),
        };
        using (var user = spaces.CreateObjectSpace(Options("r")))
            Assert.Throws<SpoAccessDeniedException>(() => user.Query<VgExistingView>().ToList());
        using var admin = spaces.CreateObjectSpace(Options("admin"));
        Assert.Equal("granted,other row", Titles(admin.Query<VgExistingView>().ToList().Select(v => v.Title)).Replace("deleted,", "", StringComparison.Ordinal));
    }

    [ConformanceFact]
    public async Task AStoredRuleOnAnUnrestrictedViewThatTheCodeDoesNotGrantIsIgnoredAndReported()
    {
        using var world = await WorldAsync([], r => r.Add("r").AllowView<VgOpenView>());
        // The same database under code that no longer grants the view: the seeded row is still there.
        var definition = Define(null);
        var security = SpoSecurity.Create(definition, world.Spaces);
        var problem = Assert.Single(await security.CheckRulesAsync(Tenant));
        Assert.Equal((SpoRuleProblemKind.ViewRuleNotAllowed, "r"), (problem.Kind, problem.RoleName));
    }

    [ConformanceFact]
    public async Task AStoredRuleForAViewTheModelDoesNotHaveIsAnUnknownClass()
    {
        using var world = await WorldAsync([new Grant(DocView)]);
        using (var system = world.System())
        {
            var rule = system.Query<SpoAccessRule>().Where(r => r.EntityId == DocView).ToList().Single();
            rule.EntityId = Guid.CreateVersion7();
            await system.CommitChangesAsync();
        }
        Assert.Equal(SpoRuleProblemKind.UnknownType, Assert.Single(await world.Security.CheckRulesAsync(Tenant)).Kind);
    }

    [ConformanceFact]
    public void TheCodeMayGrantOnlyWhatAViewAllows()
    {
        foreach (var roles in new Action<SpoSecurityRolesBuilder>[]
        {
            r => r.Add("a").AllowView<VgDoc>(),
            r => r.Add("a").AllowView<VgOpenView>(v => v.Salary > 0),
            r => r.Add("a").AllowView<VgExistingView>(),
        })
        {
            var definition = Define(roles, existing: true);
            var error = Assert.Throws<SpoSecurityException>(() => SpoSecurity.Create(definition));
            Assert.Equal(SpoSecurityException.RoleDefinitionInvalid, error.Code);
        }
    }
}
