using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Core.Migrations;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Migrations;

/// <summary>The operations that mark and unmark company-owned classes and switch the counter table's company column (card P1.F10.5c-1, D-159).</summary>
public sealed class CompanySwitchOperationTests
{
    private static readonly Guid CompanyA = new("0195f3a0-0000-7000-8000-0000000000ca");
    private static readonly Guid Order = new("7a1c3e50-2b4d-4f6a-8c0e-1d2f3a4b5d04");

    private sealed class Ops(Action<SpoMigrationBuilder> up) : SpoMigration
    {
        protected override void Up(SpoMigrationBuilder m) => up(m);
    }

    private static SpoMigrationOperation One(Action<SpoMigrationBuilder> up) => Assert.Single(new Ops(up).GetOperations());

    [Fact]
    public void MarkingCarriesTheCompanyTheTablesTheLinksAndTheEntityIdsAndLosesNoData()
    {
        var operation = One(m => m.MarkCompanyOwned(CompanyA, "CompanyId", ["a", "b"], ["a_b"], [Order]));

        Assert.Equal((SpoMigrationOperationKind.MarkCompanyOwned, "CompanyId", (Guid?)CompanyA, false),
            (operation.Kind, operation.Name, operation.ExistingRowsCompany, operation.LosesData));
        Assert.Equal(["a", "b"], operation.Tables);
        Assert.Equal(["a_b"], operation.Links);
        Assert.Equal([Order], operation.EntityIds);
    }

    [Fact]
    public void UnmarkingAndTurningTheCounterColumnOffLoseData()
    {
        Assert.True(One(m => m.UnmarkCompanyOwned("CompanyId", ["a"], [], [])).LosesData);
        Assert.True(One(m => m.DisableCompanyMode("CompanyId")).LosesData);
        var enable = One(m => m.EnableCompanyMode("CompanyId"));
        Assert.Equal((SpoMigrationOperationKind.EnableCompanyMode, "spo_sequence", false), (enable.Kind, enable.Table, enable.LosesData));
    }

    [Fact]
    public void AnEmptyCompanyColumnTableListOrEntityIdIsRefused()
    {
        Assert.Throws<ArgumentException>(() => One(m => m.MarkCompanyOwned(Guid.Empty, "CompanyId", ["a"], [], [])));
        Assert.Throws<ArgumentException>(() => One(m => m.MarkCompanyOwned(CompanyA, " ", ["a"], [], [])));
        Assert.Throws<ArgumentException>(() => One(m => m.MarkCompanyOwned(CompanyA, "CompanyId", [], [], [])));
        Assert.Throws<ArgumentException>(() => One(m => m.MarkCompanyOwned(CompanyA, "CompanyId", ["a"], ["l", "l"], [])));
        Assert.Throws<ArgumentException>(() => One(m => m.MarkCompanyOwned(CompanyA, "CompanyId", ["a"], [], [Guid.Empty])));
        Assert.Throws<ArgumentException>(() => One(m => m.UnmarkCompanyOwned("CompanyId", ["a"], [], [Order, Order])));
        Assert.Throws<ArgumentException>(() => One(m => m.EnableCompanyMode("")));
    }

    [Fact]
    public void TheChecksumCoversTheCompanyTheLinksAndTheEntityIds()
    {
        var one = MigrationChecksum.Compute([One(m => m.MarkCompanyOwned(CompanyA, "CompanyId", ["a"], ["l"], [Order]))]);

        Assert.Equal(one, MigrationChecksum.Compute([One(m => m.MarkCompanyOwned(CompanyA, "CompanyId", ["a"], ["l"], [Order]))]));
        Assert.NotEqual(one, MigrationChecksum.Compute([One(m => m.MarkCompanyOwned(Guid.CreateVersion7(), "CompanyId", ["a"], ["l"], [Order]))]));
        Assert.NotEqual(one, MigrationChecksum.Compute([One(m => m.MarkCompanyOwned(CompanyA, "CompanyId", ["a"], [], [Order]))]));
        Assert.NotEqual(one, MigrationChecksum.Compute([One(m => m.MarkCompanyOwned(CompanyA, "CompanyId", ["a"], ["l"], []))]));
        Assert.NotEqual(one, MigrationChecksum.Compute([One(m => m.UnmarkCompanyOwned("CompanyId", ["a"], ["l"], [Order]))]));
    }

    [Fact]
    public void TheScaffoldOfAMarkDoesNotCompileUntilTheCompanyIsFilledIn()
    {
        var operations = new Ops(m => m.MarkCompanyOwned(CompanyA, "CompanyId", ["a"], ["l"], [Order])).GetOperations();

        var code = MigrationCodeWriter.Write(operations, new SpoMigrationScaffoldOptions { Version = 2, Name = "M2" });

        Assert.Contains("using System;", code, StringComparison.Ordinal);
        Assert.Contains("#error Fill in the company that owns the existing rows", code, StringComparison.Ordinal);
        Assert.Contains("m.MarkCompanyOwned(existingRowsCompany: Guid.Empty, \"CompanyId\", [\"a\"], [\"l\"], [new Guid(\"7a1c3e50-2b4d-4f6a-8c0e-1d2f3a4b5d04\")]);",
            code, StringComparison.Ordinal);
    }
}
