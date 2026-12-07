using Frelis.SPO.Abstractions.Entities;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Entities;

/// <summary>The version-7 Guids FrankenSPO makes are ordered within one process, also within one millisecond (RFC 9562 §6.2).</summary>
public sealed class SpoGuidTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2031, 5, 4, 3, 2, 1, 123, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static long Millisecond(Guid id) => Convert.ToInt64(id.ToString("N")[..12], 16);

    // Increasing as a value and as text, which is the order of the databases' keys.
    private static void AssertIncreasing(IReadOnlyList<Guid> ids)
    {
        for (var i = 1; i < ids.Count; i++)
        {
            Assert.True(ids[i].CompareTo(ids[i - 1]) > 0, $"{ids[i - 1]} then {ids[i]}");
            Assert.True(string.CompareOrdinal(ids[i].ToString("D"), ids[i - 1].ToString("D")) > 0);
        }
    }

    [Fact]
    public void GuidsOfOneMillisecondAreOrderedAlsoPastTheCountersRoom()
    {
        var clock = new Clock();

        var ids = Enumerable.Range(0, 20_000).Select(_ => SpoGuid.NewVersion7(clock)).ToList();

        AssertIncreasing(ids);
        Assert.Equal(clock.Now.ToUnixTimeMilliseconds(), Millisecond(ids[0]));
        // The counter ran out and later milliseconds were borrowed, no further than the number made allows.
        Assert.InRange(Millisecond(ids[^1]) - Millisecond(ids[0]), 1, 20_000 / 2048 + 1);
        Assert.All(ids, id => Assert.Equal((7, true), (id.Version, id.Variant is >= 8 and <= 11)));
    }

    [Fact]
    public void GuidsOfTheSystemClockAreOrdered() => AssertIncreasing([.. Enumerable.Range(0, 100_000).Select(static _ => SpoGuid.NewVersion7())]);

    [Fact]
    public void EveryThreadSeesItsOwnGuidsIncreaseAndNoneRepeats()
    {
        var clock = new Clock();
        var made = new List<Guid>[8];

        Parallel.For(0, made.Length, new ParallelOptions { MaxDegreeOfParallelism = made.Length }, t =>
            made[t] = [.. Enumerable.Range(0, 5_000).Select(_ => SpoGuid.NewVersion7(clock))]);

        Assert.All(made, AssertIncreasing);
        Assert.Equal(40_000, made.SelectMany(static list => list).Distinct().Count());
    }

    [Fact]
    public void ASmallStepBackOfTheClockKeepsTheOrderAndALargeOneIsFollowed()
    {
        var clock = new Clock();
        var first = SpoGuid.NewVersion7(clock);
        clock.Now = clock.Now.AddSeconds(-2);
        var second = SpoGuid.NewVersion7(clock);
        clock.Now = clock.Now.AddDays(-1);
        var third = SpoGuid.NewVersion7(clock);

        AssertIncreasing([first, second]);
        Assert.Equal(clock.Now.ToUnixTimeMilliseconds(), Millisecond(third));
    }

    [Fact]
    public void EveryClockHasItsOwnTimes()
    {
        var early = new Clock { Now = new DateTimeOffset(2001, 1, 1, 0, 0, 0, TimeSpan.Zero) };
        var late = new Clock { Now = new DateTimeOffset(2090, 1, 1, 0, 0, 0, TimeSpan.Zero) };

        var after = SpoGuid.NewVersion7(late);
        var before = SpoGuid.NewVersion7(early);

        Assert.Equal(late.Now.ToUnixTimeMilliseconds(), Millisecond(after));
        Assert.Equal(early.Now.ToUnixTimeMilliseconds(), Millisecond(before));
    }

    [Fact]
    public void MakingOneAllocatesNothing()
    {
        SpoGuid.NewVersion7();
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 1_000; i++)
            SpoGuid.NewVersion7();
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }
}
