using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Provider.SQLite;
using Frelis.SPO.Tests.Conformance;
using Frelis.SPO.Tests.Golden;
using Xunit;

namespace Frelis.SPO.Tests.SQLite.Golden;

/// <summary>
/// The scaffolded C# migration and SQLite script of each covered change, compared with the committed files (card P1.F9.4b, D-105).
/// The C# files end in <c>.cs.txt</c> so they never compile into the tests; they are the same for every provider and live only here.
/// </summary>
public sealed class SqliteScaffoldGoldenTests
{
    // SQLite cannot make a column nullable without rebuilding the table (SPO1141), so that case is refused here; see the test below.
    public static TheoryData<string> Cases => [.. ScaffoldCases.Golden.Where(static name => name != "make-nullable")];

    [Theory]
    [MemberData(nameof(Cases))]
    public void TheScaffoldedMigrationAndScriptMatchTheGoldenFiles(string name)
    {
        var result = ScaffoldScripts.Run(name, new SqliteProvider());
        GoldenSql.VerifyText("scaffold-" + name, result.MigrationCode.TrimEnd('\n'), ".cs.txt");
        GoldenSql.VerifyText("scaffold-" + name, result.Script.TrimEnd('\n'));
    }

    [Fact]
    public void MakingAColumnNullableIsRefusedAtScaffoldTime()
    {
        var result = SpoMigrationScaffolder.Scaffold(ScaffoldCases.Current().Define(), new SqliteProvider(),
            SpoMigrationScaffolder.Scaffold(ScaffoldCases.Before("make-nullable")!.Define(), new SqliteProvider(), null, new SpoMigrationScaffoldOptions { Name = "M1" }).Snapshot,
            new SpoMigrationScaffoldOptions { Version = 2, Name = "M2" });
        Assert.Equal(SpoScaffoldRefusalKind.NotSupportedByProvider, Assert.Single(result.Refused).Kind);
    }

    // D-154, card P1.F18.12: a collated table from nothing, then a collated column added to it.
    [Fact]
    public void CollatedColumnsMatchTheGoldenFiles()
    {
        var first = SpoMigrationScaffolder.Scaffold(new SpoModelBuilder().AddModule<CoWordWithoutNoteModule>().Define(), new SqliteProvider(), null,
            new SpoMigrationScaffoldOptions { Name = "Initial", Namespace = "Sample.Migrations" });
        var next = SpoMigrationScaffolder.Scaffold(new SpoModelBuilder().AddModule<CoWordModule>().Define(), new SqliteProvider(), first.Snapshot,
            new SpoMigrationScaffoldOptions { Version = 2, Name = "AddNote", Namespace = "Sample.Migrations" });

        GoldenSql.VerifyText("scaffold-collation-create", first.MigrationCode.TrimEnd('\n'), ".cs.txt");
        GoldenSql.VerifyText("scaffold-collation-create", first.Script.TrimEnd('\n'));
        GoldenSql.VerifyText("scaffold-collation-add-column", next.MigrationCode.TrimEnd('\n'), ".cs.txt");
        GoldenSql.VerifyText("scaffold-collation-add-column", next.Script.TrimEnd('\n'));
    }

    // D-88, card P1.F10.3b-1: the switch is one operation each way; the enabling class carries an #error until its tenant is filled in
    // (the Generators tests compile this file and see it fail).
    [Fact]
    public void TurningTenantModeOnAndOffMatchesTheGoldenFiles()
    {
        var plain = () => new SpoModelBuilder().AddModule<TenantSchemaModule>();
        var first = SpoMigrationScaffolder.Scaffold(plain().Define(), new SqliteProvider(), null, new SpoMigrationScaffoldOptions { Name = "M1" });
        var enable = SpoMigrationScaffolder.Scaffold(plain().UseTenantMode().Define(), new SqliteProvider(), first.Snapshot,
            new SpoMigrationScaffoldOptions { Version = 2, Name = "EnableTenantMode" });
        var disable = SpoMigrationScaffolder.Scaffold(plain().Define(), new SqliteProvider(), enable.Snapshot,
            new SpoMigrationScaffoldOptions { Version = 3, Name = "DisableTenantMode" });

        GoldenSql.VerifyText("scaffold-enable-tenant-mode", enable.MigrationCode.TrimEnd('\n'), ".cs.txt");
        GoldenSql.VerifyText("scaffold-enable-tenant-mode", enable.Script.TrimEnd('\n'));
        GoldenSql.VerifyText("scaffold-disable-tenant-mode", disable.MigrationCode.TrimEnd('\n'), ".cs.txt");
        GoldenSql.VerifyText("scaffold-disable-tenant-mode", disable.Script.TrimEnd('\n'));
        Assert.Contains("\"tenantMode\":true", enable.Snapshot, StringComparison.Ordinal);
        Assert.DoesNotContain("tenantMode", disable.Snapshot, StringComparison.Ordinal);
    }

    public static TheoryData<string> CompanyCases => [.. ScaffoldScripts.CompanyCases];

    // D-156, card P1.F10.5b: a company-owned table is written in the company shape, with its unique key in the C# class.
    [Theory]
    [MemberData(nameof(CompanyCases))]
    public void ACompanyModeMigrationMatchesTheGoldenFiles(string name)
    {
        var result = ScaffoldScripts.Company(name, new SqliteProvider());
        GoldenSql.VerifyText("scaffold-" + name, result.MigrationCode.TrimEnd('\n'), ".cs.txt");
        GoldenSql.VerifyText("scaffold-" + name, result.Script.TrimEnd('\n'));
    }

    public static TheoryData<string> HierarchyCases => [.. ScaffoldScripts.HierarchyCases];

    // D-84, card P1.F2b.3: a hierarchy's tables, and the type column with the root's id as the default for rows that are there.
    [Theory]
    [MemberData(nameof(HierarchyCases))]
    public void AHierarchyMigrationMatchesTheGoldenFiles(string name)
    {
        var result = ScaffoldScripts.Hierarchy(name, new SqliteProvider());
        GoldenSql.VerifyText("scaffold-" + name, result.MigrationCode.TrimEnd('\n'), ".cs.txt");
        GoldenSql.VerifyText("scaffold-" + name, result.Script.TrimEnd('\n'));
    }

    public static TheoryData<string> CompanySwitchCases => [.. ScaffoldScripts.CompanySwitchCases];

    // D-159, card P1.F10.5c-1: marking writes #error until the company of the existing rows is filled in; unmarking loses data.
    [Theory]
    [MemberData(nameof(CompanySwitchCases))]
    public void ACompanySwitchMatchesTheGoldenFiles(string name)
    {
        var result = ScaffoldScripts.CompanySwitch(name, new SqliteProvider());
        GoldenSql.VerifyText("scaffold-" + name, result.MigrationCode.TrimEnd('\n'), ".cs.txt");
        GoldenSql.VerifyText("scaffold-" + name, result.Script.TrimEnd('\n'));
    }

    [Fact]
    public void HostileNamesInAPreviousSnapshotAreRefused() => ScaffoldScripts.HostileNamesInAPreviousSnapshotAreRefused(new SqliteProvider());

    [Fact]
    public void KeywordNamesAreQuoted() => ScaffoldScripts.KeywordNamesAreQuoted(new SqliteProvider(), "\"app_Order\"", "\"Select\"");
}
