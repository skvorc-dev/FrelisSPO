using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>A company-owned customer: an int key, a code unique per company, a self reference, a reference to a shared country and tags.</summary>
[SpoCompanyOwned]
[SpoEntity("7a1c3e50-2b4d-4f6a-8c0e-1d2f3a4b5d01")]
[SpoIndex(nameof(Code), Unique = true)]
public partial class CoCustomer : SPOLiteObject<int>
{
    [SpoField(1), SpoMaxLength(20)] public string Code { get => field; set => SetPropertyValue(nameof(Code), ref field, value); } = "";
    [SpoField(2), SpoAssociation("CoCustomer-Parent")] public partial CoCustomer? Parent { get; set; }
    [SpoField(3), SpoAssociation("CoCustomer-Country")] public partial CoCountry? Country { get; set; }

    [SpoAssociation("CoCustomer-Tags")] public partial SpoCollection<CoTag> Tags { get; }
}

/// <summary>A class that is not company-owned: every company of the tenant shares its rows.</summary>
[SpoEntity("7a1c3e50-2b4d-4f6a-8c0e-1d2f3a4b5d02")]
public partial class CoCountry : SPOLiteObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

/// <summary>A company-owned tag with a string key, linked many-to-many to customers.</summary>
[SpoCompanyOwned]
[SpoEntity("7a1c3e50-2b4d-4f6a-8c0e-1d2f3a4b5d03")]
[SpoMaxLength(40)]
public partial class CoTag : SPOLiteObject<string>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoAssociation("CoCustomer-Tags")] public partial SpoCollection<CoCustomer> Customers { get; }
}

/// <summary>A company-owned order with a reference to a customer and a sequential number.</summary>
[SpoCompanyOwned]
[SpoEntity("7a1c3e50-2b4d-4f6a-8c0e-1d2f3a4b5d04")]
public partial class CoOrder : SPOLiteObject<int>
{
    [SpoField(1), SpoAssociation("CoOrder-Customer")] public partial CoCustomer? Customer { get; set; }
    [SpoField(2), SpoSequential] public long Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }
}

/// <summary>A company-owned class with a one-to-one reference to a shared class.</summary>
[SpoCompanyOwned]
[SpoEntity("7a1c3e50-2b4d-4f6a-8c0e-1d2f3a4b5d05")]
public partial class CoBranch : SPOLiteObject<int>
{
    [SpoField(1), SpoAssociation("CoBranch-Country", Unique = true)] public partial CoCountry Country { get; set; }
}

public sealed class CompanySchemaModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
        [CoCustomer.SpoMetadata, CoCountry.SpoMetadata, CoTag.SpoMetadata, CoOrder.SpoMetadata, CoBranch.SpoMetadata];
}

/// <summary>
/// The schema of company mode (card P1.F10.5a-1, D-88, D-156, D-157): the hidden company column behind the tenant column in the table
/// of every company-owned class, the primary key without it, the unique key with it as the target of references, composite foreign keys,
/// unique indexes per company, and the activation errors. Rows are written by raw SQL; the ObjectSpace's stamping and filtering are
/// in <see cref="CompanyModeTests"/> (card P1.F10.5a-2).
/// </summary>
public abstract class CompanySchemaTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly Guid TenantA = new("0195f3a0-0000-7000-8000-00000000000a");
    private static readonly Guid TenantB = new("0195f3a0-0000-7000-8000-00000000000b");
    private static readonly Guid CompanyA = new("0195f3a0-0000-7000-8000-0000000000ca");
    private static readonly Guid CompanyB = new("0195f3a0-0000-7000-8000-0000000000cb");

    private static SpoModelBuilder Builder(bool tenantMode, SpoSchemaMode mode = SpoSchemaMode.CreateOrCheck)
    {
        var builder = new SpoModelBuilder().AddModule<CompanySchemaModule>().UseSchemaMode(mode).UseCompanyMode();
        return tenantMode ? builder.UseTenantMode() : builder;
    }

    private SpoModel Model(bool tenantMode, SpoSchemaMode mode = SpoSchemaMode.CreateOrCheck) => Builder(tenantMode, mode).Build(NewProvider());

    private SpoModel Create(bool tenantMode)
    {
        var model = Model(tenantMode);
        using var connection = OpenConnection();
        connection.EnsureSchema(model.Schema, SpoSchemaMode.CreateOrCheck);
        return model;
    }

    // SQLite enforces foreign keys only when the connection switches them on; a raw connection of the tests does not.
    private void Run(string sql) => Db.Execute((NewProvider().Name == "SQLite" ? "PRAGMA foreign_keys = ON; " : string.Empty) + sql);

    private static string N(int? value) => value is { } v ? v.ToString(System.Globalization.CultureInfo.InvariantCulture) : "NULL";

    // The hidden columns and their values, in table order: the tenant's only in tenant mode.
    private string Hidden(bool tenantMode, string names) => tenantMode ? "\"TenantId\", " + names : names;

    private string Values(bool tenantMode, Guid tenant, Guid company) =>
        (tenantMode ? Db.GuidLiteral(tenant) + ", " : string.Empty) + Db.GuidLiteral(company);

    private void Customer(bool tenantMode, Guid tenant, Guid company, int id, string code, int? parent = null, int? country = null) =>
        Run($"INSERT INTO \"CoCustomer\" ({Hidden(tenantMode, "\"CompanyId\"")}, \"Id\", \"Code\", \"Parent\", \"Country\") " +
            $"VALUES ({Values(tenantMode, tenant, company)}, {id}, '{code}', {N(parent)}, {N(country)})");

    private void Order(bool tenantMode, Guid tenant, Guid company, int id, int? customer, long number) =>
        Run($"INSERT INTO \"CoOrder\" ({Hidden(tenantMode, "\"CompanyId\"")}, \"Id\", \"Customer\", \"Number\") " +
            $"VALUES ({Values(tenantMode, tenant, company)}, {id}, {N(customer)}, {number})");

    private void Tag(bool tenantMode, Guid tenant, Guid company, string id) =>
        Run($"INSERT INTO \"CoTag\" ({Hidden(tenantMode, "\"CompanyId\"")}, \"Id\", \"Name\") VALUES ({Values(tenantMode, tenant, company)}, '{id}', '{id}')");

    private void Country(bool tenantMode, Guid tenant, int id) =>
        Run($"INSERT INTO \"CoCountry\" ({(tenantMode ? "\"TenantId\", " : string.Empty)}\"Id\", \"Name\") VALUES ({(tenantMode ? Db.GuidLiteral(tenant) + ", " : string.Empty)}{id}, 'C{id}')");

    private void Link(bool tenantMode, Guid tenant, Guid company, int customer, string tag) =>
        Run($"INSERT INTO \"CoCustomerTags\" ({Hidden(tenantMode, "\"CompanyId\"")}, \"CoCustomer\", \"CoTag\") VALUES ({Values(tenantMode, tenant, company)}, {customer}, '{tag}')");

    // The database's own error: a foreign-key violation names "foreign key" on every provider.
    private static void RefusedByForeignKey(Action insert) =>
        Assert.Contains("foreign key", Assert.ThrowsAny<Exception>(insert).Message, StringComparison.OrdinalIgnoreCase);

    // A duplicate key or unique value: "UNIQUE constraint" (SQLite), "duplicate key" (PostgreSQL, SQL Server).
    private static void RefusedAsDuplicate(Action insert)
    {
        var message = Assert.ThrowsAny<Exception>(insert).Message;
        Assert.True(message.Contains("unique", StringComparison.OrdinalIgnoreCase) || message.Contains("duplicate", StringComparison.OrdinalIgnoreCase), message);
    }

    [ConformanceFact]
    public void AnOwnedTableHasTheCompanyColumnBehindTheTenantColumnAndAUniqueKeyAsTheReferenceTarget()
    {
        var schema = Model(tenantMode: true).Schema;
        Assert.Equal("CompanyId", schema.CompanyColumn);

        var customer = schema.Tables.Single(t => t.Name == "CoCustomer");
        Assert.Equal(["TenantId", "CompanyId", "Id"], customer.Columns.Take(3).Select(c => c.Name));
        Assert.Equal(SpoStorageType.Guid, customer.Columns[1].StorageType);
        Assert.False(customer.Columns[1].IsNullable);
        Assert.Equal(["TenantId", "Id"], customer.PrimaryKey); // D-156: an Id is unique in its tenant
        Assert.Equal(["TenantId", "CompanyId", "Id"], Assert.Single(customer.UniqueKeys));
        Assert.Equal([(["TenantId", "CompanyId", "Parent"], "CoCustomer", ["TenantId", "CompanyId", "Id"]), (["TenantId", "Country"], "CoCountry", ["TenantId", "Id"])],
            customer.ForeignKeys.Select(k => (k.Columns.ToArray(), k.ReferencedTable, k.ReferencedColumns.ToArray())));
        Assert.Equal(["ix_CoCustomer_TenantId_CompanyId_Parent", "ix_CoCustomer_TenantId_Country", "ux_CoCustomer_TenantId_CompanyId_Code"], customer.Indexes.Select(i => i.Name));

        var order = schema.Tables.Single(t => t.Name == "CoOrder");
        Assert.Equal(["TenantId", "CompanyId", "Number"], order.Indexes.Single(i => i.IsUnique).Columns);

        // A one-to-one reference to a shared class is unique per company; its foreign key stays (tenant, ref).
        var branch = schema.Tables.Single(t => t.Name == "CoBranch");
        Assert.Equal(["TenantId", "Country"], branch.ForeignKeys.Single().Columns);
        Assert.Equal(["TenantId", "CompanyId", "Country"], branch.Indexes.Single().Columns);

        var link = schema.Tables.Single(t => t.Name == "CoCustomerTags");
        Assert.Equal(["TenantId", "CompanyId", "CoCustomer", "CoTag"], link.Columns.Select(c => c.Name));
        Assert.Equal(["TenantId", "CompanyId", "CoCustomer", "CoTag"], link.PrimaryKey);
        Assert.Equal([["TenantId", "CompanyId", "CoCustomer"], ["TenantId", "CompanyId", "CoTag"]], link.ForeignKeys.Select(k => k.Columns));
        Assert.All(link.ForeignKeys, k => Assert.Equal(["TenantId", "CompanyId", "Id"], k.ReferencedColumns));

        // A shared class has neither the column nor a unique key.
        var country = schema.Tables.Single(t => t.Name == "CoCountry");
        Assert.DoesNotContain(country.Columns, c => c.Name == "CompanyId");
        Assert.Empty(country.UniqueKeys);
        // The counter table has the company column behind the tenant column, in its key (card P1.F10.5a-3, D-157 (4)).
        var counters = schema.Tables.Single(t => t.Name == "spo_sequence");
        Assert.Equal(["TenantId", "CompanyId", "entity_id", "field_no", "series_key", "next_value"], counters.Columns.Select(c => c.Name));
        Assert.Equal(["TenantId", "CompanyId", "entity_id", "field_no", "series_key"], counters.PrimaryKey);
    }

    [ConformanceFact]
    public void WithoutTenantModeTheCompanyColumnLeads()
    {
        var customer = Model(tenantMode: false).Schema.Tables.Single(t => t.Name == "CoCustomer");

        Assert.Equal("CompanyId", customer.Columns[0].Name);
        Assert.Equal(["Id"], customer.PrimaryKey);
        Assert.Equal(["CompanyId", "Id"], Assert.Single(customer.UniqueKeys));
        Assert.Equal(["CompanyId", "Parent"], customer.ForeignKeys[0].Columns);
    }

    [ConformanceFact]
    public void TheCompanyColumnFollowsTheNamingConvention()
    {
        var schema = Builder(tenantMode: true).UseNamingConvention(SpoNamingConvention.SnakeCase).Build(NewProvider()).Schema;

        Assert.Equal("company_id", schema.CompanyColumn);
        Assert.Equal(["tenant_id", "company_id", "id"], schema.Tables.Single(t => t.Name == "co_customer").Columns.Take(3).Select(c => c.Name));
    }

    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheCreatedSchemaPassesCheckOnly(bool tenantMode)
    {
        var model = Create(tenantMode);

        using var connection = OpenConnection();
        connection.EnsureSchema(model.Schema, SpoSchemaMode.CheckOnly);
    }

    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheDatabaseRefusesAReferenceAcrossCompanies(bool tenantMode)
    {
        Create(tenantMode);
        Customer(tenantMode, TenantA, CompanyA, 1, "A1");

        RefusedByForeignKey(() => Order(tenantMode, TenantA, CompanyB, 10, customer: 1, number: 1));
        RefusedByForeignKey(() => Customer(tenantMode, TenantA, CompanyB, 2, "B2", parent: 1));
        Order(tenantMode, TenantA, CompanyA, 10, customer: 1, number: 1);
        Order(tenantMode, TenantA, CompanyB, 11, customer: null, number: 1); // a null reference is valid
        Customer(tenantMode, TenantA, CompanyA, 3, "A3", parent: 1);
    }

    [ConformanceFact]
    public void TheDatabaseRefusesAReferenceAcrossTenantsInTheSameCompany()
    {
        Create(tenantMode: true);
        Customer(true, TenantA, CompanyA, 1, "A1");

        RefusedByForeignKey(() => Order(true, TenantB, CompanyA, 10, customer: 1, number: 1));
    }

    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheSameIdInASecondCompanyIsRefusedButASecondTenantMayHoldIt(bool tenantMode)
    {
        Create(tenantMode);
        Customer(tenantMode, TenantA, CompanyA, 1, "A1");

        RefusedAsDuplicate(() => Customer(tenantMode, TenantA, CompanyB, 1, "B1"));
        if (tenantMode)
            Customer(tenantMode, TenantB, CompanyB, 1, "B1");
    }

    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void EveryCompanyMayReferenceASharedRow(bool tenantMode)
    {
        Create(tenantMode);
        Country(tenantMode, TenantA, 7);

        Customer(tenantMode, TenantA, CompanyA, 1, "A1", country: 7);
        Customer(tenantMode, TenantA, CompanyB, 2, "B2", country: 7);
        RefusedByForeignKey(() => Customer(tenantMode, TenantA, CompanyA, 3, "A3", country: 8));
    }

    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void ALinkRowJoinsRowsOfOneCompanyOnly(bool tenantMode)
    {
        Create(tenantMode);
        Customer(tenantMode, TenantA, CompanyA, 1, "A1");
        Tag(tenantMode, TenantA, CompanyA, "a");
        Tag(tenantMode, TenantA, CompanyB, "b");

        Link(tenantMode, TenantA, CompanyA, 1, "a");
        RefusedByForeignKey(() => Link(tenantMode, TenantA, CompanyA, 1, "b"));
        RefusedByForeignKey(() => Link(tenantMode, TenantA, CompanyB, 1, "b"));
    }

    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void AUniqueIndexAndANumberAreUniquePerCompany(bool tenantMode)
    {
        Create(tenantMode);
        Customer(tenantMode, TenantA, CompanyA, 1, "SAME");
        Customer(tenantMode, TenantA, CompanyB, 2, "SAME");
        RefusedAsDuplicate(() => Customer(tenantMode, TenantA, CompanyA, 3, "SAME"));

        Order(tenantMode, TenantA, CompanyA, 10, null, number: 5);
        Order(tenantMode, TenantA, CompanyB, 11, null, number: 5);
        RefusedAsDuplicate(() => Order(tenantMode, TenantA, CompanyA, 12, null, number: 5));
    }

    [ConformanceFact]
    public void CheckOnlyNamesAMissingCompanyColumnAndForeignKey()
    {
        var plain = new SpoModelBuilder().AddModule<PlainModule>().Build(NewProvider());
        using (var connection = OpenConnection())
            connection.EnsureSchema(plain.Schema, SpoSchemaMode.CreateOrCheck);

        using var check = OpenConnection();
        var error = Assert.Throws<SpoSchemaMismatchException>(() => check.EnsureSchema(Model(tenantMode: false).Schema, SpoSchemaMode.CheckOnly));
        Assert.Contains(new SpoSchemaDifference(SpoSchemaMismatchKind.MissingColumn, "CoCustomer", "CompanyId"), error.Differences);
        Assert.Contains(new SpoSchemaDifference(SpoSchemaMismatchKind.ForeignKeyMissing, "CoOrder", "CompanyId, Customer"), error.Differences);
    }

    [ConformanceFact]
    public void AnOwnedClassWithoutCompanyModeIsRefused()
    {
        var error = Assert.Throws<SpoModelException>(() => new SpoModelBuilder().AddModule<CompanySchemaModule>().Build(NewProvider()));

        Assert.Equal(SpoModelException.CompanyOwnedWithoutCompanyMode, error.Code);
        Assert.Contains("CoCustomer", error.Message, StringComparison.Ordinal);
    }

    // The same classes as another assembly would declare them without the attribute: the generator does not see them together.
    private static EntityMetadata Shared(EntityMetadata owned) =>
        new(owned.Id, owned.ClrName, owned.Properties, owned.CreateInstance, owned.TableName, owned.BaseObject, owned.TablePrefix)
        {
            Associations = owned.Associations,
            Indexes = owned.Indexes,
        };

    private sealed class SharedOrderModule : ISpoModule
    {
        public IEnumerable<EntityMetadata> Entities => [CoCustomer.SpoMetadata, CoCountry.SpoMetadata, Shared(CoOrder.SpoMetadata)];
    }

    private sealed class SharedTagModule : ISpoModule
    {
        public IEnumerable<EntityMetadata> Entities => [CoCustomer.SpoMetadata, CoCountry.SpoMetadata, Shared(CoTag.SpoMetadata)];
    }

    private sealed class CountryModule : ISpoModule
    {
        public IEnumerable<EntityMetadata> Entities => [CoCountry.SpoMetadata];
    }

    // The model's classes, none of them company-owned.
    private sealed class PlainModule : ISpoModule
    {
        public IEnumerable<EntityMetadata> Entities =>
            [Shared(CoCustomer.SpoMetadata), CoCountry.SpoMetadata, Shared(CoTag.SpoMetadata), Shared(CoOrder.SpoMetadata), Shared(CoBranch.SpoMetadata)];
    }

    private SpoModel Build<TModule>() where TModule : ISpoModule, new() =>
        new SpoModelBuilder().AddModule<TModule>().UseCompanyMode().Build(NewProvider());

    [ConformanceFact]
    public void ASharedClassThatReferencesAnOwnedClassIsRefusedAtActivation()
    {
        var error = Assert.Throws<SpoModelException>(() => Build<SharedOrderModule>());

        Assert.Equal(SpoModelException.ReferenceToCompanyOwned, error.Code);
        Assert.Contains("CoOrder", error.Message, StringComparison.Ordinal);
        Assert.Contains("CoCustomer", error.Message, StringComparison.Ordinal);
    }

    [ConformanceFact]
    public void AManyToManyBetweenAnOwnedAndASharedClassIsRefusedAtActivation()
    {
        var error = Assert.Throws<SpoModelException>(() => Build<SharedTagModule>());

        Assert.Equal(SpoModelException.LinkAcrossCompanyOwnership, error.Code);
        Assert.Contains("CoTag", error.Message, StringComparison.Ordinal);
    }

    [ConformanceFact]
    public void AModelInCompanyModeWithoutOwnedClassesHasNoCompanyColumn()
    {
        var schema = Build<CountryModule>().Schema;

        Assert.All(schema.Tables, t => Assert.DoesNotContain(t.Columns, c => c.Name == "CompanyId"));
    }

    [ConformanceTheory]
    [InlineData(SpoSchemaMode.Migrate)]
    [InlineData(SpoSchemaMode.RequireCurrent)]
    public void CompanyModeWithAMigrationModeIsAccepted(SpoSchemaMode mode) =>
        Assert.Equal("CompanyId", Model(tenantMode: false, mode).Schema.CompanyColumn);

    [ConformanceFact]
    public void AScaffoldedMigrationMarksOrUnmarksAnOwnedClass()
    {
        var options = new SpoMigrationScaffoldOptions { Version = 1, Name = "M1" };
        var plain = new SpoModelBuilder().AddModule<PlainModule>();
        var plainSnapshot = SpoMigrationScaffolder.Scaffold(plain.Define(), NewProvider(), null, options).Snapshot;
        var owned = new SpoModelBuilder().AddModule<CompanySchemaModule>().UseCompanyMode();
        var ownedSnapshot = owned.Build(NewProvider()).ExportSchemaSnapshot();
        Assert.Contains("\"companyOwned\":true", ownedSnapshot, StringComparison.Ordinal);
        Assert.DoesNotContain("companyOwned", plainSnapshot, StringComparison.Ordinal);

        // Mark: from the shared classes to the owned ones; unmark: back (D-159).
        Assert.Contains(SpoMigrationScaffolder.Scaffold(owned.Define(), NewProvider(), plainSnapshot, options).Operations,
            static o => o.Kind == SpoMigrationOperationKind.MarkCompanyOwned);
        Assert.Contains(SpoMigrationScaffolder.Scaffold(plain.Define(), NewProvider(), ownedSnapshot, options).Operations,
            static o => o.Kind == SpoMigrationOperationKind.UnmarkCompanyOwned);
    }
}
