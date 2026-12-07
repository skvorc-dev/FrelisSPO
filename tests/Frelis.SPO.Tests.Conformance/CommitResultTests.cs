#pragma warning disable SPO0090 // these tests commit once per pass on purpose: each pass is the commit they count, time or order
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>The commit result (card P1.F11.1, D-80): what <c>CommitChanges</c> returns and the event and the errors share.</summary>
public abstract class CommitResultTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly List<string> _log = [];
    private Action? _beforeCommit;

    private SpoModel Model() =>
        new SpoModelBuilder().AddModule<AggregatedModule>().AddModule<ManyToManyModule>().Build(CommitFaultProvider.Wrap(NewProvider(),
            beforeCommit: () => _beforeCommit?.Invoke(), onBegin: () => _log.Add("begin"), onWrite: w => _log.Add(w.Split(':')[0])));

    private sealed record Seeded(Guid Updated, Guid Owner, Guid[] OwnerLines, Guid Single, Guid Restored, Guid Purged, Guid Post, Guid Tag1, Guid Tag2);

    private Seeded Seed(SpoModel model)
    {
        AgScript.Reset();
        Guid updated, owner, single, restored, purged;
        Guid[] lines;
        Guid post, tag1, tag2;
        using (var space = Open(model))
        {
            AgInvoice Invoice(int number)
            {
                var invoice = space.CreateObject<AgInvoice>();
                invoice.Number = number;
                return invoice;
            }

            var (u, o, s, r, p) = (Invoice(1), Invoice(2), Invoice(3), Invoice(4), Invoice(5));
            var ownedLines = new[] { 21, 22 }.Select(number =>
            {
                var line = space.CreateObject<AgLine>();
                (line.Number, line.Invoice) = (number, o);
                return line;
            }).ToArray();
            var mmPost = space.CreateObject<MmPost>();
            mmPost.Title = "post";
            var (t1, t2) = (space.CreateObject<MmTag>(), space.CreateObject<MmTag>());
            (t1.Name, t2.Name) = ("t1", "t2");
            mmPost.Tags.Add(t1);
            space.CommitChanges();
            space.Delete(r);
            space.CommitChanges();
            (updated, owner, single, restored, purged) = (u.Id, o.Id, s.Id, r.Id, p.Id);
            lines = [.. ownedLines.Select(l => l.Id)];
            (post, tag1, tag2) = (mmPost.Id, t1.Id, t2.Id);
        }
        _log.Clear();
        return new(updated, owner, lines, single, restored, purged, post, tag1, tag2);
    }

    [ConformanceFact]
    public void OneCommitListsEveryKindOfChangeAndTheLinks()
    {
        var model = Model();
        var data = Seed(model);
        using var space = Open(model);
        var first = space.CreateObject<AgInvoice>();
        var second = space.CreateObject<AgInvoice>();
        (first.Number, second.Number) = (10, 11);
        space.GetObjectByKey<AgInvoice>(data.Updated)!.Number = 100;
        space.Delete(space.GetObjectByKey<AgInvoice>(data.Single)!);
        space.Delete(space.GetObjectByKey<AgInvoice>(data.Owner)!); // its two lines follow
        space.Restore(space.Query<AgInvoice>().IncludeDeleted().Single(i => i.Number == 4));
        var toPurge = space.GetObjectByKey<AgInvoice>(data.Purged)!;
        space.Delete(toPurge);
        space.Purge(toPurge);
        var post = space.GetObjectByKey<MmPost>(data.Post)!;
        post.Tags.Add(space.GetObjectByKey<MmTag>(data.Tag2)!);
        post.Tags.Remove(space.GetObjectByKey<MmTag>(data.Tag1)!);

        var result = space.CommitChanges();

        Assert.Equal([first.Id, second.Id], result.Inserted.Select(o => ((AgInvoice)o).Id));
        Assert.Equal([data.Updated], result.Updated.Select(o => ((AgInvoice)o).Id));
        Assert.Equal([data.Restored], result.Restored.Select(o => ((AgInvoice)o).Id));
        Assert.Equal([data.Purged], result.Purged.Select(o => ((AgInvoice)o).Id));
        // The owner's cascade is listed: the two lines and the owner, besides the invoice that was deleted on its own.
        Assert.Equal(4, result.Deleted.Count(o => o is AgInvoice or AgLine));
        Assert.Equal(2, result.Deleted.OfType<AgLine>().Count());
        Assert.Contains(result.Deleted, o => o is AgInvoice invoice && invoice.Id == data.Owner);
        Assert.Contains(result.Deleted, o => o is AgInvoice invoice && invoice.Id == data.Single);
        Assert.Equal(9, result.Count);
        Assert.False(result.IsEmpty);
        Assert.False(result.IsPending);
        Assert.Equal(2, result.LinkChanges.Count);
        Assert.All(result.LinkChanges, change => Assert.Equal("MmPost-Tags", change.Association));
        Assert.Contains(result.LinkChanges, c => c.Added && Key(c.First, c.Second, data.Tag2) && Key(c.First, c.Second, data.Post));
        Assert.Contains(result.LinkChanges, c => !c.Added && Key(c.First, c.Second, data.Tag1) && Key(c.First, c.Second, data.Post));
    }

    private static bool Key(Abstractions.Entities.SpoKeyValue first, Abstractions.Entities.SpoKeyValue second, Guid id) =>
        first.Equals(Abstractions.Entities.SpoKeyValue.FromGuid(id)) || second.Equals(Abstractions.Entities.SpoKeyValue.FromGuid(id));

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SyncAndAsyncReturnEqualResultsAndTheEventCarriesTheSameInstance(bool async)
    {
        var model = Model();
        Seed(model);
        await using var space = Open(model);
        SpoCommittedEventArgs? committed = null;
        space.Committed += (_, e) => committed = e;
        space.CreateObject<AgInvoice>().Number = 7;
        space.CreateObject<AgInvoice>().Number = 8;

        var result = async ? await space.CommitChangesAsync() : space.CommitChanges();

        Assert.Equal(2, result.Inserted.Count);
        Assert.Equal(0, result.Updated.Count + result.Deleted.Count + result.Restored.Count + result.Purged.Count);
        Assert.Same(result, committed!.Result);
        Assert.Equal(result.Inserted, committed.Inserted);
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFaultAtCommitGivesTheUncertainErrorTheSameResult(bool async)
    {
        var model = Model();
        Seed(model);
        var space = Open(model);
        space.CreateObject<AgInvoice>().Number = 7;
        _beforeCommit = () => throw new InvalidOperationException("the connection dropped");

        var uncertain = async
            ? await Assert.ThrowsAsync<SpoCommitUncertainException>(() => space.CommitChangesAsync())
            : Assert.Throws<SpoCommitUncertainException>(space.CommitChanges);

        Assert.Single(uncertain.Result.Inserted);
        Assert.Equal(uncertain.Changes.Count, uncertain.Result.Count);
        await space.DisposeAsync();
    }

    [ConformanceFact]
    public void AnAfterCommitHookFailureStillCarriesTheResult()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        SpoCommitResult? seen = null;
        space.Committed += (_, e) =>
        {
            seen = e.Result;
            throw new InvalidOperationException("a handler failed");
        };
        space.CreateObject<AgInvoice>().Number = 7;

        var failure = Assert.Throws<SpoAfterCommitException>(space.CommitChanges);

        Assert.Same(seen, failure.Result);
        Assert.Single(failure.Result.Inserted);
    }

    [ConformanceFact]
    public void ACommitWithNothingToSaveReturnsTheSharedEmptyResultAndRunsNoSql()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        SpoCommitResult? committed = null;
        space.Committed += (_, e) => committed = e.Result;

        Assert.Same(SpoCommitResult.Empty, space.CommitChanges());
        Assert.Same(SpoCommitResult.Empty, committed);
        Assert.Empty(_log);
        Assert.True(SpoCommitResult.Empty.IsEmpty);
        Assert.Equal(0, SpoCommitResult.Empty.Count);
        Assert.False(SpoCommitResult.Empty.IsPending);
    }

    [ConformanceFact]
    public void ACommitThatCommittingEmptiedReturnsEmptyAndOpensNoTransaction()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        space.Committing += (_, e) =>
        {
            foreach (var pending in e.Pending)
                e.Exclude(pending);
        };
        space.CreateObject<AgInvoice>().Number = 7;

        Assert.Same(SpoCommitResult.Empty, space.CommitChanges());
        Assert.Empty(_log);
    }

    [ConformanceFact]
    public void AnEmptyCommitCreatesNoResultObject()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        space.CommitChanges();
        var results = ((SpoObjectSpace)space).ResultsBuilt;

        for (var i = 0; i < 100; i++)
            space.CommitChanges();

        Assert.Equal(results, ((SpoObjectSpace)space).ResultsBuilt);
    }

    [ConformanceFact]
    public void AnInnerCommitIsPendingAndTheBlockCommittedEventHasTheCombinedSetOnce()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var events = new List<SpoCommittedEventArgs>();
        space.Committed += (_, e) => events.Add(e);
        SpoCommitResult? first = null, second = null;

        space.ExecuteInTransaction(_ =>
        {
            space.CreateObject<AgInvoice>().Number = 7;
            first = space.CommitChanges();
            space.CreateObject<AgInvoice>().Number = 8;
            second = space.CommitChanges();
        });

        Assert.True(first!.IsPending);
        Assert.True(second!.IsPending);
        Assert.Single(first.Inserted);
        Assert.Single(second.Inserted);
        var one = Assert.Single(events);
        Assert.False(one.Result.IsPending);
        Assert.Equal(2, one.Result.Inserted.Count);
    }

    [ConformanceFact]
    public void AfterAnOuterRollbackNothingIsAcceptedAndNoCommittedEventRuns()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var events = 0;
        space.Committed += (_, _) => events++;
        SpoCommitResult? inner = null;

        Assert.Throws<InvalidOperationException>(() => space.ExecuteInTransaction(_ =>
        {
            space.CreateObject<AgInvoice>().Number = 7;
            inner = space.CommitChanges();
            throw new InvalidOperationException("roll back");
        }));

        Assert.True(inner!.IsPending);
        Assert.Equal(0, events);
        Assert.Empty(space.Query<AgInvoice>().Where(i => i.Number == 7).ToList());
    }
}
