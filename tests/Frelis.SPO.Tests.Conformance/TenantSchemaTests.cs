using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>A customer with an int key, a declared unique code, a self reference and a many-to-many to tags.</summary>
[SpoEntity("7a1c3e50-2b4d-4f6a-8c0e-1d2f3a4b5c01")]
[SpoIndex(nameof(Code), Unique = true)]
public partial class TnCustomer : SPOLiteObject<int>
{
    [SpoField(1), SpoMaxLength(20)] public string Code { get => field; set => SetPropertyValue(nameof(Code), ref field, value); } = "";
    [SpoField(2), SpoAssociation("TnCustomer-Parent")] public partial TnCustomer? Parent { get; set; }

    [SpoAssociation("TnCustomer-Tags")] public partial SpoCollection<TnTag> Tags { get; }
}

/// <summary>
/// A tag with a string key. The key has a declared length: a link table to a string key without one does not fit SQL Server's
/// 900-byte key, with or without tenant mode (the link column must have the length of the key it refers to).
/// </summary>
[SpoEntity("7a1c3e50-2b4d-4f6a-8c0e-1d2f3a4b5c02")]
[SpoMaxLength(40)]
public partial class TnTag : SPOLiteObject<string>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoAssociation("TnCustomer-Tags")] public partial SpoCollection<TnCustomer> Customers { get; }
}

/// <summary>An order with an optional reference and a sequential number.</summary>
[SpoEntity("7a1c3e50-2b4d-4f6a-8c0e-1d2f3a4b5c03")]
public partial class TnOrder : SPOLiteObject<int>
{
    [SpoField(1), SpoAssociation("TnOrder-Customer")] public partial TnCustomer? Customer { get; set; }
    [SpoField(2), SpoSequential] public long Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }
}

/// <summary>A one-to-one reference to the customer.</summary>
[SpoEntity("7a1c3e50-2b4d-4f6a-8c0e-1d2f3a4b5c04")]
public partial class TnPassport : SPOLiteObject<int>
{
    [SpoField(1), SpoAssociation("TnPassport-Customer", Unique = true)] public partial TnCustomer Customer { get; set; }
}

public sealed class TenantSchemaModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [TnCustomer.SpoMetadata, TnTag.SpoMetadata, TnOrder.SpoMetadata, TnPassport.SpoMetadata];
}

/// <summary>One class with a self reference, for the hand-written schemas of the check.</summary>
[SpoEntity("7a1c3e50-2b4d-4f6a-8c0e-1d2f3a4b5c05")]
public partial class TnNode : SPOLiteObject<int>
{
    [SpoField(1), SpoAssociation("TnNode-Parent")] public partial TnNode? Parent { get; set; }
}

public sealed class TenantNodeModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [TnNode.SpoMetadata];
}

/// <summary>A property whose column is the tenant column's name.</summary>
[SpoEntity("7a1c3e50-2b4d-4f6a-8c0e-1d2f3a4b5c06")]
public partial class TnClash : SPOLiteObject<int>
{
    [SpoField(1)] public Guid TenantId { get => field; set => SetPropertyValue(nameof(TenantId), ref field, value); }
}

public sealed class TenantClashModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [TnClash.SpoMetadata];
}

/// <summary>
/// The schema of tenant mode (card P1.F10.3a, D-88): the hidden tenant column first in every table of application rows, keys and
/// foreign keys per tenant, every index led by the tenant column, and a CheckOnly that names a missing piece. Rows are written by raw
/// SQL here; the ObjectSpace stamps and filters the column from card P1.F10.4.
/// </summary>
public abstract class TenantSchemaTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly Guid TenantA = new("0195f3a0-0000-7000-8000-00000000000a");
    private static readonly Guid TenantB = new("0195f3a0-0000-7000-8000-00000000000b");

    private sealed class NoOp : SpoMigration
    {
        protected override void Up(SpoMigrationBuilder m)
        {
        }
    }

    private SpoModel Model<TModule>(bool tenantMode = true, SpoSchemaMode mode = SpoSchemaMode.CreateOrCheck, SpoNamingConvention convention = SpoNamingConvention.None)
        where TModule : ISpoModule, new()
    {
        var builder = new SpoModelBuilder().AddModule<TModule>().UseSchemaMode(mode).UseNamingConvention(convention);
        if (tenantMode)
            builder.UseTenantMode();
        return builder.Build(NewProvider());
    }

    private void Create(SpoModel model)
    {
        using var connection = OpenConnection();
        connection.EnsureSchema(model.Schema, SpoSchemaMode.CreateOrCheck);
    }

    private SpoSchemaMismatchException CheckOnlyFails(SpoModel model)
    {
        using var connection = OpenConnection();
        return Assert.Throws<SpoSchemaMismatchException>(() => connection.EnsureSchema(model.Schema, SpoSchemaMode.CheckOnly));
    }

    // SQLite enforces foreign keys only when the connection switches them on; a raw connection of the tests does not.
    private void Run(string sql) => Db.Execute((NewProvider().Name == "SQLite" ? "PRAGMA foreign_keys = ON; " : string.Empty) + sql);

    private string T(Guid tenant) => Db.GuidLiteral(tenant);

    private void Customer(Guid tenant, int id, string code, int? parent = null) =>
        Run($"INSERT INTO \"TnCustomer\" (\"TenantId\", \"Id\", \"Code\", \"Parent\") VALUES ({T(tenant)}, {id}, '{code}', {(parent is { } p ? p.ToString(System.Globalization.CultureInfo.InvariantCulture) : "NULL")})");

    private void Order(Guid tenant, int id, int? customer, long number) =>
        Run($"INSERT INTO \"TnOrder\" (\"TenantId\", \"Id\", \"Customer\", \"Number\") VALUES ({T(tenant)}, {id}, {(customer is { } c ? c.ToString(System.Globalization.CultureInfo.InvariantCulture) : "NULL")}, {number})");

    // The database's own error: a foreign-key violation names "foreign key" on every provider.
    private static void RefusedByForeignKey(Action insert) =>
        Assert.Contains("foreign key", Assert.ThrowsAny<Exception>(insert).Message, StringComparison.OrdinalIgnoreCase);

    // A duplicate key or unique value: "UNIQUE constraint" (SQLite), "duplicate key" (PostgreSQL, SQL Server).
    private static void RefusedAsDuplicate(Action insert)
    {
        var message = Assert.ThrowsAny<Exception>(insert).Message;
        Assert.True(message.Contains("unique", StringComparison.OrdinalIgnoreCase) || message.Contains("duplicate", StringComparison.OrdinalIgnoreCase), message);
    }

    private long Count(string table) => Convert.ToInt64(Db.Scalar($"SELECT count(*) FROM \"{table}\""), System.Globalization.CultureInfo.InvariantCulture);

    [ConformanceFact]
    public void EveryTableOfApplicationRowsStartsWithTheTenantColumnAndItsKeysLeadWithIt()
    {
        var schema = Model<TenantSchemaModule>().Schema;
        Assert.Equal("TenantId", schema.TenantColumn);

        var customer = schema.Tables.Single(t => t.Name == "TnCustomer");
        Assert.Equal(new SchemaColumn("TenantId", SpoStorageType.Guid, false), customer.Columns[0] with { GuidFormat = SpoGuidFormat.BlobBigEndian });
        Assert.Equal(["TenantId", "Id"], customer.PrimaryKey);
        var parent = Assert.Single(customer.ForeignKeys);
        Assert.Equal(["TenantId", "Parent"], parent.Columns);
        Assert.Equal("TnCustomer", parent.ReferencedTable);
        Assert.Equal(["TenantId", "Id"], parent.ReferencedColumns);
        Assert.Equal("fk_TnCustomer_TenantId_Parent", parent.Name);
        Assert.Equal(["ix_TnCustomer_TenantId_Parent", "ux_TnCustomer_TenantId_Code"], customer.Indexes.Select(i => i.Name));
        Assert.All(customer.Indexes, i => Assert.Equal("TenantId", i.Columns[0]));

        var order = schema.Tables.Single(t => t.Name == "TnOrder");
        Assert.Equal(["TenantId", "Customer"], order.ForeignKeys.Single().Columns);
        Assert.Equal(["ix_TnOrder_TenantId_Customer", "ux_TnOrder_TenantId_Number"], order.Indexes.Select(i => i.Name));
        Assert.Equal(["TenantId", "Number"], order.Indexes[1].Columns);
        Assert.NotNull(order.Indexes[1].Condition); // the number index keeps its condition

        var passport = schema.Tables.Single(t => t.Name == "TnPassport");
        var oneToOne = Assert.Single(passport.Indexes);
        Assert.True(oneToOne.IsUnique);
        Assert.Equal(["TenantId", "Customer"], oneToOne.Columns);

        var link = schema.Tables.Single(t => t.Name == "TnCustomerTags");
        Assert.Equal(["TenantId", "TnCustomer", "TnTag"], link.Columns.Select(c => c.Name));
        Assert.Equal(["TenantId", "TnCustomer", "TnTag"], link.PrimaryKey);
        Assert.Equal([["TenantId", "TnCustomer"], ["TenantId", "TnTag"]], link.ForeignKeys.Select(k => k.Columns));
        Assert.All(link.ForeignKeys, k => Assert.Equal(["TenantId", "Id"], k.ReferencedColumns));
        Assert.Equal(["TenantId", "TnTag"], link.Indexes.Single().Columns);

        var counters = schema.Tables.Single(t => t.Name == "spo_sequence");
        Assert.Equal("TenantId", counters.Columns[0].Name);
        Assert.Equal(["TenantId", "entity_id", "field_no", "series_key"], counters.PrimaryKey);
        Assert.Equal(432, counters.Columns.Single(c => c.Name == "series_key").MaxLength); // 440 without tenant mode
    }

    [ConformanceFact]
    public void TheTenantColumnFollowsTheNamingConvention()
    {
        var schema = Model<TenantSchemaModule>(convention: SpoNamingConvention.SnakeCase).Schema;

        Assert.Equal("tenant_id", schema.TenantColumn);
        Assert.All(schema.Tables, t => Assert.Equal("tenant_id", t.Columns[0].Name));
    }

    [ConformanceFact]
    public void WithoutTenantModeNoTableHasTheColumn()
    {
        var schema = Model<TenantSchemaModule>(tenantMode: false).Schema;

        Assert.Null(schema.TenantColumn);
        Assert.All(schema.Tables, t => Assert.DoesNotContain(t.Columns, c => c.Name == "TenantId"));
        Assert.Equal(["Id"], schema.Tables.Single(t => t.Name == "TnCustomer").PrimaryKey);
    }

    [ConformanceFact]
    public void ThePropertyThatMapsToTheTenantColumnIsRefused()
    {
        var error = Assert.Throws<SpoModelException>(() => Model<TenantClashModule>());
        Assert.Equal(SpoModelException.TenantColumnReserved, error.Code);

        // Without tenant mode the name is free.
        Assert.NotNull(Model<TenantClashModule>(tenantMode: false));
    }

    // P1.F10.3b-2: every provider switches tenant mode in migrations (SQLite since P1.F10.3b-1); a provider that cannot is refused.
    private bool CanSwitch => NewProvider() is Frelis.SPO.Core.Migrations.ITenantSwitchProvider;

    [ConformanceTheory]
    [InlineData(SpoSchemaMode.Migrate)]
    [InlineData(SpoSchemaMode.RequireCurrent)]
    public void TenantModeWithAMigrationModeIsRefusedWhereTheProviderCannotSwitch(SpoSchemaMode mode)
    {
        var error = Record.Exception(() => Model<TenantNodeModule>(mode: mode));
        if (CanSwitch)
            Assert.False(error is SpoModelException { Code: SpoModelException.TenantModeWithMigrations }, error?.Message);
        else
            Assert.Equal(SpoModelException.TenantModeWithMigrations, Assert.IsType<SpoModelException>(error).Code);
    }

    [ConformanceFact]
    public void TenantModeWithARegisteredMigrationIsRefusedWhereTheProviderCannotSwitch()
    {
        var builder = new SpoModelBuilder().AddModule<TenantNodeModule>()
            .UseMigrations([new SpoMigrationRegistration("app", 1, "First", new NoOp(), null, false)]).UseTenantMode();

        if (CanSwitch)
        {
            Assert.NotNull(builder.Build(NewProvider()));
            return;
        }
        var error = Assert.Throws<SpoModelException>(() => builder.Build(NewProvider()));
        Assert.Equal(SpoModelException.TenantModeWithMigrations, error.Code);
    }

    [ConformanceFact]
    public void TheDatabaseRefusesAReferenceToAnotherTenantsRowAndAcceptsANullReference()
    {
        var model = Model<TenantSchemaModule>();
        Create(model);
        Customer(TenantA, 1, "C-1");

        Order(TenantA, 1, 1, 1);
        Order(TenantB, 1, null, 1);
        RefusedByForeignKey(() => Order(TenantB, 2, 1, 2));
        RefusedByForeignKey(() => Customer(TenantB, 5, "C-5", parent: 1));

        Assert.Equal(2, Count("TnOrder"));
        Assert.Equal(1, Count("TnCustomer"));
    }

    [ConformanceFact]
    public void TheSameKeysAndUniqueValuesExistInTwoTenants()
    {
        var model = Model<TenantSchemaModule>();
        Create(model);

        Customer(TenantA, 1, "SAME");
        Customer(TenantB, 1, "SAME");
        Run($"INSERT INTO \"TnTag\" (\"TenantId\", \"Id\", \"Name\") VALUES ({T(TenantA)}, 'red', 'Red')");
        Run($"INSERT INTO \"TnTag\" (\"TenantId\", \"Id\", \"Name\") VALUES ({T(TenantB)}, 'red', 'Red')");
        Run($"INSERT INTO \"TnCustomerTags\" (\"TenantId\", \"TnCustomer\", \"TnTag\") VALUES ({T(TenantB)}, 1, 'red')");
        Order(TenantA, 1, 1, 7);
        Order(TenantB, 1, 1, 7);

        Assert.Equal(2, Count("TnCustomer"));
        Assert.Equal(2, Count("TnTag"));
        Assert.Equal(2, Count("TnOrder"));
        // Within one tenant the key and the unique code still collide.
        RefusedAsDuplicate(() => Customer(TenantA, 1, "OTHER"));
        RefusedAsDuplicate(() => Customer(TenantA, 2, "SAME"));
        RefusedAsDuplicate(() => Order(TenantA, 2, null, 7));
        // A link row across tenants is refused like a reference.
        RefusedByForeignKey(() => Run($"INSERT INTO \"TnCustomerTags\" (\"TenantId\", \"TnCustomer\", \"TnTag\") VALUES ({T(TenantA)}, 2, 'red')"));
    }

    [ConformanceFact]
    public void CheckOnlyPassesOnTheCreatedTenantSchema()
    {
        var model = Model<TenantSchemaModule>();
        Create(model);

        using var connection = OpenConnection();
        connection.EnsureSchema(Model<TenantSchemaModule>(mode: SpoSchemaMode.CheckOnly).Schema, SpoSchemaMode.CheckOnly);
    }

    [ConformanceFact]
    public void CheckOnlyNamesTheMissingTenantColumnAndKey()
    {
        Create(Model<TenantNodeModule>(tenantMode: false));

        var error = CheckOnlyFails(Model<TenantNodeModule>(mode: SpoSchemaMode.CheckOnly));

        Assert.Contains(new SpoSchemaDifference(SpoSchemaMismatchKind.MissingColumn, "TnNode", "TenantId"), error.Differences);
        Assert.Contains(new SpoSchemaDifference(SpoSchemaMismatchKind.KeyDiffers, "TnNode", "TenantId, Id"), error.Differences);
        Assert.Contains(new SpoSchemaDifference(SpoSchemaMismatchKind.ForeignKeyMissing, "TnNode", "TenantId, Parent"), error.Differences);
    }

    [ConformanceFact]
    public void CheckOnlyNamesAForeignKeyWithoutTheTenantColumn()
    {
        // The column, the key and the index are right; the foreign key refers to the Id alone.
        Db.Execute(Db.Ddl("CREATE TABLE \"TnNode\" (\"TenantId\" BLOB NOT NULL, \"Id\" INT32 NOT NULL, \"Parent\" INT32, " +
            "PRIMARY KEY (\"TenantId\", \"Id\"), UNIQUE (\"Id\"), FOREIGN KEY (\"Parent\") REFERENCES \"TnNode\" (\"Id\"))"));
        Db.Execute("CREATE INDEX \"ix_TnNode_TenantId_Parent\" ON \"TnNode\" (\"TenantId\", \"Parent\")");

        var error = CheckOnlyFails(Model<TenantNodeModule>(mode: SpoSchemaMode.CheckOnly));

        Assert.Equal([new SpoSchemaDifference(SpoSchemaMismatchKind.ForeignKeyMissing, "TnNode", "TenantId, Parent")], error.Differences);
        Assert.DoesNotContain("fk_", error.Message, StringComparison.Ordinal);
    }

    [ConformanceFact]
    public void CheckOnlyComparesTheForeignKeyByShapeNotByName()
    {
        Db.Execute(Db.Ddl("CREATE TABLE \"TnNode\" (\"TenantId\" BLOB NOT NULL, \"Id\" INT32 NOT NULL, \"Parent\" INT32, " +
            "PRIMARY KEY (\"TenantId\", \"Id\"), CONSTRAINT \"my_own_name\" FOREIGN KEY (\"TenantId\", \"Parent\") REFERENCES \"TnNode\" (\"TenantId\", \"Id\"))"));
        Db.Execute("CREATE INDEX \"ix_TnNode_TenantId_Parent\" ON \"TnNode\" (\"TenantId\", \"Parent\")");

        using var connection = OpenConnection();
        connection.EnsureSchema(Model<TenantNodeModule>(mode: SpoSchemaMode.CheckOnly).Schema, SpoSchemaMode.CheckOnly);
    }

    [ConformanceFact]
    public void WithoutTenantModeCheckOnlyDoesNotLookAtForeignKeys()
    {
        // The same table without any foreign key passes a model without tenant mode, as before.
        Db.Execute(Db.Ddl("CREATE TABLE \"TnNode\" (\"Id\" INT32 NOT NULL, \"Parent\" INT32, PRIMARY KEY (\"Id\"))"));
        Db.Execute("CREATE INDEX \"ix_TnNode_Parent\" ON \"TnNode\" (\"Parent\")");

        using var connection = OpenConnection();
        connection.EnsureSchema(Model<TenantNodeModule>(tenantMode: false, mode: SpoSchemaMode.CheckOnly).Schema, SpoSchemaMode.CheckOnly);
    }
}
