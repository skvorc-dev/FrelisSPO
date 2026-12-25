using Npgsql;
using Frelis.SPO.Provider.PostgreSQL;
using Frelis.SPO.Tests.Conformance;
using Frelis.SPO.Tests.Golden;
using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL.Golden;

/// <summary>The scaffolded PostgreSQL script of each covered change, compared with the committed files (card P1.F9.4b, D-105). No server is needed.</summary>
public sealed class PostgreSqlScaffoldGoldenTests : IDisposable
{
    // The data source is never opened: the scaffolder only renders text.
    private readonly NpgsqlDataSource source = NpgsqlDataSource.Create("Host=localhost");

    public static TheoryData<string> Cases => [.. ScaffoldCases.Golden];

    [Theory]
    [MemberData(nameof(Cases))]
    public void TheScaffoldedScriptMatchesTheGoldenFile(string name) =>
        GoldenSql.VerifyText("scaffold-" + name, ScaffoldScripts.Run(name, new PostgreSqlProvider(source)).Script.TrimEnd('\n'));

    public static TheoryData<string> HierarchyCases => [.. ScaffoldScripts.HierarchyCases];

    [Theory]
    [MemberData(nameof(HierarchyCases))]
    public void AHierarchyScriptMatchesTheGoldenFile(string name) =>
        GoldenSql.VerifyText("scaffold-" + name, ScaffoldScripts.Hierarchy(name, new PostgreSqlProvider(source)).Script.TrimEnd('\n'));

    public static TheoryData<string> CompanyCases => [.. ScaffoldScripts.CompanyCases];

    [Theory]
    [MemberData(nameof(CompanyCases))]
    public void ACompanyModeScriptMatchesTheGoldenFile(string name) =>
        GoldenSql.VerifyText("scaffold-" + name, ScaffoldScripts.Company(name, new PostgreSqlProvider(source)).Script.TrimEnd('\n'));

    [Fact]
    public void ForeignKeysAreAddedBeforeTheTenantSwitch() => ScaffoldScripts.ForeignKeysAreAddedBeforeTheTenantSwitch(new PostgreSqlProvider(source));

    public static TheoryData<string> CompanySwitchCases => [.. ScaffoldScripts.CompanySwitchCases];

    [Theory]
    [MemberData(nameof(CompanySwitchCases))]
    public void ACompanySwitchScriptMatchesTheGoldenFile(string name) =>
        GoldenSql.VerifyText("scaffold-" + name, ScaffoldScripts.CompanySwitch(name, new PostgreSqlProvider(source)).Script.TrimEnd('\n'));

    [Fact]
    public void PrefixedViewScript() => GoldenSql.VerifyText("scaffold-view-prefix",
        ScaffoldScripts.PrefixedView(new PostgreSqlProvider(source)).Script.TrimEnd('\n'));

    public static TheoryData<string> ViewSwitchCases => [.. ScaffoldScripts.ViewSwitchCases];

    [Theory]
    [MemberData(nameof(ViewSwitchCases))]
    public void ASwitchOfAModelWithAViewMatchesTheGoldenFile(string name) =>
        GoldenSql.VerifyText("scaffold-" + name, ScaffoldScripts.ViewSwitch(name, new PostgreSqlProvider(source)).Script.TrimEnd('\n'));

    public static TheoryData<string> SuppressedReferenceCases => [.. ScaffoldScripts.SuppressedReferenceCases];

    [Theory]
    [MemberData(nameof(SuppressedReferenceCases))]
    public void ACompanyMarkWithAReferenceWithoutAForeignKeyMatchesTheGoldenFile(string name) =>
        GoldenSql.VerifyText("scaffold-" + name, ScaffoldScripts.SuppressedReference(name, new PostgreSqlProvider(source)).Script.TrimEnd('\n'));

    [Fact]
    public void HostileNamesInAPreviousSnapshotAreRefused() => ScaffoldScripts.HostileNamesInAPreviousSnapshotAreRefused(new PostgreSqlProvider(source));

    [Fact]
    public void KeywordNamesAreQuoted() => ScaffoldScripts.KeywordNamesAreQuoted(new PostgreSqlProvider(source), "\"app_Order\"", "\"Select\"");

    public void Dispose() => source.Dispose();
}
