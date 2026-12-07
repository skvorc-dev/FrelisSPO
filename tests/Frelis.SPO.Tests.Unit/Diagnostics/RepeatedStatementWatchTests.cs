using Frelis.SPO.Core.Diagnostics;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Diagnostics;

/// <summary>The counting behind the repeated-statement warning (card P1.F5e.3): once per text, never for a text under the threshold, bounded.</summary>
public sealed class RepeatedStatementWatchTests
{
    [Fact]
    public void ATextPassingTheThresholdIsReportedOnceAndNeverAgain()
    {
        var watch = new RepeatedStatementWatch(3);
        var reported = new List<int>();
        for (var i = 1; i <= 20; i++)
            if (watch.Note("SELECT 1", out var count))
                reported.Add(count);

        Assert.Equal([4], reported);
    }

    [Fact]
    public void ATextAtOrUnderTheThresholdIsNotReported()
    {
        var watch = new RepeatedStatementWatch(3);

        Assert.All(Enumerable.Range(0, 3), _ => Assert.False(watch.Note("SELECT 1", out _)));
        Assert.True(watch.Note("SELECT 1", out var count));
        Assert.Equal(4, count);
    }

    [Fact]
    public void EachTextCountsForItself()
    {
        var watch = new RepeatedStatementWatch(2);
        for (var i = 0; i < 2; i++)
        {
            Assert.False(watch.Note("a", out _));
            Assert.False(watch.Note("b", out _));
        }

        Assert.True(watch.Note("a", out _));
        Assert.True(watch.Note("b", out _));
        Assert.False(watch.Note("a", out _));
    }

    [Fact]
    public void ZeroNeverReportsAndKeepsNothing()
    {
        var watch = new RepeatedStatementWatch(0);

        Assert.All(Enumerable.Range(0, 100), _ => Assert.False(watch.Note("SELECT 1", out _)));
        Assert.Equal(0, watch.Texts);
    }

    [Fact]
    public void TheNumberOfKeptTextsIsBounded()
    {
        var watch = new RepeatedStatementWatch(1);
        for (var i = 0; i < RepeatedStatementWatch.MaxTexts * 2; i++)
            _ = watch.Note("SELECT " + i, out _);

        Assert.Equal(RepeatedStatementWatch.MaxTexts, watch.Texts);
        // A text that is kept still counts and is still reported when it passes.
        Assert.True(watch.Note("SELECT 0", out _));
    }
}
