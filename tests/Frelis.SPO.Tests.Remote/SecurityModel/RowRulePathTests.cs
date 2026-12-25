using Frelis.SPO.Abstractions.Entities;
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

[SpoEntity("7d1e4a10-5b2c-4d31-9e6f-1a2b3c4d5011")]
public sealed partial class RrpGroup : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(20)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoAssociation("RrpRow-Group")] public partial SpoCollection<RrpRow> Rows { get; }
}

[SpoEntity("7d1e4a10-5b2c-4d31-9e6f-1a2b3c4d5012")]
public sealed partial class RrpRow : SPOBaseObject
{
    [SpoField(1)] public int Amount { get => field; set => SetPropertyValue(nameof(Amount), ref field, value); }
    [SpoField(2), SpoAssociation("RrpRow-Group")] public partial RrpGroup? Group { get; set; }
}

/// <summary>A global filter that reads through a reference.</summary>
[SpoEntity("7d1e4a10-5b2c-4d31-9e6f-1a2b3c4d5013")]
public sealed partial class RrpFiltered : SPOBaseObject
{
    [SpoField(1), SpoAssociation("RrpFiltered-Group")] public partial RrpGroup? Group { get; set; }

    [SpoGlobalFilter("north")]
    public static SpoFilter North { get; } = SpoFilter.FromLambda<RrpFiltered>(x => x.Group!.Name == "north");
}

public sealed class RowRulePathModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [RrpGroup.SpoMetadata, RrpRow.SpoMetadata];
}

public sealed class RowRulePathFilteredModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [RrpGroup.SpoMetadata, RrpFiltered.SpoMetadata];
}

/// <summary>A row rule or filter may use only fields of its own class: one that reads through a reference is refused with SPO1649.</summary>
public abstract class RowRulePathTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private const string PathCriteria = """{"field":"Group.Name","op":"eq","value":"north"}""";

    private readonly ProviderFixture fixture = fixture;

    private sealed class PathFilter : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) =>
            type.Id == RrpRow.SpoMetadata.Id ? SpoFilter.FromLambda<RrpRow>(x => x.Group!.Name == "north") : null;
    }

    private sealed class CollectionPathFilter : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) =>
            type.Id == RrpGroup.SpoMetadata.Id ? SpoFilter.FromLambda<RrpGroup>(g => g.Rows.Any(r => r.Group!.Name == "north")) : null;
    }

    private sealed class Env(ProviderDatabase database, SpoModelDefinition definition, ISpoObjectSpaceFactory factory) : IDisposable
    {
        public SpoModelDefinition Definition => definition;

        public ISpoObjectSpaceFactory Factory => factory;

        public ISpoObjectSpace System() => factory.CreateSystemObjectSpace("test");

        public void Dispose()
        {
            ((IDisposable)factory).Dispose();
            database.Dispose();
        }
    }

    private Env Build(Action<SpoSecurityOptions>? security = null, ISpoQueryFilter? filter = null)
    {
        var builder = new SpoModelBuilder().AddModule<RowRulePathModule>();
        if (security is not null)
            builder.UseSecurity(security);
        var definition = builder.Define();
        var database = fixture.CreateDatabase();
        var provider = database.CreateProvider();
        var factory = SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : database.ConnectionString, o =>
        {
            o.AllowSystemObjectSpace = true;
            if (filter is not null)
                o.UseQueryFilter(filter);
        }));
        return new Env(database, definition, factory);
    }

    private static SpoAccessRule Rule(ISpoObjectSpace space, SpoRole role, string? criteria)
    {
        var rule = space.CreateObject<SpoAccessRule>();
        (rule.Role, rule.EntityId, rule.Operations, rule.Criteria) = (role, RrpRow.SpoMetadata.Id.Value, (int)SpoOperations.Read, criteria);
        return rule;
    }

    private static SpoRole Role(ISpoObjectSpace space, string name)
    {
        var role = space.CreateObject<SpoRole>();
        role.Name = name;
        return role;
    }

    private static void AssertNamed(string message, params string[] names) => Assert.All(names, name => Assert.Contains(name, message, StringComparison.Ordinal));

    [ConformanceFact]
    public async Task ADataRuleThroughAReferenceIsNotSaved()
    {
        using var env = Build(o => o.ExternalIdentity());
        SpoSecurity.Create(env.Definition, env.Factory);
        using var space = env.System();
        Rule(space, Role(space, "North"), PathCriteria);

        var rejected = await Assert.ThrowsAsync<SpoCommitRejectedException>(async () => await space.CommitChangesAsync());

        var failure = Assert.Single(rejected.Rejections);
        Assert.Equal(SpoSecurityException.RuleReferencePath, failure.Code);
        AssertNamed(failure.Message, nameof(RrpRow), "Group.Name");
        space.Rollback();
        Assert.Empty(space.Query<SpoAccessRule>().ToList());
    }

    [ConformanceFact]
    public async Task AStoredRuleThroughAReferenceKeepsTheClassClosedAndSaysWhy()
    {
        using var env = Build(o => o.ExternalIdentity());
        var security = SpoSecurity.Create(env.Definition, env.Factory);
        using (var space = env.System())
        {
            space.CreateObject<RrpRow>().Amount = 1;
            Rule(space, Role(space, "North"), """{"field":"Amount","op":"eq","value":1}""");
            await space.CommitChangesAsync();
            // As a version that still saved such a rule left it.
            space.ExecuteSql($"UPDATE {SpoSql.Table<SpoAccessRule>()} SET {SpoSql.Identifier("Criteria")} = {PathCriteria}",
                new SpoSqlWriteOptions { Tables = [typeof(SpoAccessRule)], AcceptUnfiltered = true, Reason = "a rule of an older version" });
        }
        var context = security.CreateContext(new SpoExternalIdentity { UserId = "u", Roles = ["North"] });
        using var user = env.Factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = context });

        var refused = Assert.Throws<SpoSecurityException>(() => user.Query<RrpRow>().ToList());

        Assert.Equal(SpoSecurityException.RuleReferencePath, refused.Code);
        AssertNamed(refused.Message, "North", nameof(RrpRow), "Group.Name");
        var problem = Assert.Single(await security.CheckRulesAsync(null));
        Assert.Equal((SpoRuleProblemKind.CriteriaReferencePath, "North"), (problem.Kind, problem.RoleName));
    }

    [ConformanceFact]
    public async Task ARuleForEveryRowBesideItStillReads()
    {
        using var env = Build(o => o.ExternalIdentity());
        var security = SpoSecurity.Create(env.Definition, env.Factory);
        using (var space = env.System())
        {
            space.CreateObject<RrpRow>().Amount = 1;
            Rule(space, Role(space, "All"), null);
            Rule(space, Role(space, "North"), """{"field":"Amount","op":"eq","value":1}""");
            await space.CommitChangesAsync();
            space.ExecuteSql($"UPDATE {SpoSql.Table<SpoAccessRule>()} SET {SpoSql.Identifier("Criteria")} = {PathCriteria} WHERE {SpoSql.Identifier("Criteria")} IS NOT NULL",
                new SpoSqlWriteOptions { Tables = [typeof(SpoAccessRule)], AcceptUnfiltered = true, Reason = "a rule of an older version" });
        }
        var context = security.CreateContext(new SpoExternalIdentity { UserId = "u", Roles = ["All", "North"] });
        using var user = env.Factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = context });

        Assert.Single(user.Query<RrpRow>().ToList());
    }

    [ConformanceFact]
    public void ARuleInCodeThroughAReferenceIsRefused()
    {
        using var env = Build(o => o.ExternalIdentity().Roles(r => r.Add("North").Allow<RrpRow>(SpoOperations.Read, x => x.Group!.Name == "north")));

        var refused = Assert.Throws<SpoSecurityException>(() => SpoSecurity.Create(env.Definition, env.Factory));

        Assert.Equal(SpoSecurityException.RuleReferencePath, refused.Code);
        AssertNamed(refused.Message, "North", nameof(RrpRow), "Group.Name");
    }

    /// <summary>A condition on a collection may use the child's own fields; a reference of the child is a path like any other.</summary>
    [ConformanceFact]
    public async Task AReferenceInsideACollectionConditionIsRefusedAndAFieldOfTheChildIsNot()
    {
        using var env = Build(o => o.ExternalIdentity());
        SpoSecurity.Create(env.Definition, env.Factory);
        using var space = env.System();
        var rule = Rule(space, Role(space, "North"), SpoFilter.FromLambda<RrpGroup>(g => g.Rows.Any(r => r.Amount == 1)).ToJson());
        rule.EntityId = RrpGroup.SpoMetadata.Id.Value;
        await space.CommitChangesAsync();
        rule.Criteria = """{"collection":"Rows","quantifier":"any","filter":{"field":"Group.Name","op":"eq","value":"north"}}""";

        var rejected = await Assert.ThrowsAsync<SpoCommitRejectedException>(async () => await space.CommitChangesAsync());

        var failure = Assert.Single(rejected.Rejections);
        Assert.Equal(SpoSecurityException.RuleReferencePath, failure.Code);
        AssertNamed(failure.Message, nameof(RrpGroup), "Rows.Group.Name");
    }

    [ConformanceFact]
    public void AQueryFilterThroughAReferenceInsideACollectionConditionHasTheSameCode()
    {
        using var env = Build(filter: new CollectionPathFilter());
        using var space = env.Factory.CreateObjectSpace(new SpoObjectSpaceOptions());

        var refused = Assert.Throws<SpoModelException>(() => space.Query<RrpGroup>().ToList());

        Assert.Equal(SpoModelException.RowFilterPath, refused.Code);
        AssertNamed(refused.Message, nameof(RrpRow), "Group.Name");
    }

    [ConformanceFact]
    public void AQueryFilterThroughAReferenceRefusesTheReadWithTheSameCode()
    {
        using var env = Build(filter: new PathFilter());
        using var space = env.Factory.CreateObjectSpace(new SpoObjectSpaceOptions());

        var refused = Assert.Throws<SpoModelException>(() => space.Query<RrpRow>().ToList());

        Assert.Equal(SpoModelException.RowFilterPath, refused.Code);
        AssertNamed(refused.Message, nameof(RrpRow), "Group.Name");
    }

    [ConformanceFact]
    public void AGlobalFilterThroughAReferenceIsRefusedAtActivation()
    {
        var definition = new SpoModelBuilder().AddModule<RowRulePathFilteredModule>().Define();
        using var database = fixture.CreateDatabase();
        var provider = database.CreateProvider();

        var refused = Assert.ThrowsAny<SpoModelException>(() =>
        {
            using var factory = (IDisposable)SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : database.ConnectionString));
            using var space = ((ISpoObjectSpaceFactory)factory).CreateObjectSpace();
            _ = space.Query<RrpFiltered>().ToList();
        });

        Assert.Equal(SpoModelException.RowFilterPath, refused.Code);
        AssertNamed(refused.Message, nameof(RrpFiltered), "Group.Name");
    }
}
