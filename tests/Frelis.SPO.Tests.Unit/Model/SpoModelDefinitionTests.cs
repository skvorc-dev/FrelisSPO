using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Model;

// A customer with orders (a reference and its collection) across two modules, a product alone, and a tag in a many-to-many
// association with the product, in a module of its own.

[SpoEntity("4f1d7a20-3b2c-4d5e-8f60-71829304a501")]
public partial class DfCustomer : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = null!;

    [SpoAssociation("DfOrder-Customer")] public partial SpoCollection<DfOrder> Orders { get; }
}

[SpoEntity("4f1d7a20-3b2c-4d5e-8f60-71829304a502")]
public partial class DfOrder : SPOBaseObject
{
    [SpoField(1), SpoAssociation("DfOrder-Customer")] public partial DfCustomer? Customer { get; set; }

    [SpoKeyOf(nameof(Customer))] public partial Guid? CustomerId { get; }
}

[SpoEntity("4f1d7a20-3b2c-4d5e-8f60-71829304a503")]
public partial class DfProduct : SPOBaseObject
{
    [SpoField(1)] public string Code { get => field; set => SetPropertyValue(nameof(Code), ref field, value); } = null!;

    [SpoAssociation("DfProduct-Tags")] public partial SpoCollection<DfTag> Tags { get; }
}

[SpoEntity("4f1d7a20-3b2c-4d5e-8f60-71829304a504")]
public partial class DfTag : SPOBaseObject
{
    [SpoField(1)] public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = null!;

    [SpoAssociation("DfProduct-Tags")] public partial SpoCollection<DfProduct> Products { get; }
}

[SpoEntity("4f1d7a20-3b2c-4d5e-8f60-71829304a505")]
public partial class DfNote : SPOBaseObject
{
    [SpoField(1)] public string Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); } = null!;
}

public sealed class DfCustomerModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [DfCustomer.SpoMetadata];
}

public sealed class DfOrderModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [DfOrder.SpoMetadata];
}

public sealed class DfProductModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [DfProduct.SpoMetadata];
}

public sealed class DfTagModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [DfTag.SpoMetadata];
}

public sealed class DfNoteModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [DfNote.SpoMetadata];
}

public sealed class SpoModelDefinitionTests
{
    // A capability stub, not a database mock: Core only reads the declared limits and capabilities.
    private sealed class StubProvider(int maxIdentifierLength = 63) : ISpoProvider
    {
        public string Name => "Stub";
        public ISpoConnection Open(string connectionString) => throw new NotSupportedException();
        public IReadOnlySet<SpoCapability> Capabilities { get; } = new HashSet<SpoCapability> { SpoCapability.AtomicSaveChanges };
        public int MaxIdentifierLength => maxIdentifierLength;
        public int MaxParameters => 32766;
    }

    private sealed class Ops : SpoMigration
    {
        protected override void Up(SpoMigrationBuilder m) => m.CreateTable("df_extra", [new("id", SpoStorageType.Guid, false)], ["id"]);
    }

    private static string StreamOf<TModule>() where TModule : ISpoModule, new() => ((ISpoModule)new TModule()).Stream;

    private static SpoModelBuilder Full() => new SpoModelBuilder()
        .AddModule<DfCustomerModule>().AddModule<DfOrderModule>().AddModule<DfProductModule>().AddModule<DfTagModule>().AddModule<DfNoteModule>()
        .UseNamingConvention(SpoNamingConvention.SnakeCase)
        .UseTablePrefix("df_")
        .UseMigrations([
            new SpoMigrationRegistration(StreamOf<DfNoteModule>(), 1, "NoteExtra", new Ops()),
            new SpoMigrationRegistration(StreamOf<DfProductModule>(), 1, "ProductExtra", new Ops()),
            new SpoMigrationRegistration("app", 1, "AppExtra", new Ops()),
        ]);

    // No many-to-many across modules (SPO1109 when bound): the definition binds to a provider.
    private static SpoModelBuilder Bindable() => new SpoModelBuilder()
        .AddModule<DfCustomerModule>().AddModule<DfOrderModule>().AddModule<DfNoteModule>()
        .UseNamingConvention(SpoNamingConvention.SnakeCase)
        .UseTablePrefix("df_")
        .UseMigrations([
            new SpoMigrationRegistration(StreamOf<DfNoteModule>(), 1, "NoteExtra", new Ops()),
            new SpoMigrationRegistration("app", 1, "AppExtra", new Ops()),
        ]);

    // Notes only: no association, so it can stand alone. Used where a test needs a definition that binds.
    private static SpoModelBuilder Notes() => new SpoModelBuilder().AddModule<DfNoteModule>();

    [Fact]
    public void DefiningTwiceGivesEqualDefinitions()
    {
        var builder = Full();

        var first = builder.Define();
        var second = builder.Define();

        Assert.NotSame(first, second);
        Assert.Equal(first, second);
        Assert.Equal(first.GetHashCode(), second.GetHashCode());
        Assert.Equal(Full().Define(), first);
    }

    [Fact]
    public void ADifferentOptionGivesADifferentDefinition()
    {
        Assert.NotEqual(Full().Define(), Full().UseSoftDelete(false).Define());
        Assert.NotEqual(Full().Define(), Full().UseTablePrefix("other_").Define());
        Assert.NotEqual(Full().Define(), Full().UseExplicitLoading().Define());
        Assert.NotEqual(Full().Define(), Full().UseBaseObject(o => o.Column(SpoBaseColumn.CreatedAt, "made_at")).Define());
        Assert.NotEqual(Notes().Define(), Full().Define());
    }

    [Fact]
    public void ALaterChangeToTheBuilderDoesNotReachADefinition()
    {
        var builder = Full();
        var before = builder.Define();

        builder.UseSoftDelete(false).UseBaseObject(o => o.Column(SpoBaseColumn.CreatedAt, "made_at")).AddModule<DfNoteModule>();

        Assert.Equal(Full().Define(), before);
        Assert.NotEqual(builder.Define(), before);
    }

    [Fact]
    public void DefineNeedsNoProviderAndChecksDuplicateEntityIds()
    {
        var ex = Assert.Throws<SpoModelException>(() => new SpoModelBuilder().AddModule<DfNoteModule>().AddModule<DuplicateNoteModule>().Define());

        Assert.Equal(SpoModelException.DuplicateEntityId, ex.Code);
    }

    private sealed class DuplicateNoteModule : ISpoModule
    {
        public IEnumerable<EntityMetadata> Entities =>
            [new EntityMetadata(DfNote.SpoMetadata.Id, "Other.Note", [new PropertyMetadata(1, "Text", typeof(string), false)])];
    }

    [Fact]
    public void ProviderLimitsAreCheckedWhenTheDefinitionIsBound()
    {
        // "DfNote" is 6 characters: a limit of 5 is no problem for Define, only for the provider it is bound to (D-60).
        var definition = Notes().Define();

        var ex = Assert.Throws<SpoModelException>(() => definition.Bind(new StubProvider(maxIdentifierLength: 5)));

        Assert.Equal(SpoModelException.InvalidName, ex.Code);
    }

    [Fact]
    public void ADefinitionBoundToAProviderIsWhatBuildGives()
    {
        var builder = Bindable();
        var provider = new StubProvider();

        var built = builder.Build(provider);
        var bound = builder.Define().Bind(provider);

        Assert.Equal(built.ExportSchemaSnapshot(), bound.ExportSchemaSnapshot());
        Assert.Equal(built.Schema.Tables.Select(Describe), bound.Schema.Tables.Select(Describe));
        Assert.Equal(built.Schema.History!.Streams.Select(s => (s.Stream, s.LatestVersion, s.ModelHash)),
            bound.Schema.History!.Streams.Select(s => (s.Stream, s.LatestVersion, s.ModelHash)));
        Assert.Equal(built.MigrationPlan.Migrations.Select(m => (m.Stream, m.Version, m.Checksum)),
            bound.MigrationPlan.Migrations.Select(m => (m.Stream, m.Version, m.Checksum)));
    }

    private static string Describe(SchemaTable table) =>
        table.Name + "(" + string.Join(",", table.Columns.Select(c => $"{c.Name}:{c.StorageType}:{c.IsNullable}:{c.MaxLength}")) + ")"
        + "[" + string.Join(",", table.Indexes.Select(i => i.Name + ":" + string.Join("+", i.Columns))) + "]";

    [Fact]
    public void ASubsetHasOnlyTheChosenModulesEntitiesAndStreams()
    {
        var definition = Full().Define();

        var subset = definition.Subset(typeof(DfNoteModule), typeof(DfTagModule), typeof(DfProductModule));

        // The definition's module order is kept, not the order of the arguments.
        Assert.Equal([typeof(DfProductModule), typeof(DfTagModule), typeof(DfNoteModule)], subset.Modules.Select(m => m.GetType()));
        Assert.Equal(["DfProduct", "DfTag", "DfNote"], subset.Entities.Select(e => e.ClrName[(e.ClrName.LastIndexOf('.') + 1)..]));
        // The modules' streams only: the application's own migration stays with the full definition.
        Assert.Equal(["NoteExtra", "ProductExtra"], subset.Migrations.Select(m => m.Name));
        Assert.Equal(3, definition.Migrations.Count);
        Assert.Equal(definition.Options, subset.Options);
    }

    [Fact]
    public void ASubsetBoundToAProviderHasOnlyItsTablesAndStreams()
    {
        var subset = Bindable().Define().Subset<DfNoteModule>();

        var model = subset.Bind(new StubProvider());

        Assert.Equal(["df_df_note"], model.Schema.Tables.Select(t => t.Name));
        // Only the module's stream: the application's stream belongs to the full definition, and a named layer never records it.
        Assert.Equal([StreamOf<DfNoteModule>()], model.Streams);
        Assert.Equal([StreamOf<DfNoteModule>()], model.Schema.History!.Streams.Select(s => s.Stream));
        Assert.Equal(["NoteExtra"], model.MigrationPlan.Migrations.Select(m => m.Name));
    }

    [Fact]
    public void ASubsetRecordsEachOfItsModuleStreamsEvenWithoutMigrations()
    {
        // Neither module has a migration: each stream is still stamped with the model hash, so the check finds a changed model.
        var model = Bindable().Define().Subset(typeof(DfCustomerModule), typeof(DfOrderModule)).Bind(new StubProvider());

        Assert.Equal([StreamOf<DfCustomerModule>(), StreamOf<DfOrderModule>()], model.Schema.History!.Streams.Select(s => s.Stream));
        Assert.All(model.Schema.History!.Streams, s => Assert.Equal(0, s.LatestVersion));
        Assert.Equal(model.ExportSchemaSnapshot(StreamOf<DfOrderModule>()), model.ExportSchemaSnapshot());
    }

    [Fact]
    public void AReferenceThatLeavesTheSubsetIsTheErrorNamingBothClasses()
    {
        var ex = Assert.Throws<SpoModelException>(() => Full().Define().Subset<DfOrderModule>());

        Assert.Equal(SpoModelException.SubsetNotClosed, ex.Code);
        Assert.Equal("SPO1128", ex.Code);
        Assert.Contains(typeof(DfOrder).FullName!, ex.Message, StringComparison.Ordinal);
        Assert.Contains(typeof(DfCustomer).FullName!, ex.Message, StringComparison.Ordinal);
        Assert.Contains("'Customer'", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ACollectionTargetThatLeavesTheSubsetIsTheErrorNamingBothClasses()
    {
        var ex = Assert.Throws<SpoModelException>(() => Full().Define().Subset<DfCustomerModule>());

        Assert.Equal(SpoModelException.SubsetNotClosed, ex.Code);
        Assert.Contains(typeof(DfCustomer).FullName!, ex.Message, StringComparison.Ordinal);
        Assert.Contains(typeof(DfOrder).FullName!, ex.Message, StringComparison.Ordinal);
        Assert.Contains("'Orders'", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AManyToManyPartnerThatLeavesTheSubsetIsTheErrorNamingBothClasses()
    {
        var ex = Assert.Throws<SpoModelException>(() => Full().Define().Subset<DfTagModule>());

        Assert.Equal(SpoModelException.SubsetNotClosed, ex.Code);
        Assert.Contains(typeof(DfTag).FullName!, ex.Message, StringComparison.Ordinal);
        Assert.Contains(typeof(DfProduct).FullName!, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ASubsetWithBothEndsOfEveryAssociationIsValid()
    {
        var definition = Full().Define();

        Assert.Equal(2, definition.Subset(typeof(DfCustomerModule), typeof(DfOrderModule)).Entities.Count);
        Assert.Equal(2, definition.Subset(typeof(DfProductModule), typeof(DfTagModule)).Entities.Count);
        // A subset of a subset is checked against its parent.
        Assert.Single(definition.Subset(typeof(DfNoteModule), typeof(DfProductModule), typeof(DfTagModule)).Subset<DfNoteModule>().Entities);
    }

    [Fact]
    public void ASubsetIsDefinedTheSameWayEachTime()
    {
        var definition = Full().Define();

        Assert.Equal(definition.Subset<DfNoteModule>(), Full().Define().Subset<DfNoteModule>());
        Assert.NotEqual(definition.Subset<DfNoteModule>(), Notes().UseNamingConvention(SpoNamingConvention.SnakeCase).UseTablePrefix("df_").Define());
    }

    [Fact]
    public void ASubsetOfAModuleTheDefinitionDoesNotHaveIsAnArgumentError()
    {
        var definition = Notes().Define();

        Assert.Throws<ArgumentException>(() => definition.Subset<DfProductModule>());
        Assert.Throws<ArgumentException>(() => definition.Subset());
    }
}
