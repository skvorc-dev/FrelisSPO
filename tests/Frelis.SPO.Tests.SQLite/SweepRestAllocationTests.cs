using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Tests.Conformance;
using Xunit;
using Xunit.Abstractions;

namespace Frelis.SPO.Tests.SQLite;

/// <summary>
/// Card P1.F6.A15b: the commit sizes its pending list from the counts it already knows, and a get by key that completes without a wait
/// does not go through a task. Measured per thread (never process-wide), after a warm-up, on the typed row path of SQLite.
/// </summary>
public sealed class SweepRestAllocationTests(SqliteFixture fixture, ITestOutputHelper output) : ConformanceTests(fixture), IClassFixture<SqliteFixture>
{
    private const int Rows = 100;

    // The conformance fixtures run every statement cache in verify mode, which renders the statement a second time on each hit. Production
    // never does, so what is measured here is measured without it: otherwise a change of the renderer alone moves these budgets.
    private SpoModel Model()
    {
        var model = new SpoModelBuilder().AddModule<SrbModule>().Build(NewProvider());
        model.StatementCache!.Verify = false; // Safe: the SQLite model of a test has a statement cache
        return model;
    }

    private List<Guid> Seed(SpoModel model)
    {
        var ids = new List<Guid>();
        using var space = model.OpenObjectSpace(Db);
        for (var i = 0; i < Rows; i++)
        {
            var task = space.CreateObject<SrbTask>();
            task.Title = "row " + i;
            ids.Add(task.Id);
        }
        space.CommitChanges();
        return ids;
    }

    // Recorded on 64-bit .NET 10, Release, with these very tests: the commit of 100 changed rows of 100 loaded ones allocated 123776 bytes
    // before the card and 118792 after. The pending list started empty and doubled up to 128 entries; now it is sized once.
    [Fact]
    public void ACommitOfHundredChangedObjectsSizesItsPendingListOnce()
    {
        var model = Model();
        Seed(model);
        long Measure(int round)
        {
            using var space = model.OpenObjectSpace(Db);
            var rows = space.Query<SrbTask>().ToList();
            for (var i = 0; i < rows.Count; i++)
                rows[i].Priority = 1000 + round * 1000 + i;
            var before = GC.GetAllocatedBytesForCurrentThread();
            space.CommitChanges();
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }

        Measure(0); // warm-up
        var bytes = Math.Min(Measure(1), Measure(2));
        output.WriteLine($"commit of 100 changed objects: {bytes} bytes");
#if !DEBUG // the recorded numbers are those of an optimized build
        Assert.True(bytes <= CommitOfHundredBudget, $"the commit allocated {bytes} bytes");
#endif
    }

    // 118,792 bytes measured on the gate, 119,376 on a developer PC; the budget keeps a small margin below the 123,776 bytes of before P1.F6.A15b.
    private const long CommitOfHundredBudget = 121_000;

    [Fact]
    public void ASynchronousGetByKeyOfAStoredRowGoesThroughNoTask()
    {
        var model = Model();
        var ids = Seed(model);
        SpoKeyValue[] keys = [.. ids.Select(static id => (SpoKeyValue)id)];
        long Measure()
        {
            using var space = model.OpenObjectSpace(Db);
            space.GetObjectByKey<SrbTask>(keys[0]); // opens the connection
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 1; i <= 50; i++)
                Assert.NotNull(space.GetObjectByKey<SrbTask>(keys[i]));
            return (GC.GetAllocatedBytesForCurrentThread() - before) / 50;
        }

        Measure(); // warm-up
        // The JIT replaces the unoptimized code in the background, later on a busy machine; code that is not optimized yet allocates more.
        // So measure until the optimized code runs: an allocation that belongs to the call stays in every round.
        var bytes = Measure();
        for (var round = 0; round < 30 && bytes > GetByKeyMissBudget; round++)
        {
            Thread.Sleep(100);
            bytes = Math.Min(bytes, Measure());
        }
        output.WriteLine($"synchronous get-by-key of a stored row: {bytes} bytes per call");
#if !DEBUG
        Assert.True(bytes <= GetByKeyMissBudget, $"a get by key of a stored row allocated {bytes} bytes");
#endif
    }

    // Card P1.F6.A15b took the task out of this call; the budget keeps it out. Set from measurements without verify mode (2026-12-05, a
    // development PC): 1950 bytes per call, 1956 in one full run. The headroom of about 50 bytes stays under the 72 bytes a task of a synchronous
    // call costs. The former budget, 4400, included the second rendering of verify mode, which grew by 24 bytes with the renderer (custom audit
    // entries or view rules, 8; value aliases, 16) while the call itself stayed at the same 1904 bytes in a probe at those commits and on main.
    private const long GetByKeyMissBudget = 2_000;

    [Fact]
    public void ASynchronousGetByKeyOfATrackedObjectGoesThroughNoTask()
    {
        var model = Model();
        var ids = Seed(model);
        using var space = model.OpenObjectSpace(Db);
        SpoKeyValue key = ids[0];
        Assert.NotNull(space.GetObjectByKey<SrbTask>(key));

        long Measure()
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < 100; i++)
                space.GetObjectByKey<SrbTask>(key);
            return (GC.GetAllocatedBytesForCurrentThread() - before) / 100;
        }

        Measure(); // warm-up
        // The smallest of a few rounds: what a call allocates shows in every round, so the budget of none still holds; something allocated once
        // on this thread while the rest of the suite runs is not the cost of a call.
        var bytes = Enumerable.Range(0, 5).Min(_ => Measure());
        output.WriteLine($"synchronous get-by-key hit: {bytes} bytes per call");
#if !DEBUG
        Assert.True(bytes <= GetByKeyHitBudget, $"a get-by-key hit allocated {bytes} bytes");
#endif
    }

    // 72 bytes per call before the card (the task of the synchronous call), none after.
    private const long GetByKeyHitBudget = 0;

    [Fact]
    public async Task AGetByKeyAsyncOfATrackedObjectReturnsTheTrackedObject()
    {
        var model = Model();
        var ids = Seed(model);
        using var space = model.OpenObjectSpace(Db);
        var first = await space.GetObjectByKeyAsync<SrbTask>(ids[0]);
        Assert.NotNull(first);
        Assert.Same(first, await space.GetObjectByKeyAsync<SrbTask>(ids[0]));
        Assert.Same(first, space.GetObjectByKey<SrbTask>(ids[0]));
        Assert.Null(await space.GetObjectByKeyAsync<SrbTask>(Guid.NewGuid()));
        Assert.Null(space.GetObjectByKey<SrbTask>(Guid.NewGuid()));
    }
}
