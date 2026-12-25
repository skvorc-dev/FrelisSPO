using Frelis.SPO.Provider.SqlServer;
using Frelis.SPO.Tests.Conformance;
using Frelis.SPO.Tests.Golden;
using Xunit;

namespace Frelis.SPO.Tests.SqlServer.Golden;

/// <summary>The scaffolded SQL Server script of each covered change, compared with the committed files (card P1.F9.4b, D-105). No server is needed.</summary>
public sealed class SqlServerScaffoldGoldenTests
{
    // The connection string is never opened: the scaffolder only renders text.
    private static SqlServerProvider Provider() => new("Server=localhost");

    public static TheoryData<string> Cases => [.. ScaffoldCases.Golden];

    [Theory]
    [MemberData(nameof(Cases))]
    public void TheScaffoldedScriptMatchesTheGoldenFile(string name) =>
        GoldenSql.VerifyText("scaffold-" + name, ScaffoldScripts.Run(name, Provider()).Script.TrimEnd('\n'));

    public static TheoryData<string> HierarchyCases => [.. ScaffoldScripts.HierarchyCases];

    [Theory]
    [MemberData(nameof(HierarchyCases))]
    public void AHierarchyScriptMatchesTheGoldenFile(string name) =>
        GoldenSql.VerifyText("scaffold-" + name, ScaffoldScripts.Hierarchy(name, Provider()).Script.TrimEnd('\n'));

    public static TheoryData<string> CompanyCases => [.. ScaffoldScripts.CompanyCases];

    [Theory]
    [MemberData(nameof(CompanyCases))]
    public void ACompanyModeScriptMatchesTheGoldenFile(string name) =>
        GoldenSql.VerifyText("scaffold-" + name, ScaffoldScripts.Company(name, Provider()).Script.TrimEnd('\n'));

    [Fact]
    public void ForeignKeysAreAddedBeforeTheTenantSwitch() => ScaffoldScripts.ForeignKeysAreAddedBeforeTheTenantSwitch(Provider());

    public static TheoryData<string> CompanySwitchCases => [.. ScaffoldScripts.CompanySwitchCases];

    [Theory]
    [MemberData(nameof(CompanySwitchCases))]
    public void ACompanySwitchScriptMatchesTheGoldenFile(string name) =>
        GoldenSql.VerifyText("scaffold-" + name, ScaffoldScripts.CompanySwitch(name, Provider()).Script.TrimEnd('\n'));

    [Fact]
    public void PrefixedViewScript() => GoldenSql.VerifyText("scaffold-view-prefix",
        ScaffoldScripts.PrefixedView(Provider()).Script.TrimEnd('\n'));

    public static TheoryData<string> ViewSwitchCases => [.. ScaffoldScripts.ViewSwitchCases];

    [Theory]
    [MemberData(nameof(ViewSwitchCases))]
    public void ASwitchOfAModelWithAViewMatchesTheGoldenFile(string name) =>
        GoldenSql.VerifyText("scaffold-" + name, ScaffoldScripts.ViewSwitch(name, Provider()).Script.TrimEnd('\n'));

    public static TheoryData<string> SuppressedReferenceCases => [.. ScaffoldScripts.SuppressedReferenceCases];

    [Theory]
    [MemberData(nameof(SuppressedReferenceCases))]
    public void ACompanyMarkWithAReferenceWithoutAForeignKeyMatchesTheGoldenFile(string name) =>
        GoldenSql.VerifyText("scaffold-" + name, ScaffoldScripts.SuppressedReference(name, Provider()).Script.TrimEnd('\n'));

    [Fact]
    public void HostileNamesInAPreviousSnapshotAreRefused() => ScaffoldScripts.HostileNamesInAPreviousSnapshotAreRefused(Provider());

    [Fact]
    public void KeywordNamesAreQuoted() => ScaffoldScripts.KeywordNamesAreQuoted(Provider(), "[app_Order]", "[Select]");
}
