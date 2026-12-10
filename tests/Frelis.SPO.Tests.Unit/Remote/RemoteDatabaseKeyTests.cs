using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Remote;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Remote;

[SpoDatabaseKey]
[SpoEntity("9b1c4e20-6a7d-4f31-8c52-1d0e9a7b3c41")]
public partial class RdTicket : SPOLiteObject<long>;

public sealed class RdModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [RdTicket.SpoMetadata];
}

public sealed class RemoteDatabaseKeyTests
{
    private static readonly SpoModel Model = new SpoModelBuilder().AddModule<RdModule>().Define().BindRemote();

    private static Task<SpoObjectSpace> Open(CommitRemote remote) =>
        SpoObjectSpace.OpenRemoteAsync(true, Model, remote, [], null, false, default).AsTask();

    private static SpoRemoteEntryAnswer Saved(int index, long key) => new()
    {
        Index = index,
        Status = SpoRemoteEntryStatus.Saved,
        Row = new SpoRemoteRow { Key = SpoWireValue.From(key), Fields = [] },
    };

    [Fact]
    public async Task RowsAreRekeyedByEntryPositionBeforeTheCommitReturns()
    {
        const long firstKey = 5_000_000_001L;
        const long secondKey = 5_000_000_002L;
        var remote = new CommitRemote(set =>
        {
            Assert.Equal(2, set.Entries.Count);
            Assert.All(set.Entries, entry => Assert.True(Assert.IsType<SpoChangeInsert>(entry).Key.IsNull));
            return new SpoRemoteCommitAnswer { Entries = [Saved(1, secondKey), Saved(0, firstKey)] };
        });
        await using var space = await Open(remote);
        var first = space.CreateObject<RdTicket>();
        var second = space.CreateObject<RdTicket>();
        var notifications = new List<string?>();
        first.PropertyChanged += (_, e) => notifications.Add(e.PropertyName);
        Assert.Equal(0L, first.Id);
        Assert.Equal(0L, second.Id);

        await space.CommitChangesAsync();

        Assert.Equal(firstKey, first.Id);
        Assert.Equal(secondKey, second.Id);
        Assert.Single(notifications, nameof(RdTicket.Id));
        Assert.Same(first, await space.GetObjectByKeyAsync<RdTicket>(firstKey));
        Assert.Same(second, await space.GetObjectByKeyAsync<RdTicket>(secondKey));
        Assert.Equal(0, remote.Reads);
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(12L)]
    public async Task MissingAndDuplicateAssignedKeysChangeNeitherObject(long secondKey)
    {
        var remote = new CommitRemote(_ => new SpoRemoteCommitAnswer { Entries = [Saved(0, 12L), Saved(1, secondKey)] });
        await using var space = await Open(remote);
        var first = space.CreateObject<RdTicket>();
        var second = space.CreateObject<RdTicket>();

        await Assert.ThrowsAsync<SpoWireException>(() => space.CommitChangesAsync());

        Assert.Equal(0L, first.Id);
        Assert.Equal(0L, second.Id);
    }

    [Fact]
    public async Task AHiddenInsertLeavesWithoutRevealingItsKey()
    {
        var remote = new CommitRemote(_ => new SpoRemoteCommitAnswer
        {
            Entries = [new SpoRemoteEntryAnswer { Index = 0, Status = SpoRemoteEntryStatus.SavedHidden }],
        });
        await using var space = await Open(remote);
        var ticket = space.CreateObject<RdTicket>();

        await space.CommitChangesAsync();

        Assert.Equal(0L, ticket.Id);
        Assert.Empty(space.ModifiedObjects);
        var detached = Assert.Throws<SpoObjectSpaceException>(() => space.IsNewObject(ticket));
        Assert.Equal(SpoObjectSpaceException.NotTracked, detached.Code);
    }

    [Fact]
    public async Task AnInsertTheServerLeftUnchangedIsSentAgainByTheNextCommit()
    {
        var answers = new Queue<SpoRemoteCommitAnswer>(
        [
            new SpoRemoteCommitAnswer { Entries = [new SpoRemoteEntryAnswer { Index = 0, Status = SpoRemoteEntryStatus.Unchanged }] },
            new SpoRemoteCommitAnswer { Entries = [Saved(0, 7L)] },
        ]);
        var remote = new CommitRemote(_ => answers.Dequeue());
        await using var space = await Open(remote);
        var ticket = space.CreateObject<RdTicket>();

        await space.CommitChangesAsync();

        Assert.Equal(0L, ticket.Id);
        Assert.True(space.IsNewObject(ticket));
        await space.CommitChangesAsync();
        Assert.Equal(2, remote.Sent.Count);
        Assert.IsType<SpoChangeInsert>(Assert.Single(remote.Sent[1].Entries));
        Assert.Equal(7L, ticket.Id);
    }
}
