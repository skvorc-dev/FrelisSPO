using System.Text.RegularExpressions;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Core.Schema;
using Frelis.SPO.Provider.SqlServer.Migrations;
using Frelis.SPO.Provider.SqlServer.Sql;
using Frelis.SPO.Tests.Golden;
using Xunit;

namespace Frelis.SPO.Tests.SqlServer.Golden;

/// <summary>
/// Server-free golden and key-order tests of SQL Server company switch DDL (D-159, card P1.F10.5c-2): feeds catalog shapes directly
/// into <see cref="SqlServerCompanySwitch"/> so foreign-key targets and key creation order are verified without a database server.
/// </summary>
public sealed partial class SqlServerCompanySwitchGoldenTests
{
    private static readonly SqlServerDialect Dialect = new("dbo");
    private static readonly Guid CompanyA = new("0195f3a0-0000-7000-8000-0000000000ca");
    private static readonly Guid OrderEntity = new("7a1c3e50-2b4d-4f6a-8c0e-1d2f3a4b5d04");
    private const string Company = "CompanyId";
    private const string Tenant = "TenantId";

    [Theory]
    [InlineData(false, "company-switch-mark")]
    [InlineData(true, "company-switch-mark-tenant")]
    public void MarkingCompanyOwnedTablesMatchesGoldenDdlAndSatisfiesKeyOrder(bool tenantMode, string goldenName)
    {
        var (switched, externalOwned, sequence) = SharedCatalog(tenantMode);
        var operation = MarkOperation();

        var statements = SqlServerCompanySwitch.BuildSwitchStatements(
            operation, switched, [], Dialect, null, tenantMode ? Tenant : null, externalOwned, sequence);

        GoldenSql.VerifyText(goldenName, string.Join("\n", statements));
        AssertValidKeyAndForeignKeyOrder(switched, [], statements, ExternalSharedKeys(tenantMode));

        // Shared reference to CoCountry stays untouched; owned references target ([TenantId,] CompanyId, Id).
        Assert.DoesNotContain(statements, static s => s.Contains("[CoCountry]", StringComparison.Ordinal));
        var expectedTarget = tenantMode ? "([TenantId], [CompanyId], [Id])" : "([CompanyId], [Id])";
        Assert.Contains(statements, s => s.Contains("REFERENCES [dbo].[CoCustomer] " + expectedTarget, StringComparison.Ordinal));
        Assert.Contains(statements, s => s.Contains("REFERENCES [dbo].[CoTag] " + expectedTarget, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false, "company-switch-unmark")]
    [InlineData(true, "company-switch-unmark-tenant")]
    public void UnmarkingCompanyOwnedTablesMatchesGoldenDdlAndSatisfiesKeyOrder(bool tenantMode, string goldenName)
    {
        var (switched, externalOwned, sequence) = OwnedCatalog(tenantMode);
        var operation = UnmarkOperation();

        var statements = SqlServerCompanySwitch.BuildSwitchStatements(
            operation, switched, [], Dialect, null, tenantMode ? Tenant : null, externalOwned, sequence);

        GoldenSql.VerifyText(goldenName, string.Join("\n", statements));
        AssertValidKeyAndForeignKeyOrder(switched, [], statements, ExternalSharedKeys(tenantMode));

        Assert.DoesNotContain(statements, static s => s.Contains("[CoCountry]", StringComparison.Ordinal));
        var expectedTarget = tenantMode ? "([TenantId], [Id])" : "([Id])";
        Assert.Contains(statements, s => s.Contains("REFERENCES [dbo].[CoCustomer] " + expectedTarget, StringComparison.Ordinal));
    }

    [Fact]
    public void MarkingAClassReferencedByAnOwnedTableOutsideTheListsMatchesGoldenDdlAndSatisfiesKeyOrder()
    {
        var customer = new TenantSwitchPlan.Table(
            "CoCustomer",
            ["Id", "Code"],
            new("pk_CoCustomer", ["Id"], Clustered: true),
            [],
            [new("ux_CoCustomer_Code", ["Code"], true, null)],
            [],
            ["CoOrder"]);
        var tag = new TenantSwitchPlan.Table(
            "CoTag",
            ["Id", "Name"],
            new("pk_CoTag", ["Id"], Clustered: true),
            [],
            [],
            [],
            []);
        var order = new TenantSwitchPlan.Table(
            "CoOrder",
            [Company, "Id", "Customer", "Number"],
            new("pk_CoOrder", ["Id"], Clustered: true),
            [new("ux_CoOrder_CompanyId_Id", [Company, "Id"])],
            [
                new("ix_CoOrder_Customer", ["Customer"], false, null),
                new("ux_CoOrder_CompanyId_Number", [Company, "Number"], true, null),
            ],
            [new("fk_CoOrder_Customer", ["Customer"], "CoCustomer", ["Id"])],
            []);
        var operation = One(m => m.MarkCompanyOwned(CompanyA, Company, ["CoCustomer", "CoTag"], [], []));

        var statements = SqlServerCompanySwitch.BuildSwitchStatements(
            operation, [customer, tag], [order], Dialect, null, null, static _ => false);

        GoldenSql.VerifyText("company-switch-referring", string.Join("\n", statements));
        AssertValidKeyAndForeignKeyOrder([customer, tag], [order], statements, new Dictionary<string, HashSet<string>>(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(false, true, "company-switch-enable-counter")]
    [InlineData(true, true, "company-switch-enable-counter-tenant")]
    [InlineData(false, false, "company-switch-disable-counter")]
    [InlineData(true, false, "company-switch-disable-counter-tenant")]
    public void SwitchingCounterTableMatchesGoldenDdl(bool tenantMode, bool enable, string goldenName)
    {
        var table = SequenceCatalog(tenantMode, hasCompany: !enable);
        var operation = enable ? One(m => m.EnableCompanyMode(Company)) : One(m => m.DisableCompanyMode(Company));

        var statements = SqlServerCompanySwitch.BuildCounterStatements(operation, table, Dialect, tenantMode ? Tenant : null);

        GoldenSql.VerifyText(goldenName, string.Join("\n", statements));
    }

    [Theory]
    [InlineData(false, true, 450, 442, "company-switch-mark-key-length")]
    [InlineData(true, true, 442, 434, "company-switch-mark-key-length-tenant")]
    [InlineData(false, false, 442, 450, "company-switch-unmark-key-length")]
    public void KeyLengthChangeMatchesGoldenDdlAndSatisfiesKeyOrder(bool tenantMode, bool mark, int fromLength, int toLength, string goldenName)
    {
        string[] tLead = tenantMode ? [Tenant] : [];
        string[] lead = mark ? tLead : [.. tLead, Company];
        string[] pkCols = [.. tLead, "Id"];
        var label = new TenantSwitchPlan.Table(
            "CoLabel",
            [.. lead, "Id", "Declared"],
            new("pk_CoLabel", pkCols, Clustered: true),
            mark ? [] : [new(tenantMode ? "ux_CoLabel_TenantId_CompanyId_Id" : "ux_CoLabel_CompanyId_Id", [.. tLead, Company, "Id"])],
            [new(mark ? (tenantMode ? "ix_CoLabel_TenantId_Declared" : "ix_CoLabel_Declared") : (tenantMode ? "ix_CoLabel_TenantId_CompanyId_Declared" : "ix_CoLabel_CompanyId_Declared"),
                [.. lead, "Declared"], false, null)],
            [],
            []);
        var operation = mark
            ? One(m => m.MarkCompanyOwned(CompanyA, Company, ["CoLabel"], [], []))
            : One(m => m.UnmarkCompanyOwned(Company, ["CoLabel"], [], []));
        var lengthChange = new SqlServerCompanySwitch.LengthChange(
            "CoLabel",
            new SqlServerTenantSwitch.Column("Id", "nvarchar", fromLength, false, "Latin1_General_100_BIN2"),
            toLength);

        var statements = SqlServerCompanySwitch.BuildSwitchStatements(
            operation, [label], [], Dialect, null, tenantMode ? Tenant : null, static _ => false, null, [lengthChange]);

        GoldenSql.VerifyText(goldenName, string.Join("\n", statements));
        AssertValidKeyAndForeignKeyOrder([label], [], statements, new Dictionary<string, HashSet<string>>(StringComparer.Ordinal));
        Assert.Contains(statements, s => s.Contains($"ALTER COLUMN [Id] nvarchar({toLength})", StringComparison.Ordinal));
    }

    [Fact]
    public void ResizingSharedTableKeyTextMatchesGoldenDdlAndSatisfiesKeyOrder()
    {
        var shared = new TenantSwitchPlan.Table(
            "CoShared",
            ["Id", "Name"],
            new("pk_CoShared", ["Id"], Clustered: true),
            [],
            [],
            [],
            ["CoChild"]);
        var child = new TenantSwitchPlan.Table(
            "CoChild",
            ["Id", "Shared"],
            new("pk_CoChild", ["Id"], Clustered: true),
            [],
            [new("ix_CoChild_Shared", ["Shared"], false, null)],
            [new("fk_CoChild_Shared", ["Shared"], "CoShared", ["Id"])],
            []);
        var changes = new[]
        {
            new SqlServerCompanySwitch.LengthChange("CoShared", new SqlServerTenantSwitch.Column("Id", "nvarchar", 450, false, "Latin1_General_100_BIN2"), 442),
            new SqlServerCompanySwitch.LengthChange("CoChild", new SqlServerTenantSwitch.Column("Shared", "nvarchar", 450, true, "Latin1_General_100_BIN2"), 442),
        };

        var statements = SqlServerCompanySwitch.BuildResizeStatements([shared, child], changes, Dialect, nameof(SpoMigrationOperationKind.EnableCompanyMode));

        GoldenSql.VerifyText("company-switch-resize-shared", string.Join("\n", statements));
        AssertValidKeyAndForeignKeyOrder([shared, child], [], statements, new Dictionary<string, HashSet<string>>(StringComparer.Ordinal));
    }

    [Fact]
    public void InvalidCatalogShapesFailClosedWithSpo1152()
    {
        var customer = new TenantSwitchPlan.Table("CoCustomer", ["Id"], new("pk_CoCustomer", ["Id"], Clustered: true), [], [], [], ["SharedRef"]);
        var sharedRef = new TenantSwitchPlan.Table(
            "SharedRef",
            ["Id", "Customer"],
            new("pk_SharedRef", ["Id"], Clustered: true),
            [],
            [],
            [new("fk_SharedRef_Customer", ["Customer"], "CoCustomer", ["Id"])],
            []);

        // Shared table outside the lists referring to a marked table.
        var ex1 = Assert.Throws<SpoMigrationOperationException>(() => SqlServerCompanySwitch.BuildSwitchStatements(
            One(m => m.MarkCompanyOwned(CompanyA, Company, ["CoCustomer"], [], [])),
            [customer], [sharedRef], Dialect, null, null, static _ => false));
        Assert.Equal(SpoMigrationOperationException.TableNotConvertibleCode, ex1.Code);

        // Unmarking a table that keeps a reference to a table staying company-owned.
        var ownedOrder = new TenantSwitchPlan.Table(
            "CoOrder",
            [Company, "Id", "Customer"],
            new("pk_CoOrder", ["Id"], Clustered: true),
            [new("ux_CoOrder_CompanyId_Id", [Company, "Id"])],
            [],
            [new("fk_CoOrder_CompanyId_Customer", [Company, "Customer"], "CoCustomer", [Company, "Id"])],
            []);
        var ex2 = Assert.Throws<SpoMigrationOperationException>(() => SqlServerCompanySwitch.BuildSwitchStatements(
            One(m => m.UnmarkCompanyOwned(Company, ["CoOrder"], [], [])),
            [ownedOrder], [], Dialect, null, null, static t => t == "CoCustomer"));
        Assert.Equal(SpoMigrationOperationException.TableNotConvertibleCode, ex2.Code);

        // Marking a table that already has CompanyId.
        var ex3 = Assert.Throws<SpoMigrationOperationException>(() => SqlServerCompanySwitch.BuildSwitchStatements(
            One(m => m.MarkCompanyOwned(CompanyA, Company, ["CoOrder"], [], [])),
            [ownedOrder], [], Dialect, null, null, static _ => false));
        Assert.Equal(SpoMigrationOperationException.TableNotConvertibleCode, ex3.Code);

        // Moving counters when spo_sequence lacks CompanyId.
        var plainSeq = SequenceCatalog(tenantMode: false, hasCompany: false);
        var ex4 = Assert.Throws<SpoMigrationOperationException>(() => SqlServerCompanySwitch.BuildSwitchStatements(
            One(m => m.MarkCompanyOwned(CompanyA, Company, ["CoCustomer"], [], [OrderEntity])),
            [new TenantSwitchPlan.Table("CoCustomer", ["Id"], new("pk_CoCustomer", ["Id"], Clustered: true), [], [], [], [])],
            [], Dialect, null, null, static _ => false, plainSeq));
        Assert.Equal(SpoMigrationOperationException.TableNotConvertibleCode, ex4.Code);

        // Hostile identifier in catalog.
        var hostile = new TenantSwitchPlan.Table("CoCustomer", ["Id]; DROP TABLE x; --"], new("pk_CoCustomer", ["Id"], Clustered: true), [], [], [], []);
        var ex5 = Assert.Throws<SpoMigrationOperationException>(() => SqlServerCompanySwitch.BuildSwitchStatements(
            One(m => m.MarkCompanyOwned(CompanyA, Company, ["CoCustomer"], [], [])),
            [hostile], [], Dialect, null, null, static _ => false));
        Assert.Equal(SpoMigrationOperationException.TableNotConvertibleCode, ex5.Code);
    }

    [Theory]
    [InlineData("Latin1_General_100_BIN2; DROP TABLE x")]
    [InlineData("Latin1_General_100_BIN2'")]
    [InlineData("Latin1_General_100_BIN2 -- comment")]
    [InlineData("Latin1 General")]
    [InlineData("")]
    public void HostileCatalogCollationFailsClosedWithSpo1152AndNeverRepeatsTheValue(string collation)
    {
        var table = new TenantSwitchPlan.Table("CoItem", ["Id"], new("pk_CoItem", ["Id"], Clustered: true), [], [], [], []);
        var lengthChange = new SqlServerCompanySwitch.LengthChange("CoItem", new SqlServerTenantSwitch.Column("Id", "nvarchar", 450, false, collation), 442);

        var switchEx = Assert.Throws<SpoMigrationOperationException>(() => SqlServerCompanySwitch.BuildSwitchStatements(
            One(m => m.MarkCompanyOwned(CompanyA, Company, ["CoItem"], [], [])),
            [table], [], Dialect, null, null, static _ => false, lengthChanges: [lengthChange]));
        var resizeEx = Assert.Throws<SpoMigrationOperationException>(() => SqlServerCompanySwitch.BuildResizeStatements(
            [table], [lengthChange], Dialect, nameof(SpoMigrationOperationKind.EnableCompanyMode)));
        var counterEx = Assert.Throws<SpoMigrationOperationException>(() => SqlServerCompanySwitch.BuildCounterStatements(
            One(m => m.EnableCompanyMode(Company)),
            SequenceCatalog(tenantMode: false, hasCompany: false), Dialect, null, collation));

        foreach (var (ex, expectedTable, expectedColumn) in new[]
        {
            (switchEx, "CoItem", "Id"),
            (resizeEx, "CoItem", "Id"),
            (counterEx, SequenceTable.Name, SequenceTable.Key),
        })
        {
            Assert.Equal(SpoMigrationOperationException.TableNotConvertibleCode, ex.Code);
            Assert.Equal(expectedTable, ex.Table);
            Assert.Equal(expectedColumn, ex.Column);
            Assert.Contains(expectedTable, ex.Message, StringComparison.Ordinal);
            Assert.Contains(expectedColumn, ex.Message, StringComparison.Ordinal);
            if (collation.Length > 0)
                Assert.DoesNotContain(collation, ex.Message, StringComparison.Ordinal);
        }
    }

    private static SpoMigrationOperation MarkOperation() =>
        One(m => m.MarkCompanyOwned(CompanyA, Company, ["CoCustomer", "CoTag", "CoOrder", "CoBranch"], ["CoCustomerTags"], [OrderEntity]));

    private static SpoMigrationOperation UnmarkOperation() =>
        One(m => m.UnmarkCompanyOwned(Company, ["CoCustomer", "CoTag", "CoOrder", "CoBranch"], ["CoCustomerTags"], [OrderEntity]));

    private static SpoMigrationOperation One(Action<SpoMigrationBuilder> up)
    {
        var migration = new InlineMigration(up);
        return Assert.Single(migration.GetOperations());
    }

    private sealed class InlineMigration(Action<SpoMigrationBuilder> up) : SpoMigration
    {
        protected override void Up(SpoMigrationBuilder m) => up(m);
    }

    private static (List<TenantSwitchPlan.Table> Switched, Func<string, bool> ExternalOwned, TenantSwitchPlan.Table Sequence) SharedCatalog(bool tenantMode)
    {
        string[] lead = tenantMode ? [Tenant] : [];
        string[] idKey = [.. lead, "Id"];
        var customer = new TenantSwitchPlan.Table(
            "CoCustomer",
            [.. lead, "Id", "Code", "Parent", "Country"],
            new("pk_CoCustomer", idKey, Clustered: true),
            [],
            [
                new(tenantMode ? "ix_CoCustomer_TenantId_Country" : "ix_CoCustomer_Country", [.. lead, "Country"], false, null),
                new(tenantMode ? "ix_CoCustomer_TenantId_Parent" : "ix_CoCustomer_Parent", [.. lead, "Parent"], false, null),
                new(tenantMode ? "ux_CoCustomer_TenantId_Code" : "ux_CoCustomer_Code", [.. lead, "Code"], true, null),
            ],
            [
                new(tenantMode ? "fk_CoCustomer_TenantId_Country" : "fk_CoCustomer_Country", [.. lead, "Country"], "CoCountry", idKey),
                new(tenantMode ? "fk_CoCustomer_TenantId_Parent" : "fk_CoCustomer_Parent", [.. lead, "Parent"], "CoCustomer", idKey),
            ],
            ["CoCustomerTags", "CoOrder"]);
        var tag = new TenantSwitchPlan.Table(
            "CoTag",
            [.. lead, "Id", "Name"],
            new("pk_CoTag", idKey, Clustered: true),
            [],
            [],
            [],
            ["CoCustomerTags"]);
        var order = new TenantSwitchPlan.Table(
            "CoOrder",
            [.. lead, "Id", "Customer", "Number"],
            new("pk_CoOrder", idKey, Clustered: true),
            [],
            [
                new(tenantMode ? "ix_CoOrder_TenantId_Customer" : "ix_CoOrder_Customer", [.. lead, "Customer"], false, null),
                new(tenantMode ? "ux_CoOrder_TenantId_Number" : "ux_CoOrder_Number", [.. lead, "Number"], true, null),
            ],
            [new(tenantMode ? "fk_CoOrder_TenantId_Customer" : "fk_CoOrder_Customer", [.. lead, "Customer"], "CoCustomer", idKey)],
            []);
        var branch = new TenantSwitchPlan.Table(
            "CoBranch",
            [.. lead, "Id", "Country"],
            new("pk_CoBranch", idKey, Clustered: true),
            [],
            [new(tenantMode ? "ux_CoBranch_TenantId_Country" : "ux_CoBranch_Country", [.. lead, "Country"], true, "([Country] IS NOT NULL)")],
            [new(tenantMode ? "fk_CoBranch_TenantId_Country" : "fk_CoBranch_Country", [.. lead, "Country"], "CoCountry", idKey)],
            []);
        var link = new TenantSwitchPlan.Table(
            "CoCustomerTags",
            [.. lead, "CoCustomer", "CoTag"],
            new("pk_CoCustomerTags", [.. lead, "CoCustomer", "CoTag"], Clustered: true),
            [],
            [new(tenantMode ? "ix_CoCustomerTags_TenantId_CoTag" : "ix_CoCustomerTags_CoTag", [.. lead, "CoTag"], false, null)],
            [
                new(tenantMode ? "fk_CoCustomerTags_TenantId_CoCustomer" : "fk_CoCustomerTags_CoCustomer", [.. lead, "CoCustomer"], "CoCustomer", idKey),
                new(tenantMode ? "fk_CoCustomerTags_TenantId_CoTag" : "fk_CoCustomerTags_CoTag", [.. lead, "CoTag"], "CoTag", idKey),
            ],
            []);
        return ([customer, tag, order, branch, link], static _ => false, SequenceCatalog(tenantMode, hasCompany: true));
    }

    private static (List<TenantSwitchPlan.Table> Switched, Func<string, bool> ExternalOwned, TenantSwitchPlan.Table Sequence) OwnedCatalog(bool tenantMode)
    {
        string[] tLead = tenantMode ? [Tenant] : [];
        string[] tcLead = [.. tLead, Company];
        string[] idKey = [.. tLead, "Id"];
        string[] coKey = [.. tcLead, "Id"];
        var customer = new TenantSwitchPlan.Table(
            "CoCustomer",
            [.. tcLead, "Id", "Code", "Parent", "Country"],
            new("pk_CoCustomer", idKey, Clustered: true),
            [new(tenantMode ? "ux_CoCustomer_TenantId_CompanyId_Id" : "ux_CoCustomer_CompanyId_Id", coKey)],
            [
                new(tenantMode ? "ix_CoCustomer_TenantId_CompanyId_Parent" : "ix_CoCustomer_CompanyId_Parent", [.. tcLead, "Parent"], false, null),
                new(tenantMode ? "ix_CoCustomer_TenantId_Country" : "ix_CoCustomer_Country", [.. tLead, "Country"], false, null),
                new(tenantMode ? "ux_CoCustomer_TenantId_CompanyId_Code" : "ux_CoCustomer_CompanyId_Code", [.. tcLead, "Code"], true, null),
            ],
            [
                new(tenantMode ? "fk_CoCustomer_TenantId_CompanyId_Parent" : "fk_CoCustomer_CompanyId_Parent", [.. tcLead, "Parent"], "CoCustomer", coKey),
                new(tenantMode ? "fk_CoCustomer_TenantId_Country" : "fk_CoCustomer_Country", [.. tLead, "Country"], "CoCountry", idKey),
            ],
            ["CoCustomerTags", "CoOrder"]);
        var tag = new TenantSwitchPlan.Table(
            "CoTag",
            [.. tcLead, "Id", "Name"],
            new("pk_CoTag", idKey, Clustered: true),
            [new(tenantMode ? "ux_CoTag_TenantId_CompanyId_Id" : "ux_CoTag_CompanyId_Id", coKey)],
            [],
            [],
            ["CoCustomerTags"]);
        var order = new TenantSwitchPlan.Table(
            "CoOrder",
            [.. tcLead, "Id", "Customer", "Number"],
            new("pk_CoOrder", idKey, Clustered: true),
            [new(tenantMode ? "ux_CoOrder_TenantId_CompanyId_Id" : "ux_CoOrder_CompanyId_Id", coKey)],
            [
                new(tenantMode ? "ix_CoOrder_TenantId_CompanyId_Customer" : "ix_CoOrder_CompanyId_Customer", [.. tcLead, "Customer"], false, null),
                new(tenantMode ? "ux_CoOrder_TenantId_CompanyId_Number" : "ux_CoOrder_CompanyId_Number", [.. tcLead, "Number"], true, null),
            ],
            [new(tenantMode ? "fk_CoOrder_TenantId_CompanyId_Customer" : "fk_CoOrder_CompanyId_Customer", [.. tcLead, "Customer"], "CoCustomer", coKey)],
            []);
        var branch = new TenantSwitchPlan.Table(
            "CoBranch",
            [.. tcLead, "Id", "Country"],
            new("pk_CoBranch", idKey, Clustered: true),
            [new(tenantMode ? "ux_CoBranch_TenantId_CompanyId_Id" : "ux_CoBranch_CompanyId_Id", coKey)],
            [new(tenantMode ? "ux_CoBranch_TenantId_CompanyId_Country" : "ux_CoBranch_CompanyId_Country", [.. tcLead, "Country"], true, "([Country] IS NOT NULL)")],
            [new(tenantMode ? "fk_CoBranch_TenantId_Country" : "fk_CoBranch_Country", [.. tLead, "Country"], "CoCountry", idKey)],
            []);
        var link = new TenantSwitchPlan.Table(
            "CoCustomerTags",
            [.. tcLead, "CoCustomer", "CoTag"],
            new("pk_CoCustomerTags", [.. tcLead, "CoCustomer", "CoTag"], Clustered: true),
            [],
            [new(tenantMode ? "ix_CoCustomerTags_TenantId_CompanyId_CoTag" : "ix_CoCustomerTags_CompanyId_CoTag", [.. tcLead, "CoTag"], false, null)],
            [
                new(tenantMode ? "fk_CoCustomerTags_TenantId_CompanyId_CoCustomer" : "fk_CoCustomerTags_CompanyId_CoCustomer", [.. tcLead, "CoCustomer"], "CoCustomer", coKey),
                new(tenantMode ? "fk_CoCustomerTags_TenantId_CompanyId_CoTag" : "fk_CoCustomerTags_CompanyId_CoTag", [.. tcLead, "CoTag"], "CoTag", coKey),
            ],
            []);
        return ([customer, tag, order, branch, link], static _ => false, SequenceCatalog(tenantMode, hasCompany: true));
    }

    private static TenantSwitchPlan.Table SequenceCatalog(bool tenantMode, bool hasCompany)
    {
        List<string> lead = [.. (tenantMode ? new[] { Tenant } : []), .. (hasCompany ? new[] { Company } : [])];
        return new TenantSwitchPlan.Table(
            SequenceTable.Name,
            [.. lead, SequenceTable.EntityId, SequenceTable.FieldNumber, SequenceTable.Key, SequenceTable.NextValue],
            new("pk_" + SequenceTable.Name, [.. lead, SequenceTable.EntityId, SequenceTable.FieldNumber, SequenceTable.Key], Clustered: true),
            [],
            [],
            [],
            []);
    }

    private static Dictionary<string, HashSet<string>> ExternalSharedKeys(bool tenantMode) =>
        new(StringComparer.Ordinal) { ["CoCountry"] = [tenantMode ? "TenantId,Id" : "Id"] };

    // Simulates SQL Server key/FK rules on the emitted statements: every ADD FOREIGN KEY must target an existing PK or UNIQUE key,
    // and no PK or UNIQUE key may be dropped while an active foreign key still targets it.
    private static void AssertValidKeyAndForeignKeyOrder(
        IReadOnlyList<TenantSwitchPlan.Table> switched,
        IReadOnlyList<TenantSwitchPlan.Table> others,
        IReadOnlyList<string> statements,
        Dictionary<string, HashSet<string>> externalKeys)
    {
        var keysByTable = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        var activeFks = new Dictionary<(string Table, string Name), (string TargetTable, string TargetCols)>();
        foreach (var (table, cols) in externalKeys)
            keysByTable[table] = cols.ToDictionary(c => "ext:" + c, c => c, StringComparer.Ordinal);
        foreach (var table in switched.Concat(others))
        {
            var keys = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [table.PrimaryKey.Name] = Join(table.PrimaryKey.Columns),
            };
            foreach (var u in table.Uniques)
                keys[u.Name] = Join(u.Columns);
            keysByTable[table.Name] = keys;
            foreach (var fk in table.ForeignKeys)
                activeFks[(table.Name, fk.Name)] = (fk.ReferencedTable, Join(fk.ReferencedColumns));
        }

        foreach (var sql in statements)
        {
            if (DropConstraintRegex().Match(sql) is { Success: true } drop)
            {
                var table = drop.Groups[1].Value;
                var name = drop.Groups[2].Value;
                if (activeFks.Remove((table, name)))
                    continue;
                if (keysByTable.TryGetValue(table, out var keys) && keys.Remove(name, out var droppedCols))
                {
                    Assert.DoesNotContain(activeFks.Values, fk => fk.TargetTable == table && fk.TargetCols == droppedCols);
                }
            }
            else if (AddKeyRegex().Match(sql) is { Success: true } addKey)
            {
                var table = addKey.Groups[1].Value;
                var name = addKey.Groups[2].Value;
                keysByTable[table][name] = ParseCols(addKey.Groups[3].Value);
            }
            else if (AddFkRegex().Match(sql) is { Success: true } addFk)
            {
                var table = addFk.Groups[1].Value;
                var name = addFk.Groups[2].Value;
                var targetTable = addFk.Groups[3].Value;
                var targetCols = ParseCols(addFk.Groups[4].Value);
                Assert.True(
                    keysByTable.TryGetValue(targetTable, out var targetKeys) && targetKeys.Values.Contains(targetCols, StringComparer.Ordinal),
                    $"Foreign key {name} on {table} targets {targetTable}({targetCols}), which does not exist yet in: {sql}");
                activeFks[(table, name)] = (targetTable, targetCols);
            }
        }
    }

    private static string Join(IEnumerable<string> cols) => string.Join(",", cols);

    private static string ParseCols(string raw) => string.Join(",", raw.Split(',').Select(static c => c.Trim().Trim('[', ']')));

    [GeneratedRegex("^ALTER TABLE \\[dbo\\]\\.\\[([^\\]]+)\\] DROP CONSTRAINT (?:IF EXISTS )?\\[([^\\]]+)\\]$", RegexOptions.CultureInvariant)]
    private static partial Regex DropConstraintRegex();

    [GeneratedRegex("^ALTER TABLE \\[dbo\\]\\.\\[([^\\]]+)\\] ADD CONSTRAINT \\[([^\\]]+)\\] (?:PRIMARY KEY|UNIQUE) (?:CLUSTERED|NONCLUSTERED) \\(([^)]+)\\)$", RegexOptions.CultureInvariant)]
    private static partial Regex AddKeyRegex();

    [GeneratedRegex("^ALTER TABLE \\[dbo\\]\\.\\[([^\\]]+)\\] ADD CONSTRAINT \\[([^\\]]+)\\] FOREIGN KEY \\([^)]+\\) REFERENCES \\[dbo\\]\\.\\[([^\\]]+)\\] \\(([^)]+)\\)$", RegexOptions.CultureInvariant)]
    private static partial Regex AddFkRegex();
}
