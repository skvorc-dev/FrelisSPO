using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("0199e3e4-9d53-7a62-b185-af2e6d7a8b01")]
public partial class CsOwner : SPOLiteObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoAssociation("CsItem-Owner")] public partial SpoCollection<CsItem> Items { get; }
}

[SpoEntity("0199e3e4-9d53-7a62-b185-af2e6d7a8b02")]
public partial class CsItem : SPOLiteObject<int>
{
    [SpoField(1)] public int Qty { get => field; set => SetPropertyValue(nameof(Qty), ref field, value); }
    [SpoField(2), SpoAssociation("CsItem-Owner")] public partial CsOwner? Owner { get; set; }
}

public sealed class ChunkedStreamingModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [CsOwner.SpoMetadata, CsItem.SpoMetadata];
}

/// <summary>Card P1.F18.6b: chunked streaming with <c>Include</c>, and with an explicit chunk size.</summary>
public abstract class ChunkedStreamingTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly RecordingTrace trace = new();

    private SpoModel Model() => new SpoModelBuilder().AddModule<ChunkedStreamingModule>().UseTrace(trace).Build(NewProvider());

    // Owners 1..n named o0001.., each with two items of quantities 10*id and 10*id+1.
    private static void Seed(SpoModel model, ProviderDatabase db, int owners)
    {
        using var space = db.OpenObjectSpace(model);
        for (var i = 1; i <= owners; i++)
        {
            var owner = space.CreateObject<CsOwner>(i);
            owner.Name = $"o{i:D4}";
            for (var k = 0; k < 2; k++)
            {
                var item = space.CreateObject<CsItem>(2 * i + k);
                (item.Qty, item.Owner) = (10 * i + k, owner);
            }
            if (i % 250 == 0)
                space.CommitChanges();
        }
        space.CommitChanges();
    }

    [ConformanceFact]
    public void AnIncludeStreamsInChunksOfKeysAndKeyedLoadsAndEqualsTheBufferedRead()
    {
        var model = Model();
        Seed(model, Db, 1000);
        using var space = Open(model);
        var expected = space.Query<CsOwner>().Include(o => o.Items).OrderBy(o => o.Name).ToList()
            .Select(o => (o.Name, Qty: o.Items.Sum(i => i.Qty))).ToList();
        using var other = Open(model);
        trace.Clear();

        var streamed = other.Query<CsOwner>().Include(o => o.Items).OrderBy(o => o.Name).AsEnumerable(100)
            .Select(o => (o.Name, Qty: o.Items.Sum(i => i.Qty))).ToList();

        Assert.Equal(expected, streamed);
        // The keys, then ten chunks of one item query and one keyed load each; no statement overlaps another (each ends before the next starts).
        Assert.Equal(1 + 10 + 10, trace.Entries.Count(e => e.Id == SpoTraceEvent.CommandStart));
        Assert.Equal(trace.Entries.Count(e => e.Id == SpoTraceEvent.CommandStart), trace.Entries.Count(e => e.Id == SpoTraceEvent.CommandFinish));
        var open = 0;
        foreach (var entry in trace.Entries)
        {
            open += entry.Id == SpoTraceEvent.CommandStart ? 1 : entry.Id == SpoTraceEvent.CommandFinish ? -1 : 0;
            Assert.InRange(open, 0, 1);
        }
    }

    [ConformanceFact]
    public void PlainAsEnumerableWithIncludeRunsInChunksToo()
    {
        var model = Model();
        Seed(model, Db, 250);
        using var space = Open(model);
        trace.Clear();

        var owners = space.Query<CsOwner>().Include(o => o.Items).OrderBy(o => o.Name).AsEnumerable().ToList();

        Assert.Equal(250, owners.Count);
        Assert.All(owners, o => Assert.Equal(2, o.Items.Count));
        Assert.Equal(1 + 3 + 3, trace.Entries.Count(e => e.Id == SpoTraceEvent.CommandStart)); // chunks of 100: 100, 100, 50
    }

    [ConformanceFact]
    public void ACommitInsideTheLoopWorksAndItsChangeShowsInLaterChunks()
    {
        var model = Model();
        Seed(model, Db, 300);
        using var space = Open(model);
        var names = new List<string>();

        foreach (var owner in space.Query<CsOwner>().OrderBy(o => o.Name).AsEnumerable(100))
        {
            names.Add(owner.Name);
            if (owner.Name == "o0001")
            {
                var later = space.Query<CsOwner>().Single(o => o.Id == 250);
                later.Name = "o0250-changed";
                space.CommitChanges(); // the space is idle between the hand-outs of a chunk
            }
        }

        Assert.Equal(300, names.Count);
        Assert.Contains("o0250-changed", names);
        Assert.DoesNotContain("o0250", names);
    }

    [ConformanceFact]
    public async Task TheAsyncFormStreamsAndCancelsBetweenChunks()
    {
        var model = Model();
        Seed(model, Db, 300);
        using var space = Open(model);

        var count = 0;
        await foreach (var _ in space.Query<CsOwner>().Include(o => o.Items).OrderBy(o => o.Name).AsAsyncEnumerable(100))
            count++;
        Assert.Equal(300, count);

        using var source = new CancellationTokenSource();
        var seen = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var _ in space.Query<CsOwner>().OrderBy(o => o.Name).AsAsyncEnumerable(100, source.Token))
            {
                if (++seen == 150)
                    source.Cancel();
            }
        });
        Assert.Equal(200, seen); // the chunk in hand is delivered, the next one is not read
        Assert.Equal(300, await space.Query<CsOwner>().CountAsync());
    }

    [ConformanceFact]
    public void FiltersAndAReadOnlyQueryChunkAndOtherShapesAreRefused()
    {
        var model = Model();
        Seed(model, Db, 120);
        using var space = Open(model);

        var rows = space.Query<CsOwner>().ReadOnly().Where(o => o.Id > 20).OrderByDescending(o => o.Id).AsEnumerable(30).ToList();
        Assert.Equal(100, rows.Count);
        Assert.Equal(120, rows[0].Id);

        Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<CsOwner>().OrderBy(o => o.Id).Take(5).AsEnumerable(10).ToList()).Code);
        Assert.Throws<ArgumentOutOfRangeException>(() => space.Query<CsOwner>().AsEnumerable(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => space.Query<CsOwner>().AsEnumerable(1001));
    }
}
