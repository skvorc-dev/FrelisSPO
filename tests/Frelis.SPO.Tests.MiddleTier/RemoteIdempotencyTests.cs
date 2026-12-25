using Microsoft.Extensions.DependencyInjection;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Remote;
using Frelis.SPO.MiddleTier;
using Frelis.SPO.MiddleTier.Operations;
using Xunit;

namespace Frelis.SPO.Tests.MiddleTier;

/// <summary>Card P1.F26.9: the request log makes a commit idempotent per caller and request id, and <c>outcome</c> gives a definite answer.</summary>
public sealed class RemoteIdempotencyTests
{
    private sealed class ManualClock(DateTimeOffset start) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = start;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public async Task TheSameRequestTwiceWritesOnceAndTheRepeatAnswersWithTheCurrentRow()
    {
        await using var host = await TestServerHost.StartAsync();
        var set = CommitWire.Insert("first");

        var first = await CommitWire.CommitAsync(host, set);
        var key = CommitWire.KeyOf(first.Entries[0].Row!);
        await CommitWire.RenameAsync(host, key, "changed");
        var repeat = await CommitWire.CommitAsync(host, set);

        Assert.Equal(1, await CommitWire.CountOrdersAsync(host));
        var entry = Assert.Single(repeat.Entries);
        Assert.Equal(SpoRemoteEntryStatus.Saved, entry.Status);
        // The current row, read now: the rename after the commit and its server hook value, the new version, the number of the first write.
        Assert.Equal(key, CommitWire.KeyOf(entry.Row!));
        Assert.Equal("changed", CommitWire.Value(entry.Row!, CommitWire.NameField, typeof(string)));
        Assert.Equal("server:changed", CommitWire.Value(entry.Row!, CommitWire.NoteField, typeof(string)));
        Assert.Equal(1L, CommitWire.Value(entry.Row!, CommitWire.NumberField, typeof(long)));
        Assert.Equal(2L, entry.Row!.Version);
    }

    [Fact]
    public async Task TheSameIdWithAnotherBodyIsATypedErrorAndWritesNothing()
    {
        await using var host = await TestServerHost.StartAsync();
        var set = CommitWire.Insert("first");
        await CommitWire.CommitAsync(host, set);

        var (status, error) = await CommitWire.FailAsync(host, CommitWire.Insert("other", set.RequestId));

        Assert.Equal((409, "SPO1222", set.RequestId), (status, error?.Code, error?.RequestId));
        Assert.Equal(1, await CommitWire.CountOrdersAsync(host));
    }

    [Fact]
    public async Task ARepeatedSoftDeleteAnswersWithTheDeletedRow()
    {
        await using var host = await TestServerHost.StartAsync();
        var seeded = await CommitWire.SeedAsync(host, "doomed");
        var set = CommitWire.Of(new SpoChangeDelete { Entity = MiddleTierModel.OrderId, Key = SpoWireValue.From(seeded.Id), Version = 1 });

        await CommitWire.CommitAsync(host, set);
        var repeat = await CommitWire.CommitAsync(host, set);

        var entry = Assert.Single(repeat.Entries);
        Assert.Equal((SpoRemoteEntryStatus.Saved, seeded.Id), (entry.Status, CommitWire.KeyOf(entry.Row!)));
        Assert.Equal(1, await CommitWire.CountOrdersAsync(host));
    }

    [Fact]
    public async Task OutcomeOfAnUnknownIdVoidsItAndALaterCommitWithItIsNotCommitted()
    {
        await using var host = await TestServerHost.StartAsync();
        var set = CommitWire.Insert("late");

        Assert.Equal(SpoRemoteOutcomeStatus.Voided, (await CommitWire.OutcomeAsync(host, set.RequestId)).Status);
        var (status, error) = await CommitWire.FailAsync(host, set);
        Assert.Equal((409, "SPO1223", set.RequestId), (status, error?.Code, error?.RequestId));
        Assert.Equal(SpoRemoteOutcomeStatus.NotCommitted, (await CommitWire.OutcomeAsync(host, set.RequestId)).Status);

        Assert.Equal(0, await CommitWire.CountOrdersAsync(host));
    }

    [Fact]
    public async Task OutcomeDuringARunningCommitVoidsItAndTheCommitRollsBackOnTheMarkerKey()
    {
        await using var host = await TestServerHost.StartAsync();
        var name = "gated-" + Guid.CreateVersion7().ToString("N");
        var gate = (Entered: new ManualResetEventSlim(), Release: new ManualResetEventSlim());
        MtOrder.Gates[name] = gate;
        try
        {
            var set = CommitWire.Insert(name);
            // The commit has read its marker (none) and holds in OnSaving, before its transaction; outcome writes the void marker meanwhile.
            var commit = Task.Run(() => CommitWire.FailAsync(host, set));
            Assert.True(gate.Entered.Wait(TimeSpan.FromSeconds(30)), "The commit did not reach its hook.");

            Assert.Equal(SpoRemoteOutcomeStatus.Voided, (await CommitWire.OutcomeAsync(host, set.RequestId)).Status);
            gate.Release.Set();
            var (status, error) = await commit.WaitAsync(TimeSpan.FromSeconds(30));

            Assert.Equal((409, "SPO1223"), (status, error?.Code));
            Assert.Equal(0, await CommitWire.CountOrdersAsync(host));
            Assert.Equal(SpoRemoteOutcomeStatus.NotCommitted, (await CommitWire.OutcomeAsync(host, set.RequestId)).Status);
            Assert.True((await CommitWire.MarkerAsync(host, set.RequestId))!.Void);
        }
        finally
        {
            gate.Release.Set();
            MtOrder.Gates.TryRemove(name, out _);
        }
    }

    [Fact]
    public async Task OutcomeOfACommittedRequestAnswersCommittedPerEntryWithTheCurrentRows()
    {
        await using var host = await TestServerHost.StartAsync();
        var set = CommitWire.Insert("done");
        var key = CommitWire.KeyOf((await CommitWire.CommitAsync(host, set)).Entries[0].Row!);
        await CommitWire.RenameAsync(host, key, "renamed");

        var outcome = await CommitWire.OutcomeAsync(host, set.RequestId);

        Assert.Equal(SpoRemoteOutcomeStatus.Committed, outcome.Status);
        // Card P1.F26.36: one answer per entry, as a repeat of the commit gets.
        var entry = Assert.Single(outcome.Entries!);
        Assert.Equal((0, SpoRemoteEntryStatus.Saved), (entry.Index, entry.Status));
        var row = entry.Row!;
        Assert.Equal(key, CommitWire.KeyOf(row));
        Assert.Null(outcome.Created);
        Assert.Equal("renamed", CommitWire.Value(row, CommitWire.NameField, typeof(string)));
        Assert.Equal(SpoRemoteOutcomeStatus.Committed, (await CommitWire.OutcomeAsync(host, set.RequestId)).Status); // a repeat answers the same
    }

    [Fact]
    public async Task AnotherUsersRequestIdIsNotCommittedForTheCaller()
    {
        await using var host = await TestServerHost.StartAsync();
        var set = CommitWire.Insert("mine");
        await CommitWire.CommitAsync(host, set, user: "u1");

        // The marker key holds the user: u2 does not see u1's request, and its void marker is written under its own key.
        Assert.Equal(SpoRemoteOutcomeStatus.Voided, (await CommitWire.OutcomeAsync(host, set.RequestId, user: "u2")).Status);
        Assert.Equal(SpoRemoteOutcomeStatus.NotCommitted, (await CommitWire.OutcomeAsync(host, set.RequestId, user: "u2")).Status);
        var (status, error) = await CommitWire.FailAsync(host, set, user: "u2");
        Assert.Equal((409, "SPO1223"), (status, error?.Code));

        Assert.Equal(SpoRemoteOutcomeStatus.Committed, (await CommitWire.OutcomeAsync(host, set.RequestId, user: "u1")).Status);
        Assert.False((await CommitWire.MarkerAsync(host, set.RequestId, "u1"))!.Void);
        Assert.True((await CommitWire.MarkerAsync(host, set.RequestId, "u2"))!.Void);
        Assert.Equal(1, await CommitWire.CountOrdersAsync(host));
    }

    [Fact]
    public async Task ThePurgeRemovesMarkersPastTheRetentionAndKeepsYoungerOnes()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 11, 24, 8, 0, 0, TimeSpan.Zero));
        await using var host = await TestServerHost.StartAsync(clock: clock);
        var old = CommitWire.Insert("old");
        await CommitWire.CommitAsync(host, old);
        clock.Now += TimeSpan.FromHours(20);
        var young = CommitWire.Insert("young");
        await CommitWire.CommitAsync(host, young);
        var voided = Guid.CreateVersion7();
        await CommitWire.OutcomeAsync(host, voided);

        clock.Now += TimeSpan.FromHours(6); // "old" is 26 hours old (past the retention and the hour of accepted skew), the others 6
        var log = host.App.Services.GetRequiredService<RequestLog>();
        Assert.Equal(1, await log.PurgeAsync(clock.GetUtcNow(), default));

        Assert.Null(await CommitWire.MarkerAsync(host, old.RequestId));
        Assert.NotNull(await CommitWire.MarkerAsync(host, young.RequestId));
        Assert.NotNull(await CommitWire.MarkerAsync(host, voided));
        Assert.Equal(0, await log.PurgeAsync(clock.GetUtcNow(), default));
        Assert.Equal(2, await log.PurgeAsync(clock.GetUtcNow() + TimeSpan.FromDays(1), default));
        Assert.Equal(2, await CommitWire.CountOrdersAsync(host)); // the purge removes markers only
    }

    [Fact]
    public async Task ThePurgeRunsWithAClockFinerThanTheStoredTimes()
    {
        // The system clock has 100-nanosecond ticks; TextUtc, PostgreSQL and SQL Server keep microseconds and refuse a finer value.
        var clock = new ManualClock(new DateTimeOffset(2026, 11, 24, 8, 0, 0, TimeSpan.Zero).AddTicks(1_234_567));
        var definition = new SpoModelBuilder().AddModule<MiddleTierModule>().UseMiddleTierRequestLog().UseTimeProvider(clock)
            .UseStorageFormats(new SpoStorageFormats { DateTime = SpoDateTimeFormat.TextUtc }).Define();
        await using var host = await TestServerHost.StartAsync(o => o.Expose<MtInvoice>().Expose<MtCountry>(SpoRemoteAccess.Read).Expose<MtOrder>(), clock: clock, definition: definition);
        var old = CommitWire.Insert("old");
        await CommitWire.CommitAsync(host, old);

        clock.Now += TimeSpan.FromHours(26);
        Assert.Equal(1, await host.App.Services.GetRequiredService<RequestLog>().PurgeAsync(clock.GetUtcNow(), default));
        Assert.Null(await CommitWire.MarkerAsync(host, old.RequestId));
    }

    [Fact]
    public async Task AnOldRequestIdIsRefusedInsteadOfRunningAgainOncePurged()
    {
        await using var host = await TestServerHost.StartAsync();
        // The marker of an id this old is purged by now; the id must not run as a new request.
        var old = CommitWire.Insert("once", Guid.CreateVersion7(DateTimeOffset.UtcNow.AddHours(-25)));
        Assert.Null(await CommitWire.MarkerAsync(host, old.RequestId));

        var (status, error) = await CommitWire.FailAsync(host, old);

        Assert.Equal((400, "SPO1239"), (status, error?.Code));
        Assert.Equal(0, await CommitWire.CountOrdersAsync(host));
    }

    [Fact]
    public async Task ARequestIdFarAheadOfTheServersClockIsRefused()
    {
        await using var host = await TestServerHost.StartAsync();
        var ahead = CommitWire.Insert("ahead", Guid.CreateVersion7(DateTimeOffset.UtcNow.AddDays(3)));

        var (status, error) = await CommitWire.FailAsync(host, ahead);

        Assert.Equal((400, "SPO1239"), (status, error?.Code));
        Assert.Equal(0, await CommitWire.CountOrdersAsync(host));
    }

    // The largest time a UUIDv7 can carry is past any date the clock can name: refused like any id far ahead, never a server failure.
    [Fact]
    public async Task ARequestIdWithTheLargestTimeIsRefusedAsNotFresh()
    {
        await using var host = await TestServerHost.StartAsync();
        var farthest = Guid.Parse("ffffffff-ffff-7000-8000-000000000000");

        var (status, error) = await CommitWire.FailAsync(host, CommitWire.Insert("farthest", farthest));

        Assert.Equal((400, "SPO1239"), (status, error?.Code));
        Assert.Equal(0, await CommitWire.CountOrdersAsync(host));
    }

    // An id made ahead of the clock (within the accepted skew) stays fresh for the retention after its own time; its marker is kept as long.
    [Fact]
    public async Task TheMarkerOfAnIdAheadOfTheClockOutlivesTheIdsFreshness()
    {
        var start = DateTimeOffset.UtcNow;
        var clock = new ManualClock(start);
        await using var host = await TestServerHost.StartAsync(clock: clock);
        var ahead = CommitWire.Insert("ahead", Guid.CreateVersion7(start.AddMinutes(30)));
        await CommitWire.CommitAsync(host, ahead);

        // The id is fresh until 24 hours after its own time, half an hour after the marker's creation plus the retention.
        var log = host.App.Services.GetRequiredService<RequestLog>();
        Assert.Equal(0, await log.PurgeAsync(start + TimeSpan.FromHours(24) + TimeSpan.FromMinutes(15), default));
        Assert.NotNull(await CommitWire.MarkerAsync(host, ahead.RequestId));
    }
}
