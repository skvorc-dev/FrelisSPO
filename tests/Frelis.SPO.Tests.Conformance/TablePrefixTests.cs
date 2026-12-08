using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("01931f82-7489-7001-a1b2-c3d4e5f60001", TablePrefix = "crm_")]
public partial class PrefixedCustomer : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2)] public string? EmailAddress { get => field; set => SetPropertyValue(nameof(EmailAddress), ref field, value); }
}

[SpoEntity("01931f82-7489-7001-a1b2-c3d4e5f60002")]
public partial class UnprefixedOrder : SPOBaseObject
{
    [SpoField(1)] public string Description { get => field; set => SetPropertyValue(nameof(Description), ref field, value); } = "";
    [SpoField(2)][SpoPrecision(18, 4)] public decimal TotalAmount { get => field; set => SetPropertyValue(nameof(TotalAmount), ref field, value); }
}

[SpoEntity("01931f82-7489-7001-a1b2-c3d4e5f60003", Table = "custom_invoice")]
public partial class ExplicitInvoice : SPOBaseObject
{
    [SpoField(1)] public string InvoiceNumber { get => field; set => SetPropertyValue(nameof(InvoiceNumber), ref field, value); } = "";
}

[SpoEntity("01931f82-7489-7001-a1b2-c3d4e5f60004", Table = "custom_note", TablePrefix = "crm_")]
public partial class ExplicitWithPrefixNote : SPOBaseObject
{
    [SpoField(1)] public string Content { get => field; set => SetPropertyValue(nameof(Content), ref field, value); } = "";
}

public sealed class PrefixedCustomerModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [PrefixedCustomer.SpoMetadata];
}

public sealed class UnprefixedOrderModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [UnprefixedOrder.SpoMetadata];
}

public sealed class ExplicitInvoiceModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [ExplicitInvoice.SpoMetadata];
}

public sealed class ExplicitWithPrefixNoteModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [ExplicitWithPrefixNote.SpoMetadata];
}

public sealed class CombinedPrefixModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [PrefixedCustomer.SpoMetadata, UnprefixedOrder.SpoMetadata, ExplicitInvoice.SpoMetadata];
}

public abstract class TablePrefixTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private List<string> Tables() => [.. Db.TableNames()];

    private List<string> Columns(string table) => [.. Db.ColumnNames(table)];

    [ConformanceFact]
    public void EntityPrefixOnlyIsAppliedUnderNone()
    {
        using (var space = new SpoModelBuilder().AddModule<PrefixedCustomerModule>().Build(NewProvider()).OpenObjectSpace(Db))
        {
            space.CreateObject<PrefixedCustomer>().Name = "Alice";
            space.CommitChanges();
        }

        Assert.Equal(["crm_PrefixedCustomer"], Tables());
    }

    [ConformanceFact]
    public void ApplicationPrefixOnlyIsAppliedUnderNone()
    {
        using (var space = new SpoModelBuilder().AddModule<UnprefixedOrderModule>().UseTablePrefix("app_").Build(NewProvider()).OpenObjectSpace(Db))
        {
            space.CreateObject<UnprefixedOrder>().Description = "Order 1";
            space.CommitChanges();
        }

        Assert.Equal(["app_UnprefixedOrder"], Tables());
    }

    [ConformanceFact]
    public void BothApplicationAndEntityPrefixesStackUnderNone()
    {
        using (var space = new SpoModelBuilder().AddModule<PrefixedCustomerModule>().UseTablePrefix("app_").Build(NewProvider()).OpenObjectSpace(Db))
        {
            space.CreateObject<PrefixedCustomer>().Name = "Alice";
            space.CommitChanges();
        }

        Assert.Equal(["app_crm_PrefixedCustomer"], Tables());
    }

    [ConformanceFact]
    public void ExplicitTableWithAndWithoutApplicationPrefix()
    {
        using (var space = new SpoModelBuilder().AddModule<ExplicitInvoiceModule>().Build(NewProvider()).OpenObjectSpace(Db))
        {
            space.CreateObject<ExplicitInvoice>().InvoiceNumber = "INV-001";
            space.CommitChanges();
        }
        Assert.Equal(["custom_invoice"], Tables());

        Db.Execute(Db.Ddl("DROP TABLE \"custom_invoice\""));

        using (var space = new SpoModelBuilder().AddModule<ExplicitInvoiceModule>().UseTablePrefix("app_").Build(NewProvider()).OpenObjectSpace(Db))
        {
            space.CreateObject<ExplicitInvoice>().InvoiceNumber = "INV-002";
            space.CommitChanges();
        }
        Assert.Equal(["app_custom_invoice"], Tables());
    }

    [ConformanceFact]
    public void ExplicitTableWinsOverEntityPrefixAndGetsApplicationPrefix()
    {
        using (var space = new SpoModelBuilder().AddModule<ExplicitWithPrefixNoteModule>().UseTablePrefix("app_").Build(NewProvider()).OpenObjectSpace(Db))
        {
            space.CreateObject<ExplicitWithPrefixNote>().Content = "Note 1";
            space.CommitChanges();
        }

        Assert.Equal(["app_custom_note"], Tables());
    }

    [ConformanceFact]
    public void PrefixesAreLiteralAndStackWithSnakeCase()
    {
        using (var space = new SpoModelBuilder()
            .AddModule<CombinedPrefixModule>()
            .UseTablePrefix("app_")
            .UseNamingConvention(SpoNamingConvention.SnakeCase)
            .Build(NewProvider())
            .OpenObjectSpace(Db))
        {
            var prefixedCustomer = space.CreateObject<PrefixedCustomer>();
            prefixedCustomer.Name = "Alice";
            prefixedCustomer.EmailAddress = "alice@example.com";
            space.CreateObject<UnprefixedOrder>().Description = "Order 1";
            space.CreateObject<ExplicitInvoice>().InvoiceNumber = "INV-1";
            space.CommitChanges();
        }

        Assert.Equal(["app_crm_prefixed_customer", "app_custom_invoice", "app_unprefixed_order"], Tables());
        Assert.Contains("email_address", Columns("app_crm_prefixed_customer"));
    }

    [ConformanceFact]
    public void PrefixesAreLiteralAndStackWithLowerCase()
    {
        using (var space = new SpoModelBuilder()
            .AddModule<CombinedPrefixModule>()
            .UseTablePrefix("app_")
            .UseNamingConvention(SpoNamingConvention.LowerCase)
            .Build(NewProvider())
            .OpenObjectSpace(Db))
        {
            var prefixedCustomer = space.CreateObject<PrefixedCustomer>();
            prefixedCustomer.Name = "Alice";
            prefixedCustomer.EmailAddress = "alice@example.com";
            space.CreateObject<UnprefixedOrder>().Description = "Order 1";
            space.CreateObject<ExplicitInvoice>().InvoiceNumber = "INV-1";
            space.CommitChanges();
        }

        Assert.Equal(["app_crm_prefixedcustomer", "app_custom_invoice", "app_unprefixedorder"], Tables());
        Assert.Contains("emailaddress", Columns("app_crm_prefixedcustomer"));
    }

    [ConformanceFact]
    public void RequireTablePrefixThrowsWhenEntityHasNeitherPrefixNorExplicitTable()
    {
        var builder = new SpoModelBuilder().AddModule<UnprefixedOrderModule>().RequireTablePrefix();
        var ex = Assert.Throws<SpoModelException>(() => builder.Build(NewProvider()));
        Assert.Equal(SpoModelException.TablePrefixRequired, ex.Code);
        Assert.Equal("SPO1025", ex.Code);
    }

    [ConformanceFact]
    public void RequireTablePrefixThrowsEvenWhenApplicationPrefixIsSet()
    {
        var builder = new SpoModelBuilder().AddModule<UnprefixedOrderModule>().UseTablePrefix("app_").RequireTablePrefix();
        var ex = Assert.Throws<SpoModelException>(() => builder.Build(NewProvider()));
        Assert.Equal(SpoModelException.TablePrefixRequired, ex.Code);
    }

    [ConformanceFact]
    public void RequireTablePrefixSucceedsWhenEntityHasTablePrefixOrExplicitTable()
    {
        var model1 = new SpoModelBuilder().AddModule<PrefixedCustomerModule>().RequireTablePrefix().Build(NewProvider());
        Assert.Single(model1.Entities);

        var model2 = new SpoModelBuilder().AddModule<ExplicitInvoiceModule>().RequireTablePrefix().Build(NewProvider());
        Assert.Single(model2.Entities);
    }

    [ConformanceFact]
    public void CrudAndQueriesWorkWithStackedPrefixes()
    {
        Guid customerId;
        using (var space = new SpoModelBuilder()
            .AddModule<PrefixedCustomerModule>()
            .UseTablePrefix("app_")
            .UseNamingConvention(SpoNamingConvention.SnakeCase)
            .Build(NewProvider())
            .OpenObjectSpace(Db))
        {
            var customer = space.CreateObject<PrefixedCustomer>();
            customer.Name = "Bob";
            customer.EmailAddress = "bob@example.com";
            space.CommitChanges();
            customerId = customer.Id;
        }

        using (var space = new SpoModelBuilder()
            .AddModule<PrefixedCustomerModule>()
            .UseTablePrefix("app_")
            .UseNamingConvention(SpoNamingConvention.SnakeCase)
            .Build(NewProvider())
            .OpenObjectSpace(Db))
        {
            var customer = space.GetObjectByKey<PrefixedCustomer>(customerId);
            Assert.NotNull(customer);
            Assert.Equal("Bob", customer.Name);

            var queryResult = space.Query<PrefixedCustomer>().Where(c => c.Name == "Bob").ToList();
            Assert.Single(queryResult);
            Assert.Equal("bob@example.com", queryResult[0].EmailAddress);

            customer.Name = "Robert";
            space.CommitChanges();
        }

        using (var space = new SpoModelBuilder()
            .AddModule<PrefixedCustomerModule>()
            .UseTablePrefix("app_")
            .UseNamingConvention(SpoNamingConvention.SnakeCase)
            .Build(NewProvider())
            .OpenObjectSpace(Db))
        {
            var customer = space.GetObjectByKey<PrefixedCustomer>(customerId)!;
            Assert.Equal("Robert", customer.Name);

            space.Delete(customer);
            space.CommitChanges();
        }

        using (var space = new SpoModelBuilder()
            .AddModule<PrefixedCustomerModule>()
            .UseTablePrefix("app_")
            .UseNamingConvention(SpoNamingConvention.SnakeCase)
            .Build(NewProvider())
            .OpenObjectSpace(Db))
        {
            Assert.Null(space.GetObjectByKey<PrefixedCustomer>(customerId));
            Assert.Empty(space.Query<PrefixedCustomer>().ToList());
            Assert.Single(space.Query<PrefixedCustomer>().IncludeDeleted().ToList());
        }
    }

    [ConformanceFact]
    public void TwoModelsWithDifferentApplicationPrefixesShareOneDatabaseFileSideBySide()
    {
        Db.Execute(Db.Ddl(
            "CREATE TABLE \"app1_unprefixed_order\" (\"id\" BLOB NOT NULL, \"created_at\" TICKS NOT NULL, \"modified_at\" TICKS NOT NULL, " +
            "\"is_deleted\" BOOL NOT NULL, \"deleted_at\" TICKS, \"version\" INTEGER NOT NULL, \"created_by\" TEXT250, \"modified_by\" TEXT250, \"deleted_by\" TEXT250, \"description\" TEXT NOT NULL, " +
            "\"total_amount\" DECIMAL NOT NULL, PRIMARY KEY (\"id\"))"));

        Db.Execute(Db.Ddl(
            "CREATE TABLE \"app2_unprefixed_order\" (\"id\" BLOB NOT NULL, \"created_at\" TICKS NOT NULL, \"modified_at\" TICKS NOT NULL, " +
            "\"is_deleted\" BOOL NOT NULL, \"deleted_at\" TICKS, \"version\" INTEGER NOT NULL, \"created_by\" TEXT250, \"modified_by\" TEXT250, \"deleted_by\" TEXT250, \"description\" TEXT NOT NULL, " +
            "\"total_amount\" DECIMAL NOT NULL, PRIMARY KEY (\"id\"))"));

        var model1 = new SpoModelBuilder()
            .AddModule<UnprefixedOrderModule>()
            .UseTablePrefix("app1_")
            .UseNamingConvention(SpoNamingConvention.SnakeCase)
            .UseSchemaMode(SpoSchemaMode.CheckOnly)
            .Build(NewProvider());

        var model2 = new SpoModelBuilder()
            .AddModule<UnprefixedOrderModule>()
            .UseTablePrefix("app2_")
            .UseNamingConvention(SpoNamingConvention.SnakeCase)
            .UseSchemaMode(SpoSchemaMode.CheckOnly)
            .Build(NewProvider());

        using (var space1 = model1.OpenObjectSpace(Db))
        {
            space1.CreateObject<UnprefixedOrder>().Description = "App 1 Order";
            space1.CommitChanges();
        }

        using (var space2 = model2.OpenObjectSpace(Db))
        {
            space2.CreateObject<UnprefixedOrder>().Description = "App 2 Order";
            space2.CommitChanges();
        }

        Assert.Equal(["app1_unprefixed_order", "app2_unprefixed_order"], Tables());

        using (var space1 = model1.OpenObjectSpace(Db))
        {
            var orders = space1.Query<UnprefixedOrder>().ToList();
            Assert.Single(orders);
            Assert.Equal("App 1 Order", orders[0].Description);
        }

        using (var space2 = model2.OpenObjectSpace(Db))
        {
            var orders = space2.Query<UnprefixedOrder>().ToList();
            Assert.Single(orders);
            Assert.Equal("App 2 Order", orders[0].Description);
        }
    }

    [ConformanceFact]
    public void CheckOnlyAcceptsAHandWrittenPrefixedSchema()
    {
        Db.Execute(Db.Ddl(
            "CREATE TABLE \"app_crm_prefixed_customer\" (\"id\" BLOB NOT NULL, \"created_at\" TICKS NOT NULL, \"modified_at\" TICKS NOT NULL, " +
            "\"is_deleted\" BOOL NOT NULL, \"deleted_at\" TICKS, \"version\" INTEGER NOT NULL, \"created_by\" TEXT250, \"modified_by\" TEXT250, \"deleted_by\" TEXT250, \"name\" TEXT NOT NULL, " +
            "\"email_address\" TEXT, PRIMARY KEY (\"id\"))"));

        using (var space = new SpoModelBuilder()
            .AddModule<PrefixedCustomerModule>()
            .UseTablePrefix("app_")
            .UseNamingConvention(SpoNamingConvention.SnakeCase)
            .UseSchemaMode(SpoSchemaMode.CheckOnly)
            .Build(NewProvider())
            .OpenObjectSpace(Db))
        {
            var prefixedCustomer = space.CreateObject<PrefixedCustomer>();
            prefixedCustomer.Name = "Handwritten Customer";
            prefixedCustomer.EmailAddress = "hw@example.com";
            space.CommitChanges();
        }

        using var check = new SpoModelBuilder()
            .AddModule<PrefixedCustomerModule>()
            .UseTablePrefix("app_")
            .UseNamingConvention(SpoNamingConvention.SnakeCase)
            .UseSchemaMode(SpoSchemaMode.CheckOnly)
            .Build(NewProvider())
            .OpenObjectSpace(Db);

        var list = check.Query<PrefixedCustomer>().ToList();
        Assert.Single(list);
        Assert.Equal("Handwritten Customer", list[0].Name);
    }
}
