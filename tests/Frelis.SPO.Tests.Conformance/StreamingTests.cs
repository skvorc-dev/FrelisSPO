using System.Runtime.CompilerServices;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("0199e3d3-8c42-7f51-a074-9e1d5c6f7a01")]
public partial class StmOwner : SPOLiteObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

[SpoEntity("0199e3d3-8c42-7f51-a074-9e1d5c6f7a02")]
public partial class StmRow : SPOLiteObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2)] public int Value { get => field; set => SetPropertyValue(nameof(Value), ref field, value); }
    [SpoField(3), SpoAssociation("StmRow-Owner")] public partial StmOwner? Owner { get; set; }
}

public sealed class StreamingModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [StmOwner.SpoMetadata, StmRow.SpoMetadata];
}

/// <summary>Card P1.F18.6a: <c>AsEnumerable</c> and <c>AsAsyncEnumerable</c> over an ObjectSpace query, and the busy rules of an open stream.</summary>
public abstract class StreamingTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private SpoModel Model() => new SpoModelBuilder().AddModule<StreamingModule>().Build(NewProvider());

    private void Seed(SpoModel model, int rows, bool withOwner = false)
    {
        using var space = Open(model);
        StmOwner? owner = null;
        if (withOwner)
        {
            owner = space.CreateObject<StmOwner>(1);
            owner.Name = "o";
        }
        for (var i = 1; i <= rows; i++)
        {
            var row = space.CreateObject<StmRow>(i);
            (row.Name, row.Value, row.Owner) = ($"r{i:D6}", i, owner);
            if (i % 2000 == 0)
                space.CommitChanges();
        }
        space.CommitChanges();
    }

    private static SpoObjectSpaceException Concurrent(Action action) =>
        Assert.Throws<SpoObjectSpaceException>(action);

    [ConformanceFact]
    public void TrackedObjectsStreamInOrderAndAnEditAfterTheLoopSaves()
    {
        var model = Model();
        Seed(model, 50);
        using (var space = Open(model))
        {
            var seen = new List<StmRow>();
            foreach (var row in space.Query<StmRow>().OrderBy(r => r.Value).AsEnumerable())
                seen.Add(row);

            Assert.Equal(Enumerable.Range(1, 50), seen.Select(r => r.Value));
            // The objects are in the identity map: the same instance comes back, and an edit is saved by the commit after the loop.
            Assert.Same(seen[4], space.Query<StmRow>().Single(r => r.Value == 5));
            seen[4].Name = "edited";
            space.CommitChanges();
        }
        using var reader = Open(model);
        Assert.Equal("edited", reader.Query<StmRow>().Single(r => r.Value == 5).Name);
    }

    [ConformanceFact]
    public void ReadOnlyObjectsAreNotTrackedAndRefuseWrites()
    {
        var model = Model();
        Seed(model, 10);
        using var space = Open(model);

        var rows = space.Query<StmRow>().ReadOnly().OrderBy(r => r.Value).AsEnumerable().ToList();

        Assert.Equal(10, rows.Count);
        Assert.Equal("SPO1089", Assert.Throws<SpoObjectStateException>(() => rows[0].Name = "x").Code);
        Assert.NotSame(rows[0], space.Query<StmRow>().First(r => r.Value == 1));
    }

    [ConformanceFact]
    public void AnotherCallWhileTheStreamIsOpenIsConcurrentUseAndTheSpaceWorksAfterwards()
    {
        var model = Model();
        Seed(model, 20, withOwner: true);
        using var space = Open(model);

        using (var stream = space.Query<StmRow>().OrderBy(r => r.Value).AsEnumerable().GetEnumerator())
        {
            Assert.True(stream.MoveNext());
            Assert.Equal("SPO1010", Concurrent(() => space.Query<StmRow>().Count()).Code);
            Assert.Equal("SPO1010", Concurrent(() => space.CommitChanges()).Code);
            Assert.Equal("SPO1010", Concurrent(() => space.CreateObject<StmRow>(999)).Code);
            // A lazy read of a streamed object is a call too.
            Assert.Equal("SPO1010", Concurrent(() => _ = stream.Current.Owner).Code);
            Assert.True(stream.MoveNext()); // the stream itself is unharmed
            Assert.Equal(2, stream.Current.Value);
        }

        Assert.Equal(20, space.Query<StmRow>().Count());
        Assert.Equal("o", space.Query<StmRow>().First().Owner!.Name);
    }

    [ConformanceFact]
    public void ABreakClosesTheReaderAtOnce()
    {
        var model = Model();
        Seed(model, 30);
        using var space = Open(model);

        foreach (var row in space.Query<StmRow>().OrderBy(r => r.Value).AsEnumerable())
            if (row.Value == 3)
                break;

        Assert.Equal(30, space.Query<StmRow>().Count());
        // Another stream starts at once, and a commit works.
        Assert.Equal(30, space.Query<StmRow>().AsEnumerable().Count());
        space.CommitChanges();
    }

    [ConformanceFact]
    public void AThrowInTheLoopClosesTheReader()
    {
        var model = Model();
        Seed(model, 10);
        using var space = Open(model);

        Assert.Throws<InvalidOperationException>(() =>
        {
            foreach (var _ in space.Query<StmRow>().AsEnumerable())
                throw new InvalidOperationException();
        });

        Assert.Equal(10, space.Query<StmRow>().Count());
    }

    [ConformanceFact]
    public void CancelInTheMiddleStopsBeforeTheNextRowAndTheSpaceWorksAfterwards()
    {
        var model = Model();
        Seed(model, 40);
        using var space = Open(model);
        var count = 0;

        Assert.Throws<OperationCanceledException>(() =>
        {
            foreach (var row in space.Query<StmRow>().OrderBy(r => r.Value).AsEnumerable())
            {
                count++;
                if (row.Value == 10)
                    space.Cancel();
            }
        });

        Assert.Equal(10, count);
        Assert.Equal(40, space.Query<StmRow>().Count());
    }

    [ConformanceFact]
    public async Task TheAsyncStreamHasTheSameRulesAndCancelsByToken()
    {
        var model = Model();
        Seed(model, 40);
        using var space = Open(model);

        var values = new List<int>();
        await foreach (var row in space.Query<StmRow>().OrderBy(r => r.Value).AsAsyncEnumerable())
        {
            values.Add(row.Value);
            if (row.Value == 3)
                Assert.Equal("SPO1010", (await Assert.ThrowsAsync<SpoObjectSpaceException>(() => space.Query<StmRow>().CountAsync())).Code);
        }
        Assert.Equal(Enumerable.Range(1, 40), values);

        using var source = new CancellationTokenSource();
        var seen = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var row in space.Query<StmRow>().OrderBy(r => r.Value).AsAsyncEnumerable(source.Token))
            {
                seen++;
                if (row.Value == 5)
                    source.Cancel();
            }
        });
        Assert.Equal(5, seen);
        Assert.Equal(40, await space.Query<StmRow>().CountAsync());

        // A break closes the reader too.
        await foreach (var row in space.Query<StmRow>().OrderBy(r => r.Value).AsAsyncEnumerable())
            if (row.Value == 2)
                break;
        Assert.Equal(40, await space.Query<StmRow>().CountAsync());
    }

    [ConformanceFact]
    public void ProjectionsStreamAndAPagedIncludeIsRefused()
    {
        var model = Model();
        Seed(model, 12, withOwner: true);
        using var space = Open(model);

        var names = space.Query<StmRow>().Where(r => r.Value > 10).OrderBy(r => r.Value).Select(r => new { r.Name, r.Value }).AsEnumerable().ToList();
        Assert.Equal(["r000011", "r000012"], names.Select(n => n.Name));

        // Include streams in chunks (card P1.F18.6b); a paged query has no keys to chunk and is refused, releasing the space.
        Assert.Equal(12, space.Query<StmRow>().Include(r => r.Owner).AsEnumerable().Count());
        Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<StmRow>().OrderBy(r => r.Value).Take(3).Include(r => r.Owner).AsEnumerable().ToList()).Code);
        Assert.Equal(12, space.Query<StmRow>().Count());
    }

    [ConformanceFact]
    public void ReadOnlyStreamingOfManyRowsKeepsAllocationsPerRowFlatAndStreamedRowsCollectable()
    {
        var model = Model();
        Seed(model, 20_000);
        using var space = Open(model);
        var query = space.Query<StmRow>().ReadOnly().OrderBy(r => r.Value);

        var (rows, firstWindow, lastWindow, samples) = StreamAll(query);

        Assert.Equal(20_000, rows);
        // The same 5 000-row window allocates the same bytes early and late (within 25 %): nothing accumulates per row.
        Assert.InRange(lastWindow, firstWindow * 3 / 4, firstWindow * 5 / 4);

        // Nothing of the streamed rows is kept. Weak references observe only these rows, so parallel tests cannot disturb the check
        // (a process-wide GC.GetTotalMemory difference could).
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.Equal(20, samples.Count);
        Assert.DoesNotContain(samples, s => s.IsAlive);
    }

    // Own frame, so no local of the test keeps a streamed row (or the enumerator) alive afterwards.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (int Rows, long FirstWindow, long LastWindow, List<WeakReference> Samples) StreamAll(IQueryable<StmRow> query)
    {
        long firstWindow = 0, lastWindow = 0, mark = 0;
        var rows = 0;
        var samples = new List<WeakReference>();
        foreach (var row in query.AsEnumerable())
        {
            rows++;
            if (rows == 2_000)
                mark = GC.GetAllocatedBytesForCurrentThread();
            else if (rows == 7_000)
                firstWindow = GC.GetAllocatedBytesForCurrentThread() - mark;
            else if (rows == 15_000)
                mark = GC.GetAllocatedBytesForCurrentThread();
            else if (rows == 20_000)
                lastWindow = GC.GetAllocatedBytesForCurrentThread() - mark;
            // Never the last row: the loop variable may still reference it until the method returns.
            if (rows % 1_000 == 500)
                samples.Add(new WeakReference(row));
            _ = row.Value;
        }
        return (rows, firstWindow, lastWindow, samples);
    }
}
