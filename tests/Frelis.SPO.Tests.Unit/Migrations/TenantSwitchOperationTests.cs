using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Migrations;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Migrations;

/// <summary>The operations that switch tenant mode and the history rule they need (card P1.F10.3b-1, D-88).</summary>
public sealed class TenantSwitchOperationTests
{
    private static readonly Guid TenantA = new("0195f3a0-0000-7000-8000-00000000000a");

    private sealed class Ops(Action<SpoMigrationBuilder> up) : SpoMigration
    {
        protected override void Up(SpoMigrationBuilder m) => up(m);
    }

    private static SpoMigrationOperation One(Action<SpoMigrationBuilder> up) => Assert.Single(new Ops(up).GetOperations());

    [Fact]
    public void EnablingCarriesTheTenantTheColumnAndTheTablesAndLosesNoData()
    {
        var operation = One(m => m.EnableTenantMode(TenantA, "TenantId", ["a", "b"]));

        Assert.Equal((SpoMigrationOperationKind.EnableTenantMode, "TenantId", (Guid?)TenantA, false), (operation.Kind, operation.Name, operation.ExistingRowsTenant, operation.LosesData));
        Assert.Equal(["a", "b"], operation.Tables);
    }

    [Fact]
    public void DisablingLosesData()
    {
        var operation = One(m => m.DisableTenantMode("TenantId", ["a"]));

        Assert.Equal((SpoMigrationOperationKind.DisableTenantMode, (Guid?)null, true), (operation.Kind, operation.ExistingRowsTenant, operation.LosesData));
    }

    [Fact]
    public void AnEmptyTenantAColumnOrATableListIsRefused()
    {
        Assert.Throws<ArgumentException>(() => One(m => m.EnableTenantMode(Guid.Empty, "TenantId", ["a"])));
        Assert.Throws<ArgumentException>(() => One(m => m.EnableTenantMode(TenantA, " ", ["a"])));
        Assert.Throws<ArgumentException>(() => One(m => m.EnableTenantMode(TenantA, "TenantId", [])));
        Assert.Throws<ArgumentException>(() => One(m => m.DisableTenantMode("TenantId", ["a", "a"])));
    }

    [Fact]
    public void TheChecksumCoversTheTenantAndTheTables()
    {
        var one = MigrationChecksum.Compute([One(m => m.EnableTenantMode(TenantA, "TenantId", ["a"]))]);

        Assert.Equal(one, MigrationChecksum.Compute([One(m => m.EnableTenantMode(TenantA, "TenantId", ["a"]))]));
        Assert.NotEqual(one, MigrationChecksum.Compute([One(m => m.EnableTenantMode(Guid.CreateVersion7(), "TenantId", ["a"]))]));
        Assert.NotEqual(one, MigrationChecksum.Compute([One(m => m.EnableTenantMode(TenantA, "TenantId", ["a", "b"]))]));
        Assert.NotEqual(one, MigrationChecksum.Compute([One(m => m.DisableTenantMode("TenantId", ["a"]))]));
    }

    [Fact]
    public void AStreamThatDoesNotCarryTheModelHashIsCheckedByItsVersionOnly()
    {
        var history = new SchemaHistory("spo_migrations",
            [new SchemaHistoryStream("frankenspo", 1, "new") { ChecksHash = false }, new SchemaHistoryStream("app", 2, "new")], DateTimeOffset.UnixEpoch, "1");

        // The built-in stream's row keeps the hash of the model it was applied with; the application's row has the current one.
        history.RequireCurrent(true, true, [new SpoHistoryRow("frankenspo", 1, "old"), new SpoHistoryRow("app", 2, "new")]);

        Assert.Equal("SPO1042", Assert.Throws<SpoMigrationStateException>(() =>
            history.RequireCurrent(true, true, [new SpoHistoryRow("frankenspo", 1, "new"), new SpoHistoryRow("app", 2, "old")])).Code);
        Assert.Equal("SPO1042", Assert.Throws<SpoMigrationStateException>(() =>
            history.RequireCurrent(true, true, [new SpoHistoryRow("frankenspo", 0, "new"), new SpoHistoryRow("app", 2, "new")])).Code);
    }

    private static readonly SpoMigrationColumn Other = new("Other", SpoStorageType.Int32, true);

    [Fact]
    public void ACompositeReferenceColumnCarriesItsWholeForeignKey()
    {
        var operation = One(m => m.AddColumn("Node", Other, new SpoMigrationForeignKey(["TenantId", "Other"], "Node", ["TenantId", "Id"])));

        var key = Assert.Single(operation.ForeignKeys);
        Assert.Equal(["TenantId", "Other"], key.Columns);
        Assert.Equal("Node", key.ReferencedTable);
        Assert.Equal(["TenantId", "Id"], key.ReferencedColumns);
    }

    [Fact]
    public void ACompositeForeignKeyWithoutTheColumnOrWithUnevenColumnsIsRefused()
    {
        Assert.Throws<ArgumentException>(() => One(m => m.AddColumn("Node", Other, new SpoMigrationForeignKey(["TenantId", "Parent"], "Node", ["TenantId", "Id"]))));
        Assert.Throws<ArgumentException>(() => One(m => m.AddColumn("Node", Other, new SpoMigrationForeignKey(["TenantId", "Other"], "Node", ["Id"]))));
    }

    [Fact]
    public void TheCodeWriterWritesACompositeReferenceColumnWithItsForeignKey()
    {
        var operations = new Ops(m => m.AddColumn("Node", Other, new SpoMigrationForeignKey(["TenantId", "Other"], "Node", ["TenantId", "Id"]))).GetOperations();

        var code = MigrationCodeWriter.Write(operations, new SpoMigrationScaffoldOptions { Version = 2, Name = "M2" });

        Assert.Contains("new SpoMigrationForeignKey([\"TenantId\", \"Other\"], \"Node\", [\"TenantId\", \"Id\"])", code, StringComparison.Ordinal);
    }
}
