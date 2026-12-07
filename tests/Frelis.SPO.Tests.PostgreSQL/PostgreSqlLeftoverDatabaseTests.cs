using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

/// <summary>Pure selection and naming of leftover PostgreSQL test databases by embedded UTC timestamp (card P1.F12.18). No server needed.</summary>
public sealed class PostgreSqlLeftoverDatabaseTests
{
    private static readonly DateTimeOffset UtcNow = new(2026, 11, 21, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void DropsTimestampedRunScratchAndCounterDatabasesStrictlyOlderThanSixHours()
    {
        var candidates = new[]
        {
            "spo_run_20261121T055959Z_0123456789ab",
            "spo_scratch_20261121t000000z_abcdef012345",
            "spo_counter_20261120T120000Z_fedcba987654",
            "spo_run_20261121T060000Z_exact6h00000",
            "spo_counter_20261121T060001Z_young0000000",
            "spo_run_20261121T120500Z_future000000",
        };

        var selected = LeftoverDatabaseCleanup.SelectByEmbeddedUtcTimestamp(candidates, UtcNow);

        Assert.Equal(
            [
                "spo_run_20261121T055959Z_0123456789ab",
                "spo_scratch_20261121t000000z_abcdef012345",
                "spo_counter_20261120T120000Z_fedcba987654",
            ],
            selected);
    }

    [Fact]
    public void GeneratedDatabaseNameIsProtectedUntilRetentionPassesAndSelectedAfterwards()
    {
        var name = PostgreSqlDatabase.NewDatabaseName("counter");

        Assert.Empty(LeftoverDatabaseCleanup.SelectByEmbeddedUtcTimestamp([name], DateTimeOffset.UtcNow));
        Assert.Equal([name], LeftoverDatabaseCleanup.SelectByEmbeddedUtcTimestamp([name], DateTimeOffset.UtcNow.AddHours(6).AddSeconds(5)));
    }

    [Theory]
    [InlineData("postgres")]
    [InlineData("spo_counter_0123456789abcdef0123456789abcdef")]
    [InlineData("spo_run_0123456789ab")]
    [InlineData("spo_other_20261120T000000Z_0123456789ab")]
    [InlineData("spo_counter_20261301T000000Z_0123456789ab")]
    [InlineData("spo_counter_20261120T000000Z_012345\"; DROP DATABASE postgres; --")]
    [InlineData("spo_counter_20261120T000000Z_")]
    public void KeepsUntimestampedLegacyInvalidAndHostileNames(string name)
    {
        var selected = LeftoverDatabaseCleanup.SelectByEmbeddedUtcTimestamp([name], UtcNow);

        Assert.Empty(selected);
    }
}
