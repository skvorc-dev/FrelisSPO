#pragma warning disable SPO0090 // these tests commit once per pass on purpose: each pass is the commit they count, time or order
#pragma warning disable SPO0091 // one test passes a paged definition on purpose, to see the run-time refusal
using System.Collections.Specialized;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>Card P1.F18.7a: the server-mode collection reads pages through an ObjectSpace of its own.</summary>
public abstract class ServerCollectionTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly RecordingTrace trace = new();

    private SpoModel Model() => new SpoModelBuilder().AddModule<PagingModule>().UseTrace(trace).UseMaxPageSize(10_000)
        .UseStorageFormats(new Frelis.SPO.Abstractions.Schema.SpoStorageFormats { Decimal = Frelis.SPO.Abstractions.Schema.SpoDecimalFormat.ScaledInteger })
        .Build(NewProvider());

    private static void Seed(SpoModel model, ProviderDatabase db, int rows)
    {
        using var space = db.OpenObjectSpace(model);
        for (var i = 1; i <= rows; i++)
        {
            var row = space.CreateObject<PgRow>();
            (row.Name, row.Amount, row.Bucket) = ($"n{i:D5}", 1m, i % 5);
            if (i % 2000 == 0)
                space.CommitChanges();
        }
        space.CommitChanges();
    }

    private int Statements() => trace.Entries.Count(e => e.Id == SpoTraceEvent.CommandStart);

    [ConformanceFact]
    public void ReadingThreeIndexesIsOneCountAndTwoPagesAndTheUsersSpaceDoesNothing()
    {
        var model = Model();
        Seed(model, Db, 10_000);
        using var space = Open(model);
        trace.Clear();

        using var rows = space.CreateServerCollection<PgRow>(q => q.OrderBy(r => r.Name), pageSize: 5000);
        Assert.Equal(10_000, rows.Count);
        Assert.Equal("n00001", rows[0].Name);
        Assert.Equal("n05001", rows[5000].Name);
        Assert.Equal("n05000", rows[4999].Name); // the first page is cached

        Assert.Equal(3, Statements()); // the count and two pages; the user's ObjectSpace ran nothing
        Assert.Equal(10_000, rows.Count); // cached
        Assert.Equal(3, Statements());
    }

    [ConformanceFact]
    public void RowsAreReadOnlyAndAnEditThroughTheUsersSpaceShowsAfterARefresh()
    {
        var model = Model();
        Seed(model, Db, 50);
        using var space = Open(model);
        using var rows = space.CreateServerCollection<PgRow>(q => q.OrderBy(r => r.Name), pageSize: 20);
        var raised = new List<NotifyCollectionChangedAction>();
        rows.CollectionChanged += (_, e) => raised.Add(e.Action);

        var first = rows[0];
        Assert.Equal("SPO1089", Assert.Throws<SpoObjectStateException>(() => first.Name = "x").Code);

        var tracked = space.GetObject(first);
        Assert.NotSame(first, tracked);
        tracked.Name = "a-renamed";
        space.CommitChanges();
        Assert.Equal("n00001", rows[0].Name); // the cache keeps the old page until the refresh

        rows.Refresh();

        Assert.Equal([NotifyCollectionChangedAction.Reset], raised);
        Assert.Equal("a-renamed", rows[0].Name);
        Assert.Equal(50, rows.Count);
        Assert.Equal(50, rows.Count());
    }

    [ConformanceFact]
    public void TheUsersSpaceCanCommitWhileTheCollectionLoadsOnAnotherThread()
    {
        var model = Model();
        Seed(model, Db, 2000);
        using var space = Open(model);
        using var rows = space.CreateServerCollection<PgRow>(q => q.OrderBy(r => r.Name), pageSize: 100);
        using var stop = new CancellationTokenSource();
        using var started = new ManualResetEventSlim();
        var reader = Task.Run(() =>
        {
            var read = 0;
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    rows.Refresh();
                    for (var i = 0; i < 2000; i += 250)
                    {
                        _ = rows[i].Name;
                        read++;
                    }
                    started.Set();
                }
                catch (ArgumentOutOfRangeException)
                {
                    // A refresh between the count and a page can see a different row count while the user commits; a short read is no error here.
                }
            }
            return read;
        });

        Assert.True(started.Wait(TimeSpan.FromSeconds(60))); // the commits below run while the reader thread is reading
        for (var i = 0; i < 20; i++)
        {
            var row = space.CreateObject<PgRow>();
            (row.Name, row.Amount) = ($"z{i:D3}", 2m);
            space.CommitChanges();
        }
        stop.Cancel();

        Assert.True(reader.Result > 0);
        rows.Refresh();
        Assert.Equal(2020, rows.Count);
    }

    [ConformanceFact]
    public void DisposeClosesTheCollectionAndAnyUseAfterwardsIsObjectDisposed()
    {
        var model = Model();
        Seed(model, Db, 10);
        using var space = Open(model);
        var rows = space.CreateServerCollection<PgRow>(q => q.OrderBy(r => r.Name), pageSize: 5);
        Assert.Equal(10, rows.Count);

        rows.Dispose();
        rows.Dispose();

        Assert.Throws<ObjectDisposedException>(() => rows.Count);
        Assert.Throws<ObjectDisposedException>(() => rows[0]);
        Assert.Throws<ObjectDisposedException>(rows.Refresh);
        Assert.Equal(10, space.Query<PgRow>().Count()); // the user's space is unharmed
    }

    [ConformanceFact]
    public void ADefinitionThatPagesProjectsOrGroupsIsTheTypedErrorAndOtherBadArgumentsToo()
    {
        var model = Model();
        using var space = Open(model);

        Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() => space.CreateServerCollection<PgRow>(q => q.OrderBy(r => r.Name).Take(5))).Code);
        Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() => space.CreateServerCollection<PgRow>(q => q.OrderBy(r => r.Name).Skip(5))).Code);
        Assert.Throws<ArgumentOutOfRangeException>(() => space.CreateServerCollection<PgRow>(q => q, pageSize: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => space.CreateServerCollection<PgRow>(q => q, pageSize: 10_001));
        using var rows = space.CreateServerCollection<PgRow>(q => q.Where(r => r.Bucket == 1));
        Assert.Empty(rows);
        Assert.Throws<ArgumentOutOfRangeException>(() => rows[0]);
    }
}
