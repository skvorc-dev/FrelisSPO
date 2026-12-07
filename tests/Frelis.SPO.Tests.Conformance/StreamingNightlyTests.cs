using System.Runtime.CompilerServices;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// The 200 000-row variant of the streaming memory test (card P1.F18.6c, D-96). It runs only in the nightly build (<c>FRANKENSPO_NIGHTLY=1</c>), never in the merge
/// gate. The bound is about the rows themselves, so parallel tests cannot disturb it: every row the loop has left more than 2 000 rows ago must be collectable at
/// each checkpoint (a materialized list would keep all 200 000 alive), and the same window allocates the same bytes of this thread early and late.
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
            var row = space.CreateObject<StmRow>(i);
            (row.Name, row.Value) = ($"r{i:D6}", i);
            if (i % 5_000 == 0)
                space.CommitChanges();
        }

        space.CommitChanges();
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
