using System.Collections.Specialized;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>Card P1.F18.7b: the server-mode collection reads neighbors by keyset, sorts and filters, notices a stale count, and has async access.</summary>
public abstract class ServerCollectionBehaviorTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly RecordingTrace trace = new();

    private SpoModel Model() => new SpoModelBuilder().AddModule<PagingModule>().UseTrace(trace)
        .UseStorageFormats(new Frelis.SPO.Abstractions.Schema.SpoStorageFormats { Decimal = Frelis.SPO.Abstractions.Schema.SpoDecimalFormat.ScaledInteger })
        .Build(NewProvider());

    private static void Seed(SpoModel model, ProviderDatabase db, int rows)
    {
        using var space = db.OpenObjectSpace(model);
        for (var i = 1; i <= rows; i++)
        {
            var row = space.CreateObject<PgRow>();
            (row.Name, row.Amount, row.Bucket) = ($"n{i:D5}", 1m, i % 5);
        }
        space.CommitChanges();
    }

    private static string NameAt(int index) => $"n{index + 1:D5}";

    private string[] Sql() => [.. trace.Entries.Where(e => e.Id == SpoTraceEvent.CommandStart).Select(e => e.Command!.Sql)];

    private static List<NotifyCollectionChangedAction> Watch(ISpoServerCollection<PgRow> rows)
    {
        var raised = new List<NotifyCollectionChangedAction>();
        rows.CollectionChanged += (_, e) => raised.Add(e.Action);
        return raised;
    }

    [ConformanceFact]
    public void ScrollingForwardUsesKeysetAfterTheFirstPageAndAJumpUsesOffset()
    {
        var model = Model();
        Seed(model, Db, 1000);
        using var space = Open(model);
        using var rows = space.CreateServerCollection<PgRow>(q => q.OrderBy(r => r.Name), pageSize: 100);
        Assert.Equal(1000, rows.Count);
        trace.Clear();

        for (var page = 0; page < 4; page++)
            Assert.Equal(NameAt(page * 100 + 7), rows[page * 100 + 7].Name);
        var forward = Sql();
        Assert.Equal(4, forward.Length);
        // The first page has no condition after a cursor; every neighbor compares the sort key with the last row of the page before it
        // (the golden files show the exact statements, "server-collection-paging"); none of them skips rows.
        Assert.DoesNotContain(" > ", forward[0], StringComparison.Ordinal);
        Assert.All(forward.Skip(1), sql => Assert.Contains(" > ", sql, StringComparison.Ordinal));

        trace.Clear();
        Assert.Equal(NameAt(850), rows[850].Name); // a jump
        var jump = Assert.Single(Sql());
        Assert.Contains("OFFSET", jump, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(" > ", jump, StringComparison.Ordinal);

        trace.Clear();
        Assert.Equal(NameAt(399), rows[399].Name); // the cached pages answer without a statement
        Assert.Empty(Sql());
        for (var i = 0; i < 1000; i += 37)
            Assert.Equal(NameAt(i), rows[i].Name);
    }

    [ConformanceFact]
    public void ADefinitionWithoutAnOrderStillPagesByOffset()
    {
        var model = Model();
        Seed(model, Db, 30);
        using var space = Open(model);
        using var rows = space.CreateServerCollection<PgRow>(q => q.Where(r => r.Bucket != 9), pageSize: 10);
        Assert.Equal(30, rows.Count);
        Assert.NotNull(rows[15]);
        Assert.NotNull(rows[25]);
        Assert.Equal(30, rows.Count());
    }

    [ConformanceFact]
    public void SortAndFilterChangeTheResultsAndRaiseOneResetEach()
    {
        var model = Model();
        Seed(model, Db, 100);
        using var space = Open(model);
        using var rows = space.CreateServerCollection<PgRow>(q => q.OrderBy(r => r.Name), pageSize: 20);
        var raised = Watch(rows);
        Assert.Equal(NameAt(0), rows[0].Name);

        rows.Sort("Name desc");
        Assert.Equal([NotifyCollectionChangedAction.Reset], raised);
        Assert.Equal(NameAt(99), rows[0].Name);
        Assert.Equal(NameAt(50), rows[49].Name);
        Assert.Equal(NameAt(0), rows[99].Name);

        raised.Clear();
        rows.Filter(SpoFilter.Parse<PgRow>("Bucket eq 1"));
        Assert.Equal([NotifyCollectionChangedAction.Reset], raised);
        Assert.Equal(20, rows.Count);
        Assert.All(rows, r => Assert.Equal(1, r.Bucket));
        Assert.Equal(NameAt(95), rows[0].Name); // the sort stays under the filter
        Assert.Equal(NameAt(0), rows[19].Name);

        raised.Clear();
        rows.Sort(null); // back to the definition's own order, the filter stays
        Assert.Equal([NotifyCollectionChangedAction.Reset], raised);
        Assert.Equal(NameAt(0), rows[0].Name);
        Assert.Equal(20, rows.Count);

        raised.Clear();
        rows.Filter(null);
        Assert.Equal([NotifyCollectionChangedAction.Reset], raised);
        Assert.Equal(100, rows.Count);
    }

    [ConformanceFact]
    public void AHostileOrBadSortOrFilterIsTheTypedErrorAndLeavesTheCollectionAsItWas()
    {
        var model = Model();
        Seed(model, Db, 30);
        using var space = Open(model);
        using var rows = space.CreateServerCollection<PgRow>(q => q.OrderBy(r => r.Name), pageSize: 10);
        var raised = Watch(rows);
        Assert.Equal(NameAt(0), rows[0].Name);
        trace.Clear();

        foreach (var hostile in new[] { "Name; DROP TABLE PgRow --", "Name desc, 1=1", "Name' or '1'='1", "Missing", "Name desc,", "" })
            Assert.Equal("SPO1230", Assert.Throws<SpoFilterSyntaxException>(() => rows.Sort(hostile)).Code);
        Assert.Throws<ArgumentException>(() => rows.Filter(SpoFilter.Parse<KsRow>("Bucket gt 0")));

        Assert.Empty(raised);
        Assert.Empty(Sql());
        Assert.Equal(NameAt(0), rows[0].Name);
        Assert.Equal(30, rows.Count);
        Assert.Equal(30, space.Query<PgRow>().Count()); // nothing reached the table
    }

    [ConformanceFact]
    public void RowsDeletedByAnotherConnectionMakeAShortPageAndTheRecountResetsTheList()
    {
        var model = Model();
        Seed(model, Db, 50);
        using var space = Open(model);
        using var rows = space.CreateServerCollection<PgRow>(q => q.OrderBy(r => r.Name), pageSize: 10);
        var raised = Watch(rows);
        Assert.Equal(50, rows.Count);
        Assert.Equal(NameAt(32), rows[32].Name); // pages 0 to 3 are cached by keyset

        using (var other = Db.OpenObjectSpace(model))
        {
            for (var i = 44; i < 50; i++) // the last six rows
                other.Delete(other.FindObject<PgRow>(r => r.Name == NameAt(i))!);
            other.CommitChanges();
        }

        // Page 4 now has four rows where the count promised ten: the count is stale. It is read again, the list resets once, and the index is gone.
        Assert.Throws<ArgumentOutOfRangeException>(() => rows[47]);
        Assert.Equal([NotifyCollectionChangedAction.Reset], raised);
        Assert.Equal(44, rows.Count);
        Assert.Equal(NameAt(43), rows[43].Name);
        Assert.Throws<ArgumentOutOfRangeException>(() => rows[44]);
        Assert.Equal(NameAt(5), rows[5].Name);
        Assert.Single(raised);
        Assert.Equal([.. Enumerable.Range(0, 44).Select(NameAt)], rows.Select(r => r.Name));
    }

    [ConformanceFact]
    public void AnIndexStillInRangeAfterTheRecountReturnsTheRowThatIsThere()
    {
        var model = Model();
        Seed(model, Db, 50);
        using var space = Open(model);
        using var rows = space.CreateServerCollection<PgRow>(q => q.OrderBy(r => r.Name), pageSize: 10);
        var raised = Watch(rows);
        Assert.Equal(50, rows.Count);

        using (var other = Db.OpenObjectSpace(model))
        {
            for (var i = 25; i < 50; i++) // everything from the third page on, except part of the third
                other.Delete(other.FindObject<PgRow>(r => r.Name == NameAt(i))!);
            other.CommitChanges();
        }

        Assert.Equal(NameAt(22), rows[22].Name); // page 2 holds five rows where ten were promised: recount, then the row that is there
        Assert.Single(raised);
        Assert.Equal(25, rows.Count);
        Assert.Equal(NameAt(24), rows[24].Name);
        Assert.Throws<ArgumentOutOfRangeException>(() => rows[25]);
        Assert.Throws<ArgumentOutOfRangeException>(() => rows[40]);
    }

    [ConformanceFact]
    public async Task TheAsyncMembersWorkInAHostThatRefusesSyncDatabaseCalls()
    {
        var model = Model();
        Seed(model, Db, 300);
        await using var space = Open(model);
        ((SpoObjectSpace)space).IsBrowserHost = true;
        using var rows = space.CreateServerCollection<PgRow>(q => q.OrderBy(r => r.Name), pageSize: 100);
        var raised = Watch(rows);

        Assert.Equal("SPO1091", Assert.Throws<SpoObjectSpaceException>(() => rows.Count).Code);
        Assert.Equal("SPO1091", Assert.Throws<SpoObjectSpaceException>(() => rows[0]).Code);
        Assert.Equal(300, await rows.GetCountAsync());
        Assert.Equal(NameAt(0), (await rows.GetItemAsync(0)).Name);
        Assert.Equal(NameAt(150), (await rows.GetItemAsync(150)).Name); // the neighbor by keyset
        Assert.Equal(NameAt(299), (await rows.GetItemAsync(299)).Name);
        Assert.Equal(300, rows.Count); // cached: no database call, so no refusal
        Assert.Equal(NameAt(150), rows[150].Name);

        rows.Sort("Name desc"); // no database call either
        Assert.Equal(NameAt(299), (await rows.GetItemAsync(0)).Name);
        await rows.RefreshAsync();
        Assert.Equal(2, raised.Count);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => rows.GetItemAsync(300));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => rows.GetItemAsync(-1));

        rows.Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => rows.GetItemAsync(0));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => rows.GetCountAsync());
        await Assert.ThrowsAsync<ObjectDisposedException>(() => rows.RefreshAsync());
        Assert.Throws<ObjectDisposedException>(() => rows.Sort("Name"));
    }
}
