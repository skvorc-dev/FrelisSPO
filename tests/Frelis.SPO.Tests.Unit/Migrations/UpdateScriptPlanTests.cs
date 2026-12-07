using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Abstractions.Updates;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Schema;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Migrations;

/// <summary>What a model checks about update scripts when it is defined, and the shape of the run-record table (D-187, card P1.F9.7).</summary>
public sealed class UpdateScriptPlanTests
{
#pragma warning disable SPO0124 // A test double: the id is a constructor argument on purpose; the analyzer has its own tests.
    private sealed class Script(string id, int order = 1, SpoUpdatePhase phase = SpoUpdatePhase.AfterSchema) : ISpoUpdateScript
    {
        public string Id => id;

        public string Description => "test";

        public int Order => order;

        public SpoUpdatePhase Phase => phase;

        public void Run(SpoUpdateContext context)
        {
        }
    }

#pragma warning restore SPO0124

    private sealed class Seeder(string name, int version = 1) : ISpoSeeder
    {
        public string Name => name;

        public int Version => version;

        public void Run(SpoUpdateContext context)
        {
        }
    }

    private sealed class FirstModule : ISpoModule
    {
        public static readonly AsyncLocal<ISpoUpdateScript[]?> Scripts = new();
        public static readonly AsyncLocal<ISpoSeeder[]?> SeederList = new();

        public IEnumerable<EntityMetadata> Entities => [];

        public IEnumerable<ISpoUpdateScript> UpdateScripts => Scripts.Value ?? [];

        public IEnumerable<ISpoSeeder> Seeders => SeederList.Value ?? [];
    }

    private static SpoUpdateException Refused(ISpoUpdateScript[]? scripts = null, ISpoSeeder[]? seeders = null)
    {
        FirstModule.Scripts.Value = scripts;
        FirstModule.SeederList.Value = seeders;
        return Assert.Throws<SpoUpdateException>(() => new SpoModelBuilder().AddModule<FirstModule>().Define());
    }

    [Fact]
    public void AModuleWithoutScriptsOrSeedersHasAnEmptyPlan()
    {
        FirstModule.Scripts.Value = null;
        FirstModule.SeederList.Value = null;

        Assert.True(new SpoModelBuilder().AddModule<FirstModule>().Define().UpdatePlan.IsEmpty);
    }

    [Fact]
    public void ScriptsAreOrderedByPhaseThenOrderNotByDeclaration()
    {
        FirstModule.Scripts.Value = [new Script("c", 2), new Script("b", 1), new Script("a", 9, SpoUpdatePhase.BeforeSchema)];
        FirstModule.SeederList.Value = null;

        var module = Assert.Single(new SpoModelBuilder().AddModule<FirstModule>().Define().UpdatePlan.Modules);

        Assert.Equal(["a", "b", "c"], module.Scripts.Select(s => s.Id));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void AnEmptyIdIsRefusedAndNamesTheModule(string id)
    {
        var failure = Refused([new Script(id)]);

        Assert.Equal(SpoUpdateException.InvalidScriptCode, failure.Code);
        Assert.Contains(typeof(FirstModule).FullName!, failure.Message);
    }

    [Fact]
    public void AnIdOfOneHundredCharactersIsTheLongestAllowed()
    {
        FirstModule.Scripts.Value = [new Script(new string('x', 100))];
        FirstModule.SeederList.Value = null;
        _ = new SpoModelBuilder().AddModule<FirstModule>().Define();

        Assert.Equal(SpoUpdateException.InvalidScriptCode, Refused([new Script(new string('x', 101))]).Code);
    }

    [Fact]
    public void ADuplicateIdOrOrderOrSeederNameIsRefused()
    {
        Assert.Equal(SpoUpdateException.InvalidScriptCode, Refused([new Script("a", 1), new Script("a", 2)]).Code);
        Assert.Equal(SpoUpdateException.InvalidScriptCode, Refused([new Script("a", 1), new Script("b", 1)]).Code);
        Assert.Equal(SpoUpdateException.InvalidScriptCode, Refused(seeders: [new Seeder("s"), new Seeder("s")]).Code);
        // The same order in two phases is fine.
        FirstModule.Scripts.Value = [new Script("a", 1), new Script("b", 1, SpoUpdatePhase.BeforeSchema)];
        FirstModule.SeederList.Value = null;
        _ = new SpoModelBuilder().AddModule<FirstModule>().Define();
    }

    [Fact]
    public void ASeederWithNonPositiveVersionOrOverlongStampIdIsRefused()
    {
        Assert.Equal(SpoUpdateException.InvalidScriptCode, Refused(seeders: [new Seeder("s", 0)]).Code);
        Assert.Equal(SpoUpdateException.InvalidScriptCode, Refused(seeders: [new Seeder("s", -1)]).Code);
        Assert.Equal(SpoUpdateException.InvalidScriptCode, Refused(seeders: [new Seeder(new string('s', 92), 1)]).Code);
        Assert.Equal(SpoUpdateException.InvalidScriptCode, Refused([new Script("seeder:s@1")], [new Seeder("s", 1)]).Code);
    }

    [Fact]
    public void TheRunRecordTableHasEveryColumnOfTheCardAndTheTenantAndCompanyInItsKey()
    {
        var table = UpdateScriptTable.Table("app_", new SpoStorageFormats());

        Assert.Equal("app_spo_update_script", table.Name);
        Assert.Equal(UpdateScriptTable.Columns, table.Columns.Select(c => c.Name));
        Assert.Equal(["module", "script_id", "tenant_id", "company_id"], table.PrimaryKey);
        foreach (var column in new[] { "module", "script_id", "description", "phase", "script_order", "applied_at", "application_version", "duration_ms" })
            Assert.Contains(column, UpdateScriptTable.Columns);
    }
}
