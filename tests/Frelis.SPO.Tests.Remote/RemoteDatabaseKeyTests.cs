using System.ComponentModel;
using System.Text;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Remote;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.Remote;

public abstract class RemoteDatabaseKeyTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    [ConformanceFact]
    public async Task PendingReferencesAndLinksUseTheGeneratedKeys()
    {
        var model = new SpoModelBuilder().AddModule<DkReferenceModule>().Build(NewProvider());
        await using var space = Open(model);
        var line = space.CreateObject<DkLine>();
        var order = space.CreateObject<DkOrder>();
        var tag = space.CreateObject<DkTag>();
        var ring = space.CreateObject<DkRing>();
        var otherRing = space.CreateObject<DkRing>();
        order.Code = "order";
        (line.Order, ring.Next, otherRing.Next) = (order, otherRing, ring);
        (ring.Name, otherRing.Name) = ("pending:0", "b");
        order.Tags.Add(tag);

        await space.CommitChangesAsync();

        Assert.True(order.Id > 0 && line.Id > 0 && ring.Id > 0 && otherRing.Id > 0);
        Assert.Same(order, line.Order);
        Assert.Same(ring, otherRing.Next);
        Assert.Same(order, await space.GetObjectByKeyAsync<DkOrder>(order.Id));
        Assert.Empty(space.ModifiedObjects);
        Assert.Single(Db.Rows("""SELECT "Id" FROM "DkOrder" """));
        Assert.Single(Db.Rows("""SELECT "Id" FROM "DkLine" """));
        await using var fresh = Open(model);
        Assert.Equal(order.Id, (await fresh.GetObjectByKeyAsync<DkLine>(line.Id))!.Order!.Id);
        Assert.Equal(tag.Id, Assert.Single((await fresh.GetObjectByKeyAsync<DkOrder>(order.Id))!.Tags).Id);
        var storedRing = (await fresh.GetObjectByKeyAsync<DkRing>(ring.Id))!;
        Assert.Equal("pending:0", storedRing.Name);
        Assert.Equal(otherRing.Id, storedRing.Next!.Id);
        Assert.Equal(ring.Id, (await fresh.GetObjectByKeyAsync<DkRing>(otherRing.Id))!.Next!.Id);
    }

    // Card P1.GENKEY-ID: what a subscriber changes while the commit announces the generated Id, or a value the server set, is the next commit's work.
    [ConformanceFact]
    public async Task AnEditMadeWhenTheGeneratedIdIsAnnouncedIsWrittenByTheNextCommit()
    {
        var model = new SpoModelBuilder().AddModule<DkReferenceModule>().Build(NewProvider());
        await using var space = Open(model);
        var order = space.CreateObject<DkOrder>();
        order.Code = "first";
        order.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(order.Id) && order.Id > 0)
                order.Code = "from handler";
        };

        await space.CommitChangesAsync();

        Assert.Equal("from handler", order.Code);
        Assert.Same(order, Assert.Single(space.ModifiedObjects));
        await space.CommitChangesAsync();
        await using var fresh = Open(model);
        Assert.Equal("from handler", (await fresh.GetObjectByKeyAsync<DkOrder>(order.Id))!.Code);
    }

    [ConformanceFact]
    public async Task EditsOfOtherNewObjectsMadeFromAnIdAnnouncementAreWrittenByTheNextCommit()
    {
        var model = new SpoModelBuilder().AddModule<DkReferenceModule>().Build(NewProvider());
        await using var space = Open(model);
        var ring = space.CreateObject<DkRing>();
        var otherRing = space.CreateObject<DkRing>();
        var order = space.CreateObject<DkOrder>();
        var line = space.CreateObject<DkLine>();
        (ring.Next, otherRing.Next, line.Order) = (otherRing, ring, order);
        (ring.Name, otherRing.Name, order.Code) = ("a", "b", "c");
        // Each handler edits the objects on both sides of it in the commit's order, so one of them is always applied later.
        ((INotifyPropertyChanged)ring).PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(ring.Id))
                return;
            (otherRing.Name, order.Code, line.Order) = ("b edited", "c edited", null);
        };
        ((INotifyPropertyChanged)otherRing).PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(otherRing.Id))
                ring.Name = "a edited";
        };

        await space.CommitChangesAsync();
        await space.CommitChangesAsync();

        Assert.Empty(space.ModifiedObjects);
        await using var fresh = Open(model);
        Assert.Equal("a edited", (await fresh.GetObjectByKeyAsync<DkRing>(ring.Id))!.Name);
        Assert.Equal("b edited", (await fresh.GetObjectByKeyAsync<DkRing>(otherRing.Id))!.Name);
        Assert.Equal("c edited", (await fresh.GetObjectByKeyAsync<DkOrder>(order.Id))!.Code);
        Assert.Null((await fresh.GetObjectByKeyAsync<DkLine>(line.Id))!.Order);
    }

    [ConformanceFact]
    public async Task AnEditMadeWhenAServerSetValueIsAnnouncedIsWrittenByTheNextCommit()
    {
        var model = new SpoModelBuilder().AddModule<DkReferenceModule>().Build(NewProvider());
        await using var space = Open(model);
        var order = space.CreateObject<DkOrder>();
        order.Code = "first";
        order.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(order.CreatedAt))
                order.Code = "from handler";
        };

        await space.CommitChangesAsync();
        await space.CommitChangesAsync();

        await using var fresh = Open(model);
        Assert.Equal("from handler", (await fresh.GetObjectByKeyAsync<DkOrder>(order.Id))!.Code);
    }

    // A soft delete's stamped values reach the object from the same answer, and are announced at the same point.
    [ConformanceFact]
    public async Task AnEditMadeWhenASoftDeleteIsAnnouncedIsWrittenByTheNextCommit()
    {
        var model = new SpoModelBuilder().AddModule<DkReferenceModule>().Build(NewProvider());
        await using var space = Open(model);
        var memo = space.CreateObject<DkMemo>();
        var ring = space.CreateObject<DkRing>();
        ring.Name = "first";
        await space.CommitChangesAsync();
        memo.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(memo.DeletedAt))
                ring.Name = "handler";
        };
        ring.Name = "second";
        space.Delete(memo);

        await space.CommitChangesAsync();
        await space.CommitChangesAsync();

        Assert.NotNull(memo.DeletedAt);
        await using var fresh = Open(model);
        Assert.Equal("handler", (await fresh.GetObjectByKeyAsync<DkRing>(ring.Id))!.Name);
    }

    [ConformanceFact]
    public async Task AThrowingHandlerIsReportedAfterEveryServerValueIsApplied()
    {
        var model = new SpoModelBuilder().AddModule<DkReferenceModule>().Build(NewProvider());
        await using var space = Open(model);
        var first = space.CreateObject<DkOrder>();
        var second = space.CreateObject<DkOrder>();
        first.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(first.CreatedAt))
                throw new InvalidOperationException("handler");
        };

        var error = await Assert.ThrowsAsync<SpoAfterCommitException>(() => space.CommitChangesAsync());

        Assert.Equal("handler", Assert.Single(error.InnerExceptions).Message);
        Assert.NotEqual(default, first.CreatedAt);
        Assert.NotEqual(default, second.CreatedAt);
        Assert.Empty(space.ModifiedObjects);
    }

    [ConformanceFact]
    public async Task TheStoredOutcomeAndReplayReturnTheSameGeneratedKeyAndPosition()
    {
        var provider = NewProvider();
        using var server = RemoteServer.Start(new SpoModelBuilder().AddModule<DkReferenceModule>().Define(), provider,
            provider.HasConnectionSource ? null : Db.ConnectionString);
        var requestId = Guid.CreateVersion7();
        var changes = new SpoChangeSet
        {
            RequestId = requestId,
            Entries = [new SpoChangeInsert { Entity = DkRing.SpoMetadata.Id.Value, Key = SpoWireValue.Null, Fields = [] }],
        };
        var body = Encoding.UTF8.GetString(SpoWireJson.Write(changes, SpoWireJsonContext.Default.SpoChangeSet));
        var committed = await server.SendAsync("commit", body, null, requestId);
        Assert.Equal(200, committed.Status);
        var entry = Assert.Single(SpoWireJson.Read(Encoding.UTF8.GetBytes(committed.Body), SpoWireJsonContext.Default.SpoRemoteCommitAnswer).Entries);
        Assert.Equal(0, entry.Index);
        Assert.True((int)entry.Row!.Key.ToClr(SpoWireType.Of(typeof(int)))! > 0);

        var outcomeRequest = new SpoRemoteOutcomeRequest { RequestId = requestId };
        var outcomeBody = Encoding.UTF8.GetString(SpoWireJson.Write(outcomeRequest, SpoWireJsonContext.Default.SpoRemoteOutcomeRequest));
        var recovered = await server.SendAsync("outcome", outcomeBody, null);
        Assert.Equal(200, recovered.Status);
        var outcome = SpoWireJson.Read(Encoding.UTF8.GetBytes(recovered.Body), SpoWireJsonContext.Default.SpoRemoteOutcome);
        Assert.Equal(SpoRemoteOutcomeStatus.Committed, outcome.Status);
        var recoveredEntry = Assert.Single(outcome.Entries!);
        Assert.Equal(entry.Index, recoveredEntry.Index);
        Assert.Equal(entry.Row.Key.ToClr(SpoWireType.Of(typeof(int))), recoveredEntry.Row!.Key.ToClr(SpoWireType.Of(typeof(int))));

        var replay = await server.SendAsync("commit", body, null, requestId);
        Assert.Equal(200, replay.Status);
        var replayedEntry = Assert.Single(SpoWireJson.Read(Encoding.UTF8.GetBytes(replay.Body), SpoWireJsonContext.Default.SpoRemoteCommitAnswer).Entries);
        Assert.Equal(entry.Index, replayedEntry.Index);
        Assert.Equal(entry.Row.Key.ToClr(SpoWireType.Of(typeof(int))), replayedEntry.Row!.Key.ToClr(SpoWireType.Of(typeof(int))));
        Assert.Single(Db.Rows("""SELECT "Id" FROM "DkRing" """));
    }
}
