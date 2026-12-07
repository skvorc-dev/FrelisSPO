using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Provider.SQLite;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

/// <summary>Named schemas where there are none (card P1.F20.5): SQLite refuses them, and a schema name is an identifier before anything else.</summary>
public sealed class SchemaNameSqliteTests
{
    [Fact]
    public void AModelWithSchemasIsRefusedAndTheMessageNamesTheClass()
    {
        var trace = new RecordingTrace();

        var error = Assert.Throws<SpoCapabilityMissingException>(() => new SpoModelBuilder().AddModule<SnModule>().UseTrace(trace).Build(new SqliteProvider()));

        Assert.Equal(SpoCapability.Schemas, error.Capability);
        Assert.Contains(nameof(SnSale), error.Message, StringComparison.Ordinal);
        Assert.Empty(trace.Entries);
    }

    [Fact]
    public void ASchemaOfTheModelIsRefusedToo()
    {
        var error = Assert.Throws<SpoCapabilityMissingException>(() => new SpoModelBuilder().AddModule<SnPlainModule>().UseSchema("app").Build(new SqliteProvider()));

        Assert.Equal("SPO1001", error.Code);
    }

    [Theory]
    [InlineData("x\"; DROP TABLE y;--")]
    [InlineData("x' OR '1'='1")]
    [InlineData("a.b")]
    [InlineData("a;b")]
    [InlineData("a/*b")]
    [InlineData("two words")]
    [InlineData("1st")]
    public void AHostileSchemaNameIsRefusedByTheIdentifierRules(string name)
    {
        var trace = new RecordingTrace();

        var error = Assert.Throws<SpoModelException>(() => new SpoModelBuilder().AddModule<SnPlainModule>().UseSchema(name).UseTrace(trace).Build(new SqliteProvider()));

        Assert.Equal("SPO1003", error.Code);
        Assert.Empty(trace.Entries);
    }

    // Card P1.F20.5: a migration's schema argument is checked like every other name, on a provider that has schemas.
    [Fact]
    public void AHostileSchemaArgumentOfAMigrationIsRefused()
    {
        var error = Assert.Throws<SpoModelException>(() => new SpoModelBuilder().AddModule<SnPlainModule>()
            .UseMigrations([new SpoMigrationRegistration("app", 2, "Hostile", new SnHostile())]).Build(new WithSchemas(new SqliteProvider())));

        Assert.Equal("SPO1003", error.Code);
    }

    private sealed class WithSchemas(ISpoProvider inner) : ISpoProvider
    {
        public string Name => inner.Name;

        public IReadOnlySet<SpoCapability> Capabilities { get; } = new HashSet<SpoCapability>(inner.Capabilities) { SpoCapability.Schemas };

        public int MaxIdentifierLength => inner.MaxIdentifierLength;

        public int MaxParameters => inner.MaxParameters;

        public ISpoConnection Open(string connectionString) => inner.Open(connectionString);
    }

    [Fact]
    public void AMigrationThatNamesASchemaIsRefusedAtActivation()
    {
        var error = Assert.Throws<SpoCapabilityMissingException>(() => new SpoModelBuilder().AddModule<SnPlainModule>()
            .UseMigrations([new SpoMigrationRegistration("app", 1, "Elsewhere", new SnElsewhere())]).Build(new SqliteProvider()));

        Assert.Equal(SpoCapability.Schemas, error.Capability);
    }
}

/// <summary>A migration that drops a table of a schema with a hostile name.</summary>
[SpoMigration("app", 2, "Hostile")]
public sealed class SnHostile : SpoMigration
{
    protected override void Up(SpoMigrationBuilder m) => m.DropTable("Other", "x\"; DROP TABLE y;--");
}

/// <summary>A migration that creates a table in a named schema.</summary>
[SpoMigration("app", 1, "Elsewhere")]
public sealed class SnElsewhere : SpoMigration
{
    protected override void Up(SpoMigrationBuilder m) =>
        m.CreateTable("Other", [new SpoMigrationColumn("Id", SpoStorageType.Int32, false)], ["Id"], schema: "sales");
}
