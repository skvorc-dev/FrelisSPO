using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Provider.SqlServer.Sql;
using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

/// <summary>The CREATE TABLE text of the SQL Server dialect (card P1.F12.5, first part); rendering needs no server.</summary>
public sealed class SqlServerSchemaDdlTests
{
    private static readonly SqlServerDialect Dialect = new("dbo");

    private static readonly SchemaTable Customer = new(
        "Customer",
        [
            new SchemaColumn("Id", SpoStorageType.Guid, IsNullable: false),
            new SchemaColumn("Name", SpoStorageType.String, IsNullable: false),
            new SchemaColumn("Code", SpoStorageType.String, IsNullable: false),
            new SchemaColumn("TaxNumber", SpoStorageType.String, IsNullable: true),
            new SchemaColumn("Balance", SpoStorageType.Decimal, IsNullable: false) { Precision = 18, Scale = 2 },
            new SchemaColumn("Since", SpoStorageType.DateTime, IsNullable: true),
            new SchemaColumn("State", SpoStorageType.Int32, IsNullable: false, EnumFormat: SpoEnumFormat.TextPascalCase,
                EnumMembers: [new SpoEnumMember("Active", 0), new SpoEnumMember("Blocked", 1)]),
        ],
        ["Id"]) { UniqueKeys = [["Code"], ["TaxNumber"]] };

    private static readonly SchemaTable Order = new(
        "Order",
        [
            new SchemaColumn("Id", SpoStorageType.Int64, IsNullable: false),
            new SchemaColumn("CustomerId", SpoStorageType.Guid, IsNullable: false),
            new SchemaColumn("ParentId", SpoStorageType.Int64, IsNullable: true),
        ],
        ["Id"])
    {
        ForeignKeys = [new SchemaForeignKey(["CustomerId"], "Customer", ["Id"]), new SchemaForeignKey(["ParentId"], "Order", ["Id"])],
    };

    [Fact]
    public void ATableHasTypedCollatedColumnsNamedConstraintsAndFilteredIndexesForNullableUniqueKeys() =>
        Assert.Equal(
            "CREATE TABLE [dbo].[Customer] (" +
            "[Id] uniqueidentifier NOT NULL, " +
            "[Name] nvarchar(max) COLLATE Latin1_General_100_BIN2 NOT NULL, " +
            "[Code] nvarchar(450) COLLATE Latin1_General_100_BIN2 NOT NULL, " +
            "[TaxNumber] nvarchar(450) COLLATE Latin1_General_100_BIN2 NULL, " +
            "[Balance] decimal(18,2) NOT NULL, " +
            "[Since] datetime2(6) NULL, " +
            "[State] nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL, " +
            "CONSTRAINT [pk_Customer] PRIMARY KEY CLUSTERED ([Id]), " +
            "CONSTRAINT [ux_Customer_Code] UNIQUE ([Code])); " +
            // Two rows may both have no tax number, as on the other providers; two equal numbers may not exist.
            "CREATE UNIQUE INDEX [ux_Customer_TaxNumber] ON [dbo].[Customer] ([TaxNumber]) WHERE [TaxNumber] IS NOT NULL",
            Dialect.RenderCreateTable(Customer));

    [Fact]
    public void AForeignKeyIsInlinedWhenItsTableExistsAndDeferredOtherwise()
    {
        const string columns = "CREATE TABLE [dbo].[Order] ([Id] bigint NOT NULL, [CustomerId] uniqueidentifier NOT NULL, [ParentId] bigint NULL, " +
            "CONSTRAINT [pk_Order] PRIMARY KEY CLUSTERED ([Id])";
        const string customer = "CONSTRAINT [fk_Order_CustomerId] FOREIGN KEY ([CustomerId]) REFERENCES [dbo].[Customer] ([Id])";
        const string parent = "CONSTRAINT [fk_Order_ParentId] FOREIGN KEY ([ParentId]) REFERENCES [dbo].[Order] ([Id])";

        Assert.Equal($"{columns}, {customer}, {parent})", Dialect.RenderCreateTable(Order));

        // The customer table comes later: its key is added after every table exists; the self-reference stays inline.
        var deferred = new List<string>();
        Assert.Equal($"{columns}, {parent})", Dialect.RenderCreateTable(Order, new HashSet<string>(StringComparer.Ordinal), deferred));
        Assert.Equal([$"ALTER TABLE [dbo].[Order] ADD {customer}"], deferred);

        deferred.Clear();
        Assert.Equal($"{columns}, {customer}, {parent})",
            Dialect.RenderCreateTable(Order, new HashSet<string>(StringComparer.Ordinal) { "Customer" }, deferred));
        Assert.Empty(deferred);
    }

    [Fact]
    public void TheSchemaOfTheProviderQualifiesTheTableAndItsReferences()
    {
        var sql = new SqlServerDialect("sales").RenderCreateTable(Order);

        Assert.StartsWith("CREATE TABLE [sales].[Order] (", sql, StringComparison.Ordinal);
        Assert.Contains("REFERENCES [sales].[Customer] ([Id])", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void ACompositeUniqueKeyWithOneNullableColumnFiltersOnThatColumnOnly()
    {
        var table = new SchemaTable("Slot", [new SchemaColumn("Id", SpoStorageType.Int32, false), new SchemaColumn("Day", SpoStorageType.DateOnly, false),
            new SchemaColumn("Room", SpoStorageType.Int32, true)], ["Id"]) { UniqueKeys = [["Day", "Room"]] };

        Assert.EndsWith("; CREATE UNIQUE INDEX [ux_Slot_Day_Room] ON [dbo].[Slot] ([Day], [Room]) WHERE [Room] IS NOT NULL",
            Dialect.RenderCreateTable(table), StringComparison.Ordinal);
    }

    [Fact]
    public void AConstraintNameAboveTheLimitIsCutWithAStableHashAndStaysUnique()
    {
        var table = new string('T', 100);
        var first = SqlServerDialect.ConstraintName("ux", table, [new string('a', 40)]);
        var second = SqlServerDialect.ConstraintName("ux", table, [new string('a', 39) + "b"]);

        Assert.Equal(128, first.Length);
        Assert.Equal(128, second.Length);
        Assert.NotEqual(first, second);
        Assert.Equal(first, SqlServerDialect.ConstraintName("ux", table, [new string('a', 40)]));
        Assert.Equal("pk_Customer", SqlServerDialect.ConstraintName("pk", "Customer", []));
        Assert.Equal("fk_Order_CustomerId", SqlServerDialect.ConstraintName("fk", "Order", ["CustomerId"]));
        // A name of exactly 128 characters is kept as it is.
        Assert.Equal(128, SqlServerDialect.ConstraintName("pk", new string('T', 125), []).Length);
        Assert.DoesNotContain("_" + new string('T', 9), SqlServerDialect.ConstraintName("pk", new string('T', 125), [])[119..], StringComparison.Ordinal);
    }
}
