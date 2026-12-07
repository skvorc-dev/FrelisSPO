using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Provider.SqlServer;
using Frelis.SPO.Provider.SqlServer.Schema;
using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

/// <summary>Column sizes and index key sizes on SQL Server (card P1.F12.2); none of these tests needs a server.</summary>
public sealed class SqlServerIndexSizeTests
{
    private static SchemaColumn Text(string name) => new(name, SpoStorageType.String, IsNullable: false);

    private static SchemaColumn Of(string name, SpoStorageType type) => new(name, type, IsNullable: false);

    private static SchemaTable Table(IEnumerable<SchemaColumn> columns, IEnumerable<string> key, params string[][] unique) =>
        new("Customer", columns, key) { UniqueKeys = unique };

    private static SpoSqlServerActivationException Refused(SchemaTable table) =>
        Assert.Throws<SpoSqlServerActivationException>(() => SqlServerActivationChecks.CheckModel(new SchemaModel([table])));

    [Fact]
    public void AStringInAKeyAUniqueKeyOrAForeignKeyIs450CharactersAndAnyOtherIsUnbounded()
    {
        var table = new SchemaTable("Order", [Text("Id"), Text("Number"), Text("CustomerId"), Text("Note")], ["Id"])
        {
            UniqueKeys = [["Number"]],
            ForeignKeys = [new SchemaForeignKey(["CustomerId"], "Customer", ["Id"])],
        };

        Assert.Equal(450, SqlServerIndexSizes.StringLength(table, table.Columns[0]));
        Assert.Equal(450, SqlServerIndexSizes.StringLength(table, table.Columns[1]));
        // A foreign key column has the length of the key it refers to; SQL Server requires the two to match.
        Assert.Equal(450, SqlServerIndexSizes.StringLength(table, table.Columns[2]));
        Assert.Null(SqlServerIndexSizes.StringLength(table, table.Columns[3]));
        Assert.Null(SqlServerIndexSizes.KeyBytes(table, table.Columns[3]));
        Assert.Equal(900, SqlServerIndexSizes.KeyBytes(table, table.Columns[0]));
    }

    [Fact]
    public void InTenantModeAKeyStringIs442CharactersSoTheKeyWithTheTenantColumnFits()
    {
        // D-88, card P1.F10.3a: the 16-byte tenant column leads the key; 16 + 2 x 442 = 900 bytes.
        var table = new SchemaTable("Tag", [Of("TenantId", SpoStorageType.Guid), Text("Id"), Text("Note")], ["TenantId", "Id"]) { TenantColumn = "TenantId" };

        Assert.Equal(442, SqlServerIndexSizes.StringLength(table, table.Columns[1]));
        Assert.Null(SqlServerIndexSizes.StringLength(table, table.Columns[2]));
        SqlServerActivationChecks.CheckModel(new SchemaModel([table]));
    }

    [Fact]
    public void InCompanyModeAKeyStringIs434CharactersSoTheUniqueKeyWithBothHiddenColumnsFits()
    {
        // D-156, card P1.F10.5a-1: the unique key (tenant, company, Id) is the target of references; 16 + 16 + 2 x 434 = 900 bytes.
        var owned = new SchemaTable("Tag", [Of("TenantId", SpoStorageType.Guid), Of("CompanyId", SpoStorageType.Guid), Text("Id")], ["TenantId", "Id"])
        {
            TenantColumn = "TenantId",
            CompanyColumn = "CompanyId",
            CompanyMode = true,
            UniqueKeys = [["TenantId", "CompanyId", "Id"]],
        };
        // A shared table of the same model takes the same length, so a reference column has the length of the key it refers to.
        var shared = new SchemaTable("Country", [Of("TenantId", SpoStorageType.Guid), Text("Id")], ["TenantId", "Id"]) { TenantColumn = "TenantId", CompanyMode = true };
        var withoutTenant = new SchemaTable("Unit", [Of("CompanyId", SpoStorageType.Guid), Text("Id")], ["Id"])
        {
            CompanyColumn = "CompanyId",
            CompanyMode = true,
            UniqueKeys = [["CompanyId", "Id"]],
        };

        Assert.Equal(434, SqlServerIndexSizes.StringLength(owned, owned.Columns[2]));
        Assert.Equal(434, SqlServerIndexSizes.StringLength(shared, shared.Columns[1]));
        Assert.Equal(442, SqlServerIndexSizes.StringLength(withoutTenant, withoutTenant.Columns[1]));
        SqlServerActivationChecks.CheckModel(new SchemaModel([owned, shared, withoutTenant]));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheCompanyConformanceModelPassesTheActivationChecks(bool tenantMode) =>
        SqlServerActivationChecks.CheckModel(new SchemaModel(Frelis.SPO.Tests.Golden.GoldenSql.CompanySchemaTables(
            new SqlServerProvider("Server=127.0.0.1,1;Connect Timeout=1"), tenantMode)));

    [Fact]
    public void InTenantModeADeclaredKeyLengthAboveTheLimitIsStillRefused()
    {
        var table = new SchemaTable("Tag", [Of("TenantId", SpoStorageType.Guid), Text("Id") with { MaxLength = 443 }], ["TenantId", "Id"]) { TenantColumn = "TenantId" };

        var ex = Refused(table);
        Assert.Equal((SpoSqlServerActivationKind.IndexKeyTooLarge, "SPO1104"), (ex.Kind, ex.Code));
        Assert.Contains("902", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void InTenantModeALinkTableBetweenTwoStringKeysFitsOnlyWithDeclaredLengths()
    {
        // A link column has the length of the key it refers to (SQL Server requires the same type), so it cannot be shrunk on its own.
        // Without declared lengths both are 442 characters: 16 + 884 + 884 bytes do not fit, and the model is refused, as two
        // unbounded string keys (450 + 450) are refused without tenant mode.
        SchemaTable Link(int? length) => new("AB", [Of("TenantId", SpoStorageType.Guid), Text("A") with { MaxLength = length }, Text("B") with { MaxLength = length }],
            ["TenantId", "A", "B"]) { TenantColumn = "TenantId", ForeignKeys = [new SchemaForeignKey(["TenantId", "A"], "TA", ["TenantId", "Id"]), new SchemaForeignKey(["TenantId", "B"], "TB", ["TenantId", "Id"])] };

        Assert.Equal(442, SqlServerIndexSizes.StringLength(Link(null), Link(null).Columns[1]));
        Assert.Equal((SpoSqlServerActivationKind.IndexKeyTooLarge, "SPO1104"), (Refused(Link(null)).Kind, Refused(Link(null)).Code));
        // 16 + 2 x 2 x 221 = 900: the widest pair of equal declared lengths that fits; one character more does not.
        SqlServerActivationChecks.CheckModel(new SchemaModel([Link(221)]));
        Assert.Equal("SPO1104", Refused(Link(222)).Code);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheTenantConformanceModelPassesTheActivationChecks(bool tenantMode) =>
        SqlServerActivationChecks.CheckModel(new SchemaModel(Frelis.SPO.Tests.Golden.GoldenSql.TenantSchemaTables(
            new SqlServerProvider("Server=127.0.0.1,1;Connect Timeout=1"), tenantMode)));

    [Fact]
    public void InTenantModeTheCounterTableFits()
    {
        var counters = Frelis.SPO.Core.Schema.SequenceTable.Table(null, new SpoStorageFormats(), "TenantId");

        Assert.Equal(432, counters.Columns.Single(c => c.Name == "series_key").MaxLength);
        SqlServerActivationChecks.CheckModel(new SchemaModel([counters]));
    }

    [Theory]
    [InlineData(true, 424)]
    [InlineData(false, 432)]
    public void InCompanyModeTheCounterTableFitsAndOneCharacterMoreDoesNot(bool tenantMode, int length)
    {
        var counters = Frelis.SPO.Core.Schema.SequenceTable.Table(null, new SpoStorageFormats(), tenantMode ? "TenantId" : null, "CompanyId");

        // The company column (16 bytes) leads the key behind the tenant column (16 bytes, when there is one): 900 bytes at the limit.
        Assert.Equal(length, counters.Columns.Single(c => c.Name == "series_key").MaxLength);
        SqlServerActivationChecks.CheckModel(new SchemaModel([counters]));
        var tooLong = new SchemaTable(counters.Name, [.. counters.Columns.Select(c => c.Name == "series_key" ? c with { MaxLength = length + 1 } : c)], counters.PrimaryKey);
        Assert.Equal("SPO1104", Refused(tooLong).Code);
    }

    [Fact]
    public void AnEnumStoredAsTextHasAFixedLengthSoThatAMigrationCreatesTheSameColumn()
    {
        var state = new SchemaColumn("State", SpoStorageType.Int32, IsNullable: false, EnumFormat: SpoEnumFormat.TextPascalCase,
            EnumMembers: [new SpoEnumMember("Open", 0), new SpoEnumMember("InProgress", 1), new SpoEnumMember("Done", 2)]);
        var table = Table([Of("Id", SpoStorageType.Guid), state], ["Id"]);

        Assert.True(SqlServerIndexSizes.IsText(state));
        Assert.Equal(128, SqlServerIndexSizes.StringLength(table, state));
        Assert.Equal(256, SqlServerIndexSizes.KeyBytes(table, state));
        // The same length without the member names, which is all a migration knows.
        var unnamed = state with { EnumMembers = null };
        Assert.Equal(128, SqlServerIndexSizes.StringLength(table, unnamed));

        var tooLong = state with { EnumMembers = [new SpoEnumMember(new string('m', 129), 0)] };
        var ex = Assert.Throws<SpoSqlServerActivationException>(() =>
            SqlServerActivationChecks.CheckModel(new SchemaModel([Table([Of("Id", SpoStorageType.Guid), tooLong], ["Id"])])));
        Assert.Equal((SpoSqlServerActivationKind.EnumNameTooLong, "SPO1106"), (ex.Kind, ex.Code));
        Assert.Contains("'State'", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(SpoStorageType.Guid, 16)]
    [InlineData(SpoStorageType.Boolean, 1)]
    [InlineData(SpoStorageType.Int32, 4)]
    [InlineData(SpoStorageType.Int64, 8)]
    [InlineData(SpoStorageType.Double, 8)]
    [InlineData(SpoStorageType.DateTime, 8)]
    [InlineData(SpoStorageType.DateTimeOffset, 8)]
    [InlineData(SpoStorageType.DateOnly, 3)]
    [InlineData(SpoStorageType.TimeOnly, 5)]
    public void EveryFixedSizeTypeHasItsKeyBytes(SpoStorageType type, int bytes)
    {
        var column = Of("Value", type);

        Assert.Equal(bytes, SqlServerIndexSizes.KeyBytes(Table([column], ["Value"]), column));
    }

    [Fact]
    public void AGuidIsSixteenBytesWhateverFormTheOtherProvidersStoreItIn()
    {
        var column = new SchemaColumn("Id", SpoStorageType.Guid, IsNullable: false, GuidFormat: SpoGuidFormat.TextLower);

        Assert.Equal(16, SqlServerIndexSizes.KeyBytes(Table([column], ["Id"]), column));
    }

    [Theory]
    [InlineData(9, 5)]
    [InlineData(10, 9)]
    [InlineData(19, 9)]
    [InlineData(20, 13)]
    [InlineData(28, 13)]
    public void ADecimalTakesTheBytesOfItsPrecision(int precision, int bytes)
    {
        var column = new SchemaColumn("Total", SpoStorageType.Decimal, IsNullable: false) { Precision = precision, Scale = 2 };

        Assert.Equal(bytes, SqlServerIndexSizes.KeyBytes(Table([column], ["Total"]), column));
    }

    [Fact]
    public void BinaryCannotBePartOfAKey()
    {
        var column = Of("Data", SpoStorageType.Binary);

        Assert.Null(SqlServerIndexSizes.KeyBytes(Table([Of("Id", SpoStorageType.Guid), column], ["Id"]), column));
    }

    [Fact]
    public void ASingleStringKeyAndOrdinaryUniqueKeysFit()
    {
        // 450 characters are exactly the 900 bytes a clustered key may have.
        SqlServerActivationChecks.CheckModel(new SchemaModel([Table([Text("Id"), Text("Name")], ["Id"])]));
        SqlServerActivationChecks.CheckModel(new SchemaModel(
            [Table([Of("Id", SpoStorageType.Guid), Text("Code"), Of("TenantId", SpoStorageType.Guid), Of("Number", SpoStorageType.Int64)], ["Id"],
                ["Code"], ["Code", "TenantId", "Number"], ["TenantId", "Number"])]));
    }

    [Fact]
    public void AStringKeyWithAnotherKeyColumnIsTooWideAndNamesTheColumns()
    {
        var ex = Refused(Table([Text("Code"), Of("TenantId", SpoStorageType.Guid), Text("Name")], ["TenantId", "Code"]));

        Assert.Equal((SpoSqlServerActivationKind.IndexKeyTooLarge, "SPO1104"), (ex.Kind, ex.Code));
        Assert.Contains("'Customer'", ex.Message, StringComparison.Ordinal);
        Assert.Contains("TenantId, Code", ex.Message, StringComparison.Ordinal);
        Assert.Contains("916", ex.Message, StringComparison.Ordinal);
        Assert.Contains("900", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AUniqueKeyOfTwoStringsIsTooWideAndNamesTheColumns()
    {
        var ex = Refused(Table([Of("Id", SpoStorageType.Guid), Text("FirstName"), Text("LastName")], ["Id"], ["FirstName", "LastName"]));

        Assert.Equal("SPO1104", ex.Code);
        Assert.Contains("FirstName, LastName", ex.Message, StringComparison.Ordinal);
        Assert.Contains("1800", ex.Message.Replace(" ", "", StringComparison.Ordinal).Replace(".", "", StringComparison.Ordinal).Replace(",", "", StringComparison.Ordinal), StringComparison.Ordinal);
    }

    [Fact]
    public void AUniqueKeyThatIsExactlyAtTheLimitFits()
    {
        // 900 (a string) + 8 * 100 = 1 700 bytes: the most a non-clustered key may have.
        var columns = new List<SchemaColumn> { Of("Id", SpoStorageType.Guid), Text("Code") };
        var unique = new List<string> { "Code" };
        for (var i = 0; i < 100; i++)
        {
            columns.Add(Of("N" + i, SpoStorageType.Int64));
            unique.Add("N" + i);
        }
        SqlServerActivationChecks.CheckModel(new SchemaModel([Table(columns, ["Id"], [.. unique])]));

        columns.Add(Of("Flag", SpoStorageType.Boolean));
        unique.Add("Flag");
        Assert.Equal("SPO1104", Refused(Table(columns, ["Id"], [.. unique])).Code);
    }

    [Fact]
    public void AModelWithATooWideKeyCreatesNothing()
    {
        // The same check runs before a missing database is created (the server test of P1.F12.1 covers that path for a decimal).
        var table = Table([Text("A"), Text("B")], ["A", "B"]);

        Assert.Throws<SpoSqlServerActivationException>(() => SqlServerIndexSizes.Check(new SchemaModel([table])));
    }

    // ---- declared lengths (card P1.F8.8) ----

    private static SchemaTable Lengths() => new("T",
        [
            new SchemaColumn("Id", SpoStorageType.String, false) { MaxLength = 20 },
            new SchemaColumn("Name", SpoStorageType.String, false) { MaxLength = 40 },
            new SchemaColumn("Body", SpoStorageType.String, true) { MaxLength = 5000 },
            new SchemaColumn("Note", SpoStorageType.String, true),
            new SchemaColumn("Other", SpoStorageType.String, false),
        ], ["Id"]) { UniqueKeys = [["Other"]] };

    [Fact]
    public void ADeclaredLengthIsTheColumnsLengthUpToFourThousandAndMaxAbove()
    {
        var table = Lengths();
        int? Length(string name) => SqlServerIndexSizes.StringLength(table, table.Columns.Single(c => c.Name == name));

        // A key with a declared length has that length, not the 450 of a key without one; a unique key without one keeps 450.
        Assert.Equal((20, 40, null, null, 450), (Length("Id"), Length("Name"), Length("Body"), Length("Note"), Length("Other")));
        SqlServerIndexSizes.Check(new SchemaModel([table]));
        Assert.Contains("[Id] nvarchar(20) COLLATE", new Frelis.SPO.Provider.SqlServer.Sql.SqlServerDialect("dbo").RenderCreateTable(table), StringComparison.Ordinal);
        Assert.Contains("[Body] nvarchar(max) COLLATE", new Frelis.SPO.Provider.SqlServer.Sql.SqlServerDialect("dbo").RenderCreateTable(table), StringComparison.Ordinal);
    }

    [Fact]
    public void AKeyDeclaredTooLongForAnIndexIsRefusedAndTwoShortStringKeysFitALinkTable()
    {
        var wide = new SchemaTable("T", [new SchemaColumn("Id", SpoStorageType.String, false) { MaxLength = 451 }], ["Id"]);
        Assert.Equal(SpoSqlServerActivationKind.IndexKeyTooLarge, Assert.Throws<SpoSqlServerActivationException>(() => SqlServerIndexSizes.Check(new SchemaModel([wide]))).Kind);
        var unindexable = new SchemaTable("T", [new SchemaColumn("Id", SpoStorageType.String, false) { MaxLength = 5000 }], ["Id"]);
        Assert.Throws<SpoSqlServerActivationException>(() => SqlServerIndexSizes.Check(new SchemaModel([unindexable])));

        // The pair of a link table: two string keys of 100 characters are 400 bytes, well inside a clustered key.
        var link = new SchemaTable("L", [new SchemaColumn("A", SpoStorageType.String, false) { MaxLength = 100 }, new SchemaColumn("B", SpoStorageType.String, false) { MaxLength = 100 }], ["A", "B"]);
        SqlServerIndexSizes.Check(new SchemaModel([link]));
    }

    [Fact]
    public void ABoundedColumnChecksTheLengthAndOnlyAKeyColumnAlsoRefusesATrailingSpace()
    {
        var table = Lengths();
        SchemaColumn Column(string name) => table.Columns.Single(c => c.Name == name);
        int Length(string name) => Frelis.SPO.Provider.SqlServer.Data.SqlServerParameters.TextLength(table, Column(name));

        // Positive: compared as a key. Negative: bounded by a declared length only. Zero: nvarchar(max).
        Assert.Equal((20, -40, 0, 0, 450), (Length("Id"), Length("Name"), Length("Body"), Length("Note"), Length("Other")));

        string Checked(string name, string value) => Frelis.SPO.Provider.SqlServer.Data.SqlServerParameters.Checked(value, "T", Column(name), Length(name));
        Assert.Equal(new string('a', 40), Checked("Name", new string('a', 40)));
        Assert.Equal("SPO1077", Assert.Throws<Frelis.SPO.Core.Data.SpoValueException>(() => Checked("Name", new string('a', 41))).Code);
        Assert.Equal("ends in a space ", Checked("Name", "ends in a space "));
        Assert.Equal("SPO1105", Assert.Throws<Frelis.SPO.Core.Data.SpoValueException>(() => Checked("Id", "a ")).Code);
        Assert.Equal("SPO1077", Assert.Throws<Frelis.SPO.Core.Data.SpoValueException>(() => Checked("Id", new string('a', 21))).Code);
        Assert.Equal(new string('a', 9000), Checked("Body", new string('a', 9000)));
    }

    [Fact]
    public void AValueToLookUpThatIsLongerThanItsColumnIsNotCutToTheColumnsSize()
    {
        var table = Lengths();
        var id = table.Columns[0];
        var fits = Frelis.SPO.Provider.SqlServer.Data.SqlServerParameters.FromValue("@p0", new Frelis.SPO.Provider.SqlServer.Data.SqlServerBound(id, "12345", 20));
        var longer = Frelis.SPO.Provider.SqlServer.Data.SqlServerParameters.FromValue("@p0", new Frelis.SPO.Provider.SqlServer.Data.SqlServerBound(id, new string('k', 25), 20));

        // The driver cuts a value to the parameter's size: with the column's size a longer key would match the key it starts with.
        Assert.Equal(20, fits.Size);
        Assert.Equal(-1, longer.Size);
        Assert.Equal(new string('k', 25), longer.Value);
    }
}
