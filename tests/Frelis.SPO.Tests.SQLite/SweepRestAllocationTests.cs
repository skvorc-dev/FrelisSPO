using System.Diagnostics;
using System.Globalization;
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
    private static SpoModel Model(ProviderDatabase database)
    {
        var model = new SpoModelBuilder().AddModule<SrbModule>().Build(database.CreateProvider());
        model.StatementCache!.Verify = false; // Safe: the SQLite model of a test has a statement cache
        return model;
    }

    private static List<Guid> Seed(SpoModel model, ProviderDatabase database)
    {
        var ids = new List<Guid>();
        using var space = model.OpenObjectSpace(database);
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
        var model = Model(Db);
        Seed(model, Db);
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
    public async Task ASynchronousGetByKeyOfAStoredRowGoesThroughNoTask()
    {
        // Microsoft.Data.Sqlite boxes CommandBehavior while its methods are quick-JITted. Optimized code removes
        // those boxes, but the tier reached depends on the earlier tests in the host. Measure in a fresh process
        // whose JIT optimizes once, so the budget reflects the same code every time rather than waiting for promotion.
        var start = new ProcessStartInfo
        {
            FileName = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.ArgumentList.Add(typeof(SweepRestAllocationTests).Assembly.Location);
        start.ArgumentList.Add(AllocationProbeProgram.GetByKey);
        start.Environment["DOTNET_TieredCompilation"] = "0";
        start.Environment["COMPlus_TieredCompilation"] = "0";
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start the allocation probe.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
            throw;
        }
        var text = await stdout;
        Assert.True(process.ExitCode == 0, await stderr);
        var bytes = long.Parse(text.Trim(), CultureInfo.InvariantCulture);
        output.WriteLine($"synchronous get-by-key of a stored row: {bytes} bytes per call");
#if !DEBUG
        Assert.True(bytes <= GetByKeyMissBudget, $"a get by key of a stored row allocated {bytes} bytes");
#endif
    }

    internal static long MeasureStoredRowAllocation()
    {
        using var database = new SqliteDatabase();
        var model = Model(database);
        var ids = Seed(model, database);
        SpoKeyValue[] keys = [.. ids.Select(static id => (SpoKeyValue)id)];
        long Measure()
        {
            using var space = model.OpenObjectSpace(database);
            space.GetObjectByKey<SrbTask>(keys[0]); // opens the connection
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 1; i <= 50; i++)
                Assert.NotNull(space.GetObjectByKey<SrbTask>(keys[i]));
            return (GC.GetAllocatedBytesForCurrentThread() - before) / 50;
        }

        Measure(); // warm-up
        return Measure();
    }

    // Card P1.F6.A15b took the task out of this call. The fixed-JIT child measured 1,758 bytes with the typed
    // callback and key, down from 1,910. The 42-byte headroom still catches the 72 bytes of a synchronous Task.
    private const long GetByKeyMissBudget = 1_800;

    [Fact]
    public void ASynchronousGetByKeyOfATrackedObjectGoesThroughNoTask()
    {
        var model = Model(Db);
        var ids = Seed(model, Db);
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
        var model = Model(Db);
        var ids = Seed(model, Db);
        using var space = model.OpenObjectSpace(Db);
        var first = await space.GetObjectByKeyAsync<SrbTask>(ids[0]);
        Assert.NotNull(first);
        Assert.Same(first, await space.GetObjectByKeyAsync<SrbTask>(ids[0]));
        Assert.Same(first, space.GetObjectByKey<SrbTask>(ids[0]));
        Assert.Null(await space.GetObjectByKeyAsync<SrbTask>(Guid.NewGuid()));
        Assert.Null(space.GetObjectByKey<SrbTask>(Guid.NewGuid()));
    }
}
