using System.Runtime.CompilerServices;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// Provider tests for large saves and streaming reads. They run only with <c>FRANKENSPO_NIGHTLY=1</c>. The 200 000-row streaming memory
/// test (card P1.F18.6c, D-96) measures row lifetime and compares per-thread allocation during equal windows early and late in the stream.
/// </summary>
public abstract class StreamingNightlyTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private const int Rows = 200_000;
    private const int Checkpoint = 20_000;
    private const int Behind = 2_000;

    private SpoModel Model() => new SpoModelBuilder().AddModule<StreamingModule>().Build(NewProvider());

    private void Seed(SpoModel model)
    {
        using var space = Open(model);
        for (var i = 1; i <= Rows; i++)
        {
            StageRow(space, i);
            if (i % 5_000 == 0)
                space.CommitChanges();
        }

        space.CommitChanges();
    }

    private static void StageRow(ISpoObjectSpace space, int ordinal)
    {
        var row = space.CreateObject<StmRow>(ordinal);
        (row.Name, row.Value) = ($"r{ordinal:D6}", ordinal);
    }

    [ConformanceNightlyFact]
    public async Task OneSavePersistsTenThousandObjects()
    {
        const int rows = 10_000;
        using var model = Model();
        await using (var write = Open(model))
        {
            for (var ordinal = 1; ordinal <= rows; ordinal++)
                StageRow(write, ordinal);

            var result = await write.CommitChangesAsync();
            Assert.Equal(rows, result.Inserted.Count);
        }

        await AssertOrderedStreamAsync(model, rows);
    }

    [ConformanceNightlyFact]
    public async Task OrderedAsyncStreamDeliversOneHundredThousandRows()
    {
        const int rows = 100_000;
        const int batchSize = 5_000;
        using var model = Model();
        for (var first = 1; first <= rows; first += batchSize)
        {
            await using var write = Open(model);
            for (var ordinal = first; ordinal < first + batchSize; ordinal++)
                StageRow(write, ordinal);

            var result = await write.CommitChangesAsync();
            Assert.Equal(batchSize, result.Inserted.Count);
        }

        await AssertOrderedStreamAsync(model, rows);
    }

    private async Task AssertOrderedStreamAsync(SpoModel model, int expectedRows)
    {
        await using var read = Open(model);
        var query = read.Query<StmRow>().ReadOnly().OrderBy(row => row.Value);
        var delivered = 0;
        long checksum = 0;
        await foreach (var row in query.AsAsyncEnumerable())
        {
            delivered++;
            Assert.Equal(delivered, row.Id);
            Assert.Equal(delivered, row.Value);
            Assert.Equal($"r{delivered:D6}", row.Name);
            checksum += row.Value;
        }

        Assert.Equal(expectedRows, delivered);
        Assert.Equal((long)expectedRows * (expectedRows + 1) / 2, checksum);
        Assert.Equal(expectedRows, read.Query<StmRow>().Count());
    }

    [ConformanceNightlyFact]
    public void StreamingTwoHundredThousandRowsKeepsMemoryBoundedAndAllocationsPerRowFlat()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);

        var (rows, firstWindow, lastWindow, alive, checkpoints) = StreamAll(space.Query<StmRow>().ReadOnly().OrderBy(r => r.Value));

        Assert.Equal(Rows, rows);
        Assert.Equal(Rows / Checkpoint, checkpoints);
        // Nothing the loop left behind is kept: a materialized result would have held every row until the end.
        Assert.Equal(0, alive);
        // The same 10 000-row window allocates the same bytes early and late (within 25 %): nothing accumulates per row.
        Assert.InRange(lastWindow, firstWindow * 3 / 4, firstWindow * 5 / 4);
    }

    // Own frame, so no local of the test keeps a streamed row (or the enumerator) alive afterwards. The weak references observe only these rows, so another test's
    // garbage cannot change the count (a process-wide GC.GetTotalMemory difference could).
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (int Rows, long FirstWindow, long LastWindow, int Alive, int Checkpoints) StreamAll(IQueryable<StmRow> query)
    {
        long firstWindow = 0, lastWindow = 0, mark = 0;
        var rows = 0;
        var alive = 0;
        var checkpoints = 0;
        var samples = new List<(int At, WeakReference Row)>();
        foreach (var row in query.AsEnumerable())
        {
            rows++;
            if (rows == 20_000)
                mark = GC.GetAllocatedBytesForCurrentThread();
            else if (rows == 30_000)
                firstWindow = GC.GetAllocatedBytesForCurrentThread() - mark;
            else if (rows == 180_000)
                mark = GC.GetAllocatedBytesForCurrentThread();
            else if (rows == 190_000)
                lastWindow = GC.GetAllocatedBytesForCurrentThread() - mark;
            // Never the current row: the loop variable references it until the next iteration.
            if (rows % 1_000 == 500)
                samples.Add((rows, new WeakReference(row)));
            _ = row.Value;
            if (rows % Checkpoint == 0)
            {
                checkpoints++;
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                alive += samples.Count(s => s.At <= rows - Behind && s.Row.IsAlive);
            }
        }

        return (rows, firstWindow, lastWindow, alive, checkpoints);
    }
}
