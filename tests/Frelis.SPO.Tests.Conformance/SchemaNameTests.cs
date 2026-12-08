using System.Globalization;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>A table named <c>Item</c> in the schema <c>sales</c>.</summary>
[SpoEntity("9e4f1c32-7a8d-4b19-a3c5-2d8f6e1b4c01", Table = "Item", Schema = "sales")]
public partial class SnSale : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2), SpoAssociation("Sn-Sales")] public partial SnBuyer? Buyer { get; set; }
}

/// <summary>Another table named <c>Item</c>, in the schema <c>crm</c>.</summary>
[SpoEntity("9e4f1c32-7a8d-4b19-a3c5-2d8f6e1b4c02", Table = "Item", Schema = "crm")]
public partial class SnBuyer : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoAssociation("Sn-Sales")] public partial SpoCollection<SnSale> Sales { get; }
    [SpoAssociation("Sn-Tags")] public partial SpoCollection<SnTag> Tags { get; }
}

/// <summary>A class that names no schema: the model's, or the default.</summary>
[SpoEntity("9e4f1c32-7a8d-4b19-a3c5-2d8f6e1b4c03")]
public partial class SnTag : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoAssociation("Sn-Tags")] public partial SpoCollection<SnBuyer> Buyers { get; }
}

public sealed class SnModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [SnSale.SpoMetadata, SnBuyer.SpoMetadata, SnTag.SpoMetadata];
}

/// <summary>A class in a named schema whose key the database generates.</summary>
[SpoDatabaseKey]
[SpoEntity("9e4f1c32-7a8d-4b19-a3c5-2d8f6e1b4c05", Schema = "sales")]
public partial class SnTicket : SPOLiteObject<long>
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

public sealed class SnTicketModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [SnTicket.SpoMetadata];
}

/// <summary>A module none of whose classes names a schema.</summary>
[SpoEntity("9e4f1c32-7a8d-4b19-a3c5-2d8f6e1b4c04")]
public partial class SnPlain : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

public sealed class SnPlainModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [SnPlain.SpoMetadata];
}

/// <summary>Tables in named schemas (card P1.F20.5, D-135): a provider that has schemas.</summary>
public abstract class SchemaNameTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private SpoModelBuilder Builder() => new SpoModelBuilder().AddModule<SnModule>().UseSchema("app");

    // A named schema belongs to the whole database, not to the test's own: each test starts without them. The tests of one class never
    // run at the same time.
    private void DropNamedSchemas()
    {
        foreach (var schema in new[] { "sales", "crm", "app" })
            Db.Execute($"DROP SCHEMA IF EXISTS \"{schema}\" CASCADE");
    }

    [ConformanceFact]
    public void MigrateOnAnEmptyDatabaseCreatesTheNamedSchemasAndTheirTables()
    {
        DropNamedSchemas();

        Db.ApplyMigrations(Builder().UseSchemaMode(SpoSchemaMode.Migrate).Build(NewProvider()));

        var model = Builder().UseSchemaMode(SpoSchemaMode.CheckOnly).Build(NewProvider());
        using var space = Open(model);
        var sale = space.CreateObject<SnSale>();
        sale.Name = "first";
        space.CommitChanges();
        Assert.Equal(1L, Convert.ToInt64(Db.Scalar("SELECT count(*) FROM \"sales\".\"Item\""), CultureInfo.InvariantCulture));
    }

    [ConformanceFact]
    public void TheSchemaIsPartOfEveryTablesKey()
    {
        var schema = Builder().Build(NewProvider()).Schema;

        Assert.Contains(schema.Tables, static t => t is { Name: "sales.Item", Schema: "sales" });
        Assert.Contains(schema.Tables, static t => t is { Name: "crm.Item", Schema: "crm" });
        Assert.Contains(schema.Tables, static t => t.Name == "app.SnTag");
        var link = schema.Tables.Single(static t => t.ForeignKeys.Count == 2);
        Assert.Equal("app", link.Schema);
        Assert.Equal("crm.Item", Assert.Single(schema.Tables.Single(static t => t.Name == "sales.Item").ForeignKeys).ReferencedTable);
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ObjectsOfTwoSchemasAreSavedReadIncludedAndDeleted(bool async)
    {
        DropNamedSchemas();
        var model = Builder().Build(NewProvider());
        using (var space = Open(model))
        {
            var buyer = space.CreateObject<SnBuyer>();
            buyer.Name = "ana";
            var sale = space.CreateObject<SnSale>();
            (sale.Name, sale.Buyer) = ("first", buyer);
            var tag = space.CreateObject<SnTag>();
            tag.Name = "vip";
            buyer.Tags.Add(tag);
            if (async)
                await space.CommitChangesAsync();
            else
                space.CommitChanges();
        }

        using var read = Open(model);
        var found = read.Query<SnSale>().Include(s => s.Buyer).Where(s => s.Buyer!.Name == "ana").Single();
        Assert.Equal("first", found.Name);
        Assert.Equal("vip", Assert.Single(found.Buyer!.Tags).Name);
        Assert.Equal(1, read.Query<SnBuyer>().Count(b => b.Sales.Any(s => s.Name == "first")));
        found.Name = "second";
        read.CommitChanges();
        read.Delete(found);
        read.CommitChanges();
        Assert.Empty(read.Query<SnSale>().ToList());
        Open(Builder().UseSchemaMode(SpoSchemaMode.CheckOnly).Build(NewProvider())).Dispose();
    }

    [ConformanceFact]
    public void AGeneratedKeyInANamedSchemaIsCreatedCheckedAndReadBack()
    {
        DropNamedSchemas();
        var model = new SpoModelBuilder().AddModule<SnTicketModule>().Build(NewProvider());
        using (var space = Open(model))
        {
            var ticket = space.CreateObject<SnTicket>();
            ticket.Name = "a";
            space.CommitChanges();
            Assert.True(ticket.Id > 0);
        }

        Open(new SpoModelBuilder().AddModule<SnTicketModule>().UseSchemaMode(SpoSchemaMode.CheckOnly).Build(NewProvider())).Dispose();
    }

    [ConformanceFact]
    public void CheckOnlyReportsAMissingSchema()
    {
        Open(new SpoModelBuilder().AddModule<SnPlainModule>().Build(NewProvider())).Dispose();
        var model = new SpoModelBuilder().AddModule<SnPlainModule>().UseSchema("spo_nowhere").UseSchemaMode(SpoSchemaMode.CheckOnly).Build(NewProvider());

        var error = Assert.Throws<SpoSchemaMismatchException>(() => Open(model).Dispose());

        Assert.Contains(error.Differences, static d => d is { Kind: SpoSchemaMismatchKind.MissingSchema, Table: "spo_nowhere" });
    }
}
