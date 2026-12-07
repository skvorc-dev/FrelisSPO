using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

/// <summary>Pure selection of leftover SQL Server test databases by name and server creation time (card P1.F12.18). No server needed.</summary>
public sealed class SqlServerLeftoverDatabaseTests
{
    private static readonly DateTime Now = new(2026, 11, 21, 12, 0, 0, DateTimeKind.Unspecified);

    [Fact]
    public void DropsRunAndScratchDatabasesStrictlyOlderThanSixHours()
    {
        var candidates = new (string Name, DateTime CreatedAt)[]
        {
            ("spo_run_0123456789ab", Now.AddHours(-6).AddSeconds(-1)),
            ("spo_scratch_fedcba987654", Now.AddHours(-12)),
            ("spo_run_exact6h00000", Now.AddHours(-6)),
            ("spo_run_young1234567", Now.AddHours(-5).AddMinutes(-59)),
            ("spo_scratch_future01", Now.AddMinutes(5)),
        };

        var selected = LeftoverDatabaseCleanup.SelectByCreatedAt(candidates, Now);

        Assert.Equal(["spo_run_0123456789ab", "spo_scratch_fedcba987654"], selected);
    }

    [Theory]
    [InlineData("master")]
    [InlineData("spo_app")]
    [InlineData("spo_new_0123456789ab")]
    [InlineData("spo_counter_0123456789ab")]
    [InlineData("spo_run_")]
    [InlineData("spo_scratch_")]
    [InlineData("spo_run_a]; DROP DATABASE master; --")]
    [InlineData("spo_run_with space")]
    public void IgnoresUnrelatedAndUnsafeDatabaseNamesEvenWhenOld(string name)
    {
        var selected = LeftoverDatabaseCleanup.SelectByCreatedAt([(name, Now.AddDays(-2))], Now);

        Assert.Empty(selected);
    }
}
