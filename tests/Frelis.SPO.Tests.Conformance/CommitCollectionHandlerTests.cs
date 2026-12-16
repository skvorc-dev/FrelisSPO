using System.Collections.Specialized;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// Card P1.COLLCHG: what a <c>CollectionChanged</c> handler does while a commit takes deleted objects out of their collections is
/// pending for the next commit, and a handler that throws leaves the commit complete.
/// </summary>
public abstract class CommitCollectionHandlerTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private SpoModel Model() => new SpoModelBuilder().AddModule<AggregatedModule>().Build(NewProvider());

    private (Guid One, Guid Two) Seed(SpoModel model)
    {
        AgScript.Reset();
        using var space = Open(model);
        var one = space.CreateObject<AgInvoice>();
        var two = space.CreateObject<AgInvoice>();
        (one.Number, two.Number) = (1, 2);
        foreach (var (invoice, number) in new[] { (one, 11), (one, 12), (two, 21) })
        {
            var line = space.CreateObject<AgLine>();
            (line.Number, line.Invoice) = (number, invoice);
        }
        var note = space.CreateObject<AgNote>();
        (note.Text, note.Invoice) = ("a", one);
        space.CommitChanges();
        return (one.Id, two.Id);
    }

    // Runs edit once, at the first removal from a collection.
    private static void OnFirstRemove(INotifyCollectionChanged collection, Action edit)
    {
        var done = false;
        collection.CollectionChanged += (_, e) =>
        {
            if (done || e.Action != NotifyCollectionChangedAction.Remove)
                return;
            done = true;
            edit();
        };
    }

    [ConformanceFact]
    public async Task AnEditMadeWhileADeletedChildLeavesItsCollectionIsWrittenByTheNextCommit()
    {
        var model = Model();
        var data = Seed(model);
        await using var space = Open(model);
        var one = (await space.GetObjectByKeyAsync<AgInvoice>(data.One))!;
        var two = (await space.GetObjectByKeyAsync<AgInvoice>(data.Two))!;
        await one.Lines.LoadAsync();
        await two.Lines.LoadAsync();
        var gone = one.Lines.Single(l => l.Number == 11);
        var kept = one.Lines.Single(l => l.Number == 12);
        var other = two.Lines.Single();
        OnFirstRemove(one.Lines, () => (kept.Number, other.Number, two.Number) = (120, 210, 20));

        space.Delete(gone);
        (kept.Number, other.Number, two.Number) = (13, 22, 3);
        await space.CommitChangesAsync();

        Assert.Equal(120, kept.Number);
        await space.CommitChangesAsync();
        await using var fresh = Open(model);
        Assert.Equal(20, (await fresh.GetObjectByKeyAsync<AgInvoice>(data.Two))!.Number);
        Assert.Equal(120, (await fresh.GetObjectByKeyAsync<AgLine>(kept.Id))!.Number);
        Assert.Equal(210, (await fresh.GetObjectByKeyAsync<AgLine>(other.Id))!.Number);
    }

    [ConformanceFact]
    public async Task AnEditMadeDuringACascadeDeleteIsWrittenByTheNextCommit()
    {
        var model = Model();
        var data = Seed(model);
        await using var space = Open(model);
        var one = (await space.GetObjectByKeyAsync<AgInvoice>(data.One))!;
        var two = (await space.GetObjectByKeyAsync<AgInvoice>(data.Two))!;
        await one.Lines.LoadAsync();
        await two.Lines.LoadAsync();
        var other = two.Lines.Single();
        OnFirstRemove(one.Lines, () => (other.Number, two.Number) = (210, 20));

        space.Delete(one);
        (other.Number, two.Number) = (22, 3);
        await space.CommitChangesAsync();
        await space.CommitChangesAsync();

        await using var fresh = Open(model);
        Assert.Equal(20, (await fresh.GetObjectByKeyAsync<AgInvoice>(data.Two))!.Number);
        Assert.Equal(210, (await fresh.GetObjectByKeyAsync<AgLine>(other.Id))!.Number);
    }

    [ConformanceFact]
    public async Task AThrowingCollectionHandlerIsReportedAfterTheWholeCommitIsAccepted()
    {
        var model = Model();
        var data = Seed(model);
        await using var space = Open(model);
        var one = (await space.GetObjectByKeyAsync<AgInvoice>(data.One))!;
        var two = (await space.GetObjectByKeyAsync<AgInvoice>(data.Two))!;
        await one.Lines.LoadAsync();
        await two.Lines.LoadAsync();
        var (first, second) = (one.Lines.Single(l => l.Number == 11), one.Lines.Single(l => l.Number == 12));
        one.Lines.CollectionChanged += (_, _) => throw new InvalidOperationException("handler");

        space.Delete(first);
        space.Delete(second);
        two.Number = 3;
        var error = await Assert.ThrowsAsync<SpoAfterCommitException>(() => space.CommitChangesAsync());

        Assert.All(error.InnerExceptions, e => Assert.Equal("handler", e.Message));
        Assert.Empty(one.Lines);
        Assert.Empty(space.ModifiedObjects);
        await using var fresh = Open(model);
        Assert.Equal(3, (await fresh.GetObjectByKeyAsync<AgInvoice>(data.Two))!.Number);
    }

    [ConformanceFact]
    public async Task AThrowingCollectionHandlerBehindABlockCommitLeavesNothingHalfAccepted()
    {
        var model = Model();
        var data = Seed(model);
        await using var space = Open(model);
        var one = (await space.GetObjectByKeyAsync<AgInvoice>(data.One))!;
        await one.Lines.LoadAsync();
        var (first, second) = (one.Lines.Single(l => l.Number == 11), one.Lines.Single(l => l.Number == 12));
        one.Lines.CollectionChanged += (_, _) => throw new InvalidOperationException("handler");

        await Assert.ThrowsAsync<SpoAfterCommitException>(() => space.ExecuteInTransactionAsync(async _ =>
        {
            space.Delete(first);
            space.Delete(second);
            await space.CommitChangesAsync();
        }));

        Assert.Empty(one.Lines);
        Assert.Empty(space.ModifiedObjects);
    }
}
