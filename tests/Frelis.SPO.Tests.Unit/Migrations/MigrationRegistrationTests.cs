using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Migrations;

// These two are found by the source generator: the unit-test assembly's generated list is checked below.
[SpoMigration("app", 2026110501, "CreateWidget")]
public sealed class CreateWidgetMigration : SpoMigration
{
    protected override void Up(SpoMigrationBuilder m) =>
        m.CreateTable("widget", [new("id", SpoStorageType.Guid, false), new("label", SpoStorageType.String, true)], ["id"]);
}

[SpoMigration("app", 2026110502, "DropWidgetLabel", AllowDataLoss = true)]
public sealed class DropWidgetLabelMigration : SpoMigration
{
    protected override void Up(SpoMigrationBuilder m) => m.DropColumn("widget", "label");
}

public sealed class MigrationRegistrationTests
{
    private sealed class StubProvider(string name = "Stub", int maxIdentifierLength = 63) : ISpoProvider
    {
        public string Name => name;
        public ISpoConnection Open(string connectionString) => throw new NotSupportedException();
        public IReadOnlySet<SpoCapability> Capabilities { get; } = new HashSet<SpoCapability> { SpoCapability.AtomicSaveChanges };
        public int MaxIdentifierLength => maxIdentifierLength;
        public int MaxParameters => 32766;
    }

    // Two modules with their own streams (the module type's full name unless it overrides Stream).
    private sealed class CrmModule : ISpoModule
    {
        public IEnumerable<EntityMetadata> Entities => [];
        public string Stream => "crm";
    }

    private sealed class BillingModule : ISpoModule
    {
        public IEnumerable<EntityMetadata> Entities => [];
        public string Stream => "billing";
    }

    private sealed class UnnamedModule : ISpoModule
    {
        public IEnumerable<EntityMetadata> Entities => [];
    }

    private sealed class Ops(Action<SpoMigrationBuilder> up) : SpoMigration
    {
        protected override void Up(SpoMigrationBuilder m) => up(m);
    }

    private static SpoMigrationRegistration Reg(string stream, long version, Action<SpoMigrationBuilder>? up = null, string? after = null, bool allowDataLoss = false) =>
        new(stream, version, $"M{version}", new Ops(up ?? (m => m.DropIndex("t", "ix"))), after, allowDataLoss);

    private static SpoModel Build(ISpoProvider provider, params SpoMigrationRegistration[] registrations) =>
        new SpoModelBuilder().AddModule<CrmModule>().AddModule<BillingModule>().UseMigrations(registrations).Build(provider);

    private static SpoModelException Fails(params SpoMigrationRegistration[] registrations) =>
        Assert.Throws<SpoModelException>(() => Build(new StubProvider(), registrations));

    [Fact]
    public void RegisteredMigrationsAreOrderedByModuleOrderThenApplicationThenVersion()
    {
        var model = Build(new StubProvider(),
            Reg("app", 1), Reg("billing", 2), Reg("crm", 5), Reg("billing", 1), Reg("crm", 3));
        Assert.Equal(["crm:3", "crm:5", "billing:1", "billing:2", "app:1"], model.MigrationPlan.Migrations.Select(m => $"{m.Stream}:{m.Version}"));
    }

    [Fact]
    public void WithoutMigrationsThePlanIsEmptyAndTheModelStillBuilds()
    {
        Assert.Empty(Build(new StubProvider()).MigrationPlan.Migrations);
    }

    [Fact]
    public void AModuleWithoutAnExplicitStreamUsesItsTypeName()
    {
        var model = new SpoModelBuilder().AddModule<UnnamedModule>()
            .UseMigrations([Reg(typeof(UnnamedModule).FullName!, 1)]).Build(new StubProvider());
        Assert.Single(model.MigrationPlan.Migrations);
    }

    [Fact]
    public void MigrationsRegisteredInSeveralCallsAreCombined()
    {
        var model = new SpoModelBuilder().AddModule<CrmModule>()
            .UseMigrations([Reg("crm", 1)]).UseMigrations([Reg("crm", 2)]).Build(new StubProvider());
        Assert.Equal(2, model.MigrationPlan.Migrations.Count);
    }

    [Fact]
    public void TheGeneratedListOfAnAssemblyRegistersAndChecks()
    {
        var model = new SpoModelBuilder().UseMigrations(Frelis.SPO.Generated.Frelis_SPO_Tests_UnitMigrations.All).Build(new StubProvider());
        var plan = model.MigrationPlan.Migrations;
        Assert.Equal([2026110501L, 2026110502L], plan.Select(m => m.Version));
        Assert.Equal(["CreateWidget", "DropWidgetLabel"], plan.Select(m => m.Name));
        Assert.True(plan[1].AllowDataLoss);
        Assert.Equal(64, plan[0].Checksum.Length);
    }

    // ---- activation errors ----

    [Fact]
    public void TwoMigrationsWithTheSameVersionInOneStreamFailActivation()
    {
        var ex = Fails(Reg("crm", 1), Reg("crm", 1));
        Assert.Equal("SPO1044", ex.Code);
        Assert.Equal(SpoModelException.MigrationDuplicateVersion, ex.Code);
        Assert.Contains("'crm'", ex.Message);
        Assert.Contains("1", ex.Message);
    }

    [Fact]
    public void TheSameVersionInTwoStreamsIsNotADuplicate()
    {
        Build(new StubProvider(), Reg("crm", 1), Reg("billing", 1));
    }

    [Fact]
    public void AMigrationOfAnUnknownStreamFailsActivation()
    {
        var ex = Fails(Reg("sales", 1));
        Assert.Equal("SPO1045", ex.Code);
        Assert.Contains("'sales'", ex.Message);
        Assert.Contains("M1", ex.Message);
    }

    [Fact]
    public void ADependencyCycleFailsActivationAndNamesTheCycle()
    {
        // crm:2 waits for billing:1, and billing:1 waits for crm:2.
        var ex = Fails(Reg("crm", 2, after: "billing:1"), Reg("billing", 1, after: "crm:2"));
        Assert.Equal("SPO1046", ex.Code);
        Assert.Contains("crm:2", ex.Message);
        Assert.Contains("billing:1", ex.Message);
    }

    [Fact]
    public void ACycleThroughTheStreamOrderFailsActivation()
    {
        // crm:1 waits for crm:2, which the stream order puts after it: crm:2 -> crm:1 -> crm:2.
        var ex = Fails(Reg("crm", 1, after: "crm:2"), Reg("crm", 2));
        Assert.Equal("SPO1046", ex.Code);
    }

    [Fact]
    public void AMigrationCannotDependOnItself()
    {
        Assert.Equal("SPO1046", Fails(Reg("crm", 1, after: "crm:1")).Code);
    }

    [Fact]
    public void ADependencyOnAMigrationThatIsNotRegisteredFailsActivation()
    {
        var ex = Fails(Reg("billing", 1, after: "crm:7"));
        Assert.Equal("SPO1047", ex.Code);
        Assert.Contains("crm:7", ex.Message);
        Assert.Contains("billing:1", ex.Message);
    }

    [Fact]
    public void ADependencyOnAStreamThatComesLaterFailsActivation()
    {
        // crm is registered before billing, so crm:1 would run before billing:1: the order is checked, never assumed.
        var ex = Fails(Reg("crm", 1, after: "billing:1"), Reg("billing", 1));
        Assert.Equal("SPO1049", ex.Code);
        Assert.Contains("crm:1", ex.Message);
        Assert.Contains("billing:1", ex.Message);
    }

    [Fact]
    public void ADependencyOnAnEarlierStreamIsAccepted()
    {
        var model = Build(new StubProvider(), Reg("billing", 2, after: "crm:1"), Reg("crm", 1), Reg("app", 1, after: "billing:2"));
        Assert.Equal(3, model.MigrationPlan.Migrations.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DroppingWithoutAllowDataLossFailsActivationButAllowDataLossLiftsIt(bool allow)
    {
        var drop = Reg("crm", 1, m => m.DropTable("widget"), allowDataLoss: allow);
        if (allow)
        {
            Build(new StubProvider(), drop);
            return;
        }
        var ex = Fails(drop);
        Assert.Equal("SPO1048", ex.Code);
        Assert.Contains("crm:1", ex.Message);
        Assert.Contains("AllowDataLoss", ex.Message);
    }

    [Fact]
    public void DroppingAColumnNeedsAllowDataLossToo()
    {
        Assert.Equal("SPO1048", Fails(Reg("crm", 1, m => m.DropColumn("widget", "label"))).Code);
    }

    [Fact]
    public void AdditiveOperationsNeedNoAllowDataLoss()
    {
        Build(new StubProvider(), Reg("crm", 1, m => m
            .RenameTable("a", "b").RenameColumn("b", "x", "y").DropIndex("b", "ix")
            .CreateIndex("b", "ix2", ["y"]).CreateUniqueIndex("b", "ix3", ["y"])
            .AddColumn("b", new SpoMigrationColumn("z", SpoStorageType.Int32, false) { DefaultValue = 0 })));
    }

    [Theory]
    [InlineData("1bad")]
    [InlineData("has space")]
    [InlineData("semi;colon")]
    [InlineData("quote\"")]
    public void InvalidNamesInOperationsFailActivationBeforeAnythingRuns(string name)
    {
        Assert.Equal("SPO1003", Fails(Reg("crm", 1, m => m.RenameColumn("t", "c", name))).Code);
        Assert.Equal("SPO1003", Fails(Reg("crm", 1, m => m.RenameTable("t", name))).Code);
        Assert.Equal("SPO1003", Fails(Reg("crm", 1, m => m.AddColumn("t", new SpoMigrationColumn(name, SpoStorageType.Int32, true)))).Code);
        Assert.Equal("SPO1003", Fails(Reg("crm", 1, m => m.CreateIndex("t", name, ["c"]))).Code);
        Assert.Equal("SPO1003", Fails(Reg("crm", 1, m => m.CreateTable("t", [new(name, SpoStorageType.Guid, false)], [name]))).Code);
    }

    [Fact]
    public void NamesAreCheckedAgainstTheProvidersLengthLimitIncludingTheTablePrefix()
    {
        var migrations = new[] { Reg("crm", 1, m => m.DropIndex("fifteen_chars_x", "ix")) };
        new SpoModelBuilder().AddModule<CrmModule>().UseMigrations(migrations).Build(new StubProvider(maxIdentifierLength: 16));
        var ex = Assert.Throws<SpoModelException>(() => new SpoModelBuilder().AddModule<CrmModule>().UseTablePrefix("ab_")
            .UseMigrations(migrations).Build(new StubProvider(maxIdentifierLength: 16)));
        Assert.Equal("SPO1003", ex.Code);
    }

    [Fact]
    public void ErrorMessagesNameMigrationsButNeverSqlOrValues()
    {
        var ex = Fails(Reg("crm", 1, m => m.Sql("Stub", "DELETE FROM secret_table", new Dictionary<string, object?> { ["p"] = "s3cret" }).DropTable("t")));
        Assert.DoesNotContain("secret", ex.Message);
        Assert.DoesNotContain("DELETE", ex.Message);
    }

    [Theory]
    [InlineData("de", "Der Strom")]
    [InlineData("hr", "Tok 'crm'")]
    [InlineData("es", "El flujo")]
    public void ActivationMessagesAreTranslated(string culture, string expected)
    {
        var previous = System.Globalization.CultureInfo.CurrentUICulture;
        try
        {
            System.Globalization.CultureInfo.CurrentUICulture = new System.Globalization.CultureInfo(culture);
            Assert.Contains(expected, Fails(Reg("crm", 1), Reg("crm", 1)).Message);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentUICulture = previous;
        }
    }

    // ---- checksum ----

    private static string Checksum(Action<SpoMigrationBuilder> up, ISpoProvider? provider = null) =>
        Build(provider ?? new StubProvider(), Reg("crm", 1, up, allowDataLoss: true)).MigrationPlan.Migrations.Single().Checksum;

    private static readonly Action<SpoMigrationBuilder> Sample = m => m
        .CreateTable("invoice", [new("id", SpoStorageType.Guid, false), new("total", SpoStorageType.Decimal, false) { Precision = 18, Scale = 2 }], ["id"])
        .AddColumn("invoice", new SpoMigrationColumn("due", SpoStorageType.DateTime, true))
        .Sql("SQLite", "UPDATE invoice SET due = issued", new Dictionary<string, object?> { ["a"] = 1, ["b"] = "x" })
        .Sql("PostgreSQL", "UPDATE invoice SET due = issued", null);

    [Fact]
    public void TheChecksumIsTheSameOnEveryProvider()
    {
        var sqlite = Checksum(Sample, new StubProvider("SQLite", 128));
        var postgres = Checksum(Sample, new StubProvider("PostgreSQL", 63));
        Assert.Equal(sqlite, postgres);
        Assert.Matches("^[0-9a-f]{64}$", sqlite);
    }

    [Fact]
    public void TheConditionOfAnIndexIsPartOfTheChecksum()
    {
        var plain = Checksum(m => m.CreateUniqueIndex("t", "ux_t_n", ["n"]));
        var live = Checksum(m => m.CreateUniqueIndex("t", "ux_t_n", ["n"], SchemaIndexCondition.Equal("gone", false)));

        Assert.Equal(live, Checksum(m => m.CreateUniqueIndex("t", "ux_t_n", ["n"], SchemaIndexCondition.Equal("gone", false))));
        Assert.NotEqual(plain, live);
        Assert.NotEqual(live, Checksum(m => m.CreateUniqueIndex("t", "ux_t_n", ["n"], SchemaIndexCondition.Equal("gone", true))));
        Assert.NotEqual(live, Checksum(m => m.CreateUniqueIndex("t", "ux_t_n", ["n"], SchemaIndexCondition.Equal("gone", 0))));
        Assert.NotEqual(live, Checksum(m => m.CreateUniqueIndex("t", "ux_t_n", ["n"], SchemaIndexCondition.Equal("other", false))));
        Assert.NotEqual(Checksum(m => m.CreateIndex("t", "i", ["n"], SchemaIndexCondition.NotEqual("n", 0))), Checksum(m => m.CreateIndex("t", "i", ["n"], SchemaIndexCondition.Equal("n", 0))));
        // A condition column is checked like every other name when migrations are registered.
        Assert.Equal("SPO1003", Fails(Reg("crm", 1, m => m.CreateIndex("t", "ix", ["c"], SchemaIndexCondition.NotNull("c\"; DROP TABLE t; --")))).Code);
    }

    [Fact]
    public void ADeclaredLengthIsPartOfTheChecksumAndNarrowingNeedsAllowDataLoss()
    {
        static SpoMigrationColumn Text(int? length) => new("n", SpoStorageType.String, true) { MaxLength = length };
        var plain = Checksum(m => m.AddColumn("t", Text(null)));

        Assert.NotEqual(plain, Checksum(m => m.AddColumn("t", Text(40))));
        Assert.NotEqual(Checksum(m => m.AddColumn("t", Text(40))), Checksum(m => m.AddColumn("t", Text(41))));
        Assert.NotEqual(Checksum(m => m.ChangeMaxLength("t", Text(40), 20)), Checksum(m => m.ChangeMaxLength("t", Text(40), 30)));
        Assert.NotEqual(Checksum(m => m.ChangeMaxLength("t", Text(40), 20)), Checksum(m => m.ChangeMaxLength("t", Text(40), null)));

        // SPO1048: a shorter length can lose data, a longer one cannot.
        Assert.Equal("SPO1048", Fails(Reg("crm", 1, m => m.ChangeMaxLength("t", Text(10), 20))).Code);
        Build(new StubProvider(), Reg("crm", 1, m => m.ChangeMaxLength("t", Text(30), 20)));
        Build(new StubProvider(), Reg("crm", 1, m => m.ChangeMaxLength("t", Text(10), 20), allowDataLoss: true));
    }

    [Fact]
    public void TheChecksumIsStableAcrossRunsAndIgnoresParameterOrder()
    {
        Assert.Equal(Checksum(Sample), Checksum(Sample));
        var ab = Checksum(m => m.Sql("p", "x", new Dictionary<string, object?> { ["a"] = 1, ["b"] = 2 }));
        var ba = Checksum(m => m.Sql("p", "x", new Dictionary<string, object?> { ["b"] = 2, ["a"] = 1 }));
        Assert.Equal(ab, ba);
    }

    [Fact]
    public void TheChecksumIgnoresStreamVersionAndName()
    {
        var one = Build(new StubProvider(), Reg("crm", 1, Sample)).MigrationPlan.Migrations.Single().Checksum;
        var other = Build(new StubProvider(), Reg("billing", 99, Sample)).MigrationPlan.Migrations.Single().Checksum;
        Assert.Equal(one, other);
    }

    public static TheoryData<string, Action<SpoMigrationBuilder>> Variants() => new()
    {
        { "other table", m => m.DropIndex("u", "ix") },
        { "other index", m => m.DropIndex("t", "iy") },
        { "other kind", m => m.RenameTable("t", "ix") },
        { "rename column", m => m.RenameColumn("t", "ix", "z") },
        { "unique index", m => m.CreateUniqueIndex("t", "ix", ["a"]) },
        { "index", m => m.CreateIndex("t", "ix", ["a"]) },
        { "index column", m => m.CreateIndex("t", "ix", ["b"]) },
        { "index columns", m => m.CreateIndex("t", "ix", ["a", "b"]) },
        { "index columns reversed", m => m.CreateIndex("t", "ix", ["b", "a"]) },
        { "sql", m => m.Sql("p", "select 1") },
        { "sql text", m => m.Sql("p", "select 2") },
        { "sql provider", m => m.Sql("q", "select 1") },
        { "sql parameter", m => m.Sql("p", "select 1", new Dictionary<string, object?> { ["a"] = 1 }) },
        { "sql parameter value", m => m.Sql("p", "select 1", new Dictionary<string, object?> { ["a"] = 2 }) },
        { "sql parameter type", m => m.Sql("p", "select 1", new Dictionary<string, object?> { ["a"] = 1L }) },
        { "sql parameter text", m => m.Sql("p", "select 1", new Dictionary<string, object?> { ["a"] = "1" }) },
        { "column nullable", m => m.AddColumn("t", new SpoMigrationColumn("c", SpoStorageType.Int32, true)) },
        { "column type", m => m.AddColumn("t", new SpoMigrationColumn("c", SpoStorageType.Int64, true)) },
        { "column format", m => m.AddColumn("t", new SpoMigrationColumn("c", SpoStorageType.Int32, true) { Format = "f" }) },
        { "column precision", m => m.AddColumn("t", new SpoMigrationColumn("c", SpoStorageType.Int32, true) { Precision = 5 }) },
        { "column scale", m => m.AddColumn("t", new SpoMigrationColumn("c", SpoStorageType.Int32, true) { Scale = 5 }) },
        { "column default", m => m.AddColumn("t", new SpoMigrationColumn("c", SpoStorageType.Int32, true) { DefaultValue = 7 }) },
        { "column default type", m => m.AddColumn("t", new SpoMigrationColumn("c", SpoStorageType.Int32, true) { DefaultValue = 7L }) },
        { "two operations", m => m.DropIndex("t", "ix").DropIndex("t", "ix") },
        { "table key", m => m.CreateTable("t", [new("a", SpoStorageType.Int32, false), new("b", SpoStorageType.Int32, false)], ["a"]) },
        { "table other key", m => m.CreateTable("t", [new("a", SpoStorageType.Int32, false), new("b", SpoStorageType.Int32, false)], ["b"]) },
        { "table unique", m => m.CreateTable("t", [new("a", SpoStorageType.Int32, false), new("b", SpoStorageType.Int32, false)], ["a"], uniqueKeys: [["b"]]) },
        { "table foreign key", m => m.CreateTable("t", [new("a", SpoStorageType.Int32, false), new("b", SpoStorageType.Int32, false)], ["a"], [new(["b"], "u", ["id"])]) },
        { "table foreign table", m => m.CreateTable("t", [new("a", SpoStorageType.Int32, false), new("b", SpoStorageType.Int32, false)], ["a"], [new(["b"], "v", ["id"])]) },
        { "table foreign column", m => m.CreateTable("t", [new("a", SpoStorageType.Int32, false), new("b", SpoStorageType.Int32, false)], ["a"], [new(["b"], "u", ["id2"])]) },
    };

    [Fact]
    public void EveryListedAttributeOfAnOperationChangesTheChecksum()
    {
        var baseline = Checksum(m => m.DropIndex("t", "ix"));
        var seen = new HashSet<string> { baseline };
        foreach (var data in Variants())
        {
            var checksum = Checksum((Action<SpoMigrationBuilder>)data[1]);
            Assert.True(seen.Add(checksum), $"'{data[0]}' has the same checksum as an earlier variant");
        }
    }

    [Fact]
    public void ARawSqlTextWithANewlineCannotImitateAnotherOperation()
    {
        var one = Checksum(m => m.Sql("p", "a\nop DropTable\ntable \"x\""));
        var two = Checksum(m => m.Sql("p", "a").DropTable("x"));
        Assert.NotEqual(one, two);
    }

    [Fact]
    public void TheEditOfAnApplicedMigrationIsDetectedByItsChecksum()
    {
        Assert.NotEqual(Checksum(m => m.Sql("p", "UPDATE t SET a = 1")), Checksum(m => m.Sql("p", "UPDATE t SET a = 2")));
    }
}
