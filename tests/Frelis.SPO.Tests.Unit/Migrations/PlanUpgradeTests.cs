using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Schema;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Migrations;

public sealed class PlanUpgradeTests
{
    private static SchemaHistoryMigration Migration(long version, string checksum = "c") => new("app", version, $"M{version}", checksum + version, false, []);

    private static SchemaHistory History(params SchemaHistoryMigration[] migrations) => new("spo_migrations",
        [new SchemaHistoryStream("app", migrations.Select(m => m.Version).DefaultIfEmpty(0).Max(), "h")], DateTimeOffset.UnixEpoch, "1")
    {
        Migrations = migrations,
    };

    private static SpoHistoryRow Install(long version) => new("app", version, "h") { Kind = "install" };

    private static SpoHistoryRow Applied(long version, string checksum = "c") => new("app", version, "h") { Kind = "migration", Checksum = checksum + version };

    [Fact]
    public void EverythingAfterTheInstalledVersionIsPendingInOrder()
    {
        var pending = History(Migration(1), Migration(2), Migration(3)).PlanUpgrade([Install(1)]);
        Assert.Equal([2L, 3L], pending.Select(m => m.Version));
    }

    [Fact]
    public void AnInstallAtTheLatestVersionLeavesNothingPending()
    {
        Assert.Empty(History(Migration(1), Migration(2)).PlanUpgrade([Install(2)]));
    }

    [Fact]
    public void AppliedMigrationsAreNotPendingAndTheRestIs()
    {
        var pending = History(Migration(1), Migration(2)).PlanUpgrade([Install(0), Applied(1)]);
        Assert.Equal([2L], pending.Select(m => m.Version));
    }

    [Fact]
    public void AChangedChecksumOfAnAppliedMigrationIsReportedWithItsCode()
    {
        var ex = Assert.Throws<SpoMigrationStateException>(() => History(Migration(1), Migration(2)).PlanUpgrade([Install(0), Applied(1, "other")]));
        Assert.Equal("SPO1055", ex.Code);
        Assert.Equal(SpoMigrationStateKind.ChecksumMismatch, ex.Kind);
        Assert.Equal("app", ex.Name);
        Assert.Equal(1L, ex.Version);
    }

    [Fact]
    public void ARowAheadOfTheApplicationOrOfAnUnknownStreamIsNewer()
    {
        Assert.Equal("SPO1043", Assert.Throws<SpoMigrationStateException>(() => History(Migration(1)).PlanUpgrade([Install(0), Applied(2)])).Code);
        Assert.Equal("SPO1043", Assert.Throws<SpoMigrationStateException>(() => History(Migration(1)).PlanUpgrade([new SpoHistoryRow("crm", 1, "h")])).Code);
    }

    [Fact]
    public void TheRecordOfAnAppliedMigrationCarriesItsChecksumAndTheStreamsHash()
    {
        var history = History(Migration(1));
        var record = history.RecordFor(history.Migrations[0], 12);
        Assert.Equal(("app", 1L, "M1", "migration", "c1", "h", "applied", 12L), (record.Stream, record.Version, record.Name, record.Kind, record.Checksum, record.ModelHash, record.State, record.DurationMs));
    }
}
