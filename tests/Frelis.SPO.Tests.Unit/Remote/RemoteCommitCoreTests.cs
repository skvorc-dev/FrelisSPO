using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Remote;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Remote;

[SpoEntity("7a1c0f00-5d11-4c3e-9a01-0e5f6b7c8e01")]
public partial class CcPost : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";

    [SpoAssociation("CcPost-Tags")] public partial SpoCollection<CcTag> Tags { get; }
}

[SpoEntity("7a1c0f00-5d11-4c3e-9a01-0e5f6b7c8e02")]
public partial class CcTag : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoAssociation("CcPost-Tags")] public partial SpoCollection<CcPost> Posts { get; }
}

public sealed class CcModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
        [RqRegion.SpoMetadata, RqCustomer.SpoMetadata, RqOrder.SpoMetadata, RqLine.SpoMetadata, CcPost.SpoMetadata, CcTag.SpoMetadata];
}

/// <summary>The seam double of the commit tests: answers reads from rows, records each change set and answers it from a script.</summary>
internal sealed class CommitRemote(Func<SpoChangeSet, SpoRemoteCommitAnswer> commit, Func<SpoRemoteRead, SpoRemoteRows>? read = null) : ISpoRemoteOperations
{
    public ValueTask<SpoRemoteUploadAnswer> UploadAsync(bool async, SpoRemoteUploadRequest request, Stream content, CancellationToken cancellationToken) => throw new NotSupportedException();

    public ValueTask<Stream> OpenFileAsync(bool async, SpoRemoteFileRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

    public List<SpoChangeSet> Sent { get; } = [];

    public int Reads { get; private set; }

    public ValueTask<SpoRemoteSession> OpenAsync(bool async, SpoRemoteSessionRequest request, CancellationToken cancellationToken) =>
        ValueTask.FromResult(RemoteTestKit.Session());

    public ValueTask<SpoRemoteRows> ReadAsync(bool async, SpoRemoteRead request, CancellationToken cancellationToken)
    {
        Reads++;
        return ValueTask.FromResult(read?.Invoke(request) ?? new SpoRemoteRows());
    }

    public ValueTask<object?> ScalarAsync(bool async, SpoRemoteQuery query, CancellationToken cancellationToken) => throw new InvalidOperationException("scalar");

    public ValueTask<SpoRemoteCommitAnswer> CommitAsync(bool async, SpoChangeSet changes, CancellationToken cancellationToken)
    {
        Sent.Add(changes);
        return ValueTask.FromResult(commit(changes));
    }

    public ValueTask<SpoRemoteOutcome> OutcomeAsync(bool async, Guid requestId, CancellationToken cancellationToken) => throw new InvalidOperationException("outcome");
}

/// <summary>Remote commit (card P1.F26.5): the change set built from the tracked state and the per-entry answer applied before OnSaved.</summary>
public sealed class RemoteCommitCoreTests
{
    private static readonly SpoModel Model = new SpoModelBuilder().AddModule<CcModule>().Define().BindRemote();

    private static Guid Id(Type type) => Model.FindEntity(type)!.Metadata.Id.Value;

    private static int Num(Type type, string name) => Model.FindEntity(type)!.Metadata.Properties.First(p => p.ClrName == name).Number;

    private static SpoWireField Field(Type type, string name, object? value) => new(Num(type, name), SpoWireValue.From(value));

    private static SpoRemoteRow Row(Type type, Guid key, long? version, params SpoWireField[] fields) =>
        new() { Key = SpoWireValue.From(key), Version = version, Fields = fields };

    private static SpoRemoteEntryAnswer Saved(int index, SpoRemoteRow? row = null, SpoRemoteEntryStatus status = SpoRemoteEntryStatus.Saved) =>
        new() { Index = index, Status = status, Row = row };

    private static SpoRemoteCommitAnswer Answer(params SpoRemoteEntryAnswer[] entries) => new() { Entries = entries };

    // A loaded order row: every field at its default except the given ones, the version and the deleted flag as stated.
    private static SpoRemoteRow OrderRow(Guid key, long version, string title, bool deleted = false)
    {
        var info = Model.FindEntity(typeof(RqOrder))!;
        var instance = info.Metadata.CreateInstance!();
        var fields = new List<SpoWireField>();
        for (var column = 0; column < info.ColumnProperties.Count; column++)
        {
            var property = info.ColumnProperties[column];
            if (property is null || column == info.KeyColumns[0] || column == info.VersionColumn)
                continue;
            var value = property.ClrName switch
            {
                "Title" => title,
                "IsDeleted" => deleted,
                _ => property.GetValue!(instance),
            };
            fields.Add(new SpoWireField(property.Number, SpoWireValue.From(value)));
        }
        return new SpoRemoteRow { Key = SpoWireValue.From(key), Version = version, Fields = fields };
    }

    private static SpoObjectSpace Open(CommitRemote remote, bool async = true) =>
        SpoObjectSpace.OpenRemoteAsync(async, Model, remote, [], null, false, default).AsTask().GetAwaiter().GetResult();

    private static CommitRemote Orders(Func<SpoChangeSet, SpoRemoteCommitAnswer> commit, params SpoRemoteRow[] rows) =>
        new(commit, read => new SpoRemoteRows
        {
            Rows = read is SpoRemoteGet get ? [.. rows.Where(r => Equals(r.Key.ToClr(SpoWireType.Of(typeof(Guid))), get.Key.ToClr(SpoWireType.Of(typeof(Guid)))))] : rows,
        });

    private static Guid KeyOf(SpoRemoteChange change) => (Guid)change.Key.ToClr(SpoWireType.Of(typeof(Guid)))!;

    [Fact]
    public async Task AnInsertSendsEveryFieldTheClientSetAndNoFieldTheServerOwns()
    {
        var remote = new CommitRemote(set => Answer([.. set.Entries.Select((e, i) => Saved(i, Row(typeof(RqOrder), KeyOf(e), e.Entity == Id(typeof(RqOrder)) ? 1 : null)))]));
        await using var space = Open(remote);
        var customer = space.CreateObject<RqCustomer>();
        var order = space.CreateObject<RqOrder>();
        order.Title = "T";
        order.Total = 12.5m;
        order.Customer = customer;
        var result = await space.CommitChangesAsync();

        var set = Assert.Single(remote.Sent);
        Assert.NotEqual(Guid.Empty, set.RequestId);
        Assert.Equal(2, set.Entries.Count);
        // The customer is the target of the order's reference, so it goes first.
        Assert.Equal(Id(typeof(RqCustomer)), Assert.IsType<SpoChangeInsert>(set.Entries[0]).Entity);
        var insert = Assert.IsType<SpoChangeInsert>(set.Entries[1]);
        Assert.Equal(Id(typeof(RqOrder)), insert.Entity);
        Assert.Equal(order.Id, KeyOf(insert));
        var numbers = insert.Fields.Select(f => f.Number).ToHashSet();
        Assert.Contains(Num(typeof(RqOrder), "Title"), numbers);
        Assert.Equal(customer.Id, insert.Fields.First(f => f.Number == Num(typeof(RqOrder), "Customer")).Value.ToClr(SpoWireType.Of(typeof(Guid))));
        var info = Model.FindEntity(typeof(RqOrder))!;
        foreach (var owned in new[] { info.VersionColumn, info.CreatedColumn, info.ModifiedColumn, info.IsDeletedColumn, info.KeyColumns[0] })
            Assert.DoesNotContain(info.PropertyAt(owned).Number, numbers);
        // Card P1.F26.20: only what the code set; the server's new object has the same value for the rest.
        Assert.Equal(new[] { "Customer", "Title", "Total" }.Select(n => Num(typeof(RqOrder), n)).Order(), numbers.Order());
        Assert.Empty(Assert.IsType<SpoChangeInsert>(set.Entries[0]).Fields);
        Assert.Equal(2, result.Inserted.Count);
        Assert.False(space.IsModified);
        Assert.False(space.IsNewObject(order));
        Assert.Equal(1, order.SystemVersion);
    }

    [Fact]
    public async Task AnUpdateSendsTheChangedFieldsWithTheVersionAndTheNextCommitSendsTheNewOne()
    {
        var key = Guid.CreateVersion7();
        var versions = new List<long?>();
        var remote = Orders(set =>
        {
            var update = Assert.IsType<SpoChangeUpdate>(Assert.Single(set.Entries));
            versions.Add(update.Version);
            return Answer(Saved(0, Row(typeof(RqOrder), key, (update.Version ?? 0) + 1)));
        }, OrderRow(key, 4, "A"));
        await using var space = Open(remote);
        var order = (await space.GetObjectByKeyAsync<RqOrder>(new SpoKeyValue(key)))!;
        order.Title = "B";
        await space.CommitChangesAsync();
        order.Rank = 3;
        await space.CommitChangesAsync();
        Assert.Equal([4L, 5L], versions);
        var first = Assert.IsType<SpoChangeUpdate>(remote.Sent[0].Entries[0]);
        Assert.Equal([Num(typeof(RqOrder), "Title")], first.Fields.Select(f => f.Number));
        Assert.Equal([Num(typeof(RqOrder), "Rank")], Assert.IsType<SpoChangeUpdate>(remote.Sent[1].Entries[0]).Fields.Select(f => f.Number));
        Assert.Equal(6, order.SystemVersion);
        Assert.False(space.IsModified);
    }

    [Fact]
    public async Task AFailedCommitKeepsTheChangesAndTheNextCommitSendsTheSameVersion()
    {
        var key = Guid.CreateVersion7();
        var attempt = 0;
        var remote = Orders(set =>
        {
            if (attempt++ == 0)
                throw new SpoConcurrencyException("RqOrder", new SpoKeyValue(key), null);
            return Answer(Saved(0, Row(typeof(RqOrder), key, 5)));
        }, OrderRow(key, 4, "A"));
        await using var space = Open(remote);
        var order = (await space.GetObjectByKeyAsync<RqOrder>(new SpoKeyValue(key)))!;
        order.Title = "B";
        await Assert.ThrowsAsync<SpoConcurrencyException>(() => space.CommitChangesAsync());
        Assert.True(space.IsModified);
        Assert.Equal("B", order.Title);
        Assert.Equal(4, order.SystemVersion);
        await space.CommitChangesAsync();
        Assert.Equal([4L, 4L], remote.Sent.Select(s => Assert.IsType<SpoChangeUpdate>(s.Entries[0]).Version!.Value));
        Assert.Equal(5, order.SystemVersion);
    }

    [Fact]
    public async Task ADeleteAndARestoreSendTheirVersionAndTheDeletedObjectLeavesTheSpace()
    {
        var live = Guid.CreateVersion7();
        var gone = Guid.CreateVersion7();
        var remote = Orders(set => Answer([.. set.Entries.Select((e, i) => Saved(i, Row(typeof(RqOrder), KeyOf(e), KeyOf(e) == live ? 7 : 3)))]), OrderRow(live, 6, "live"), OrderRow(gone, 2, "gone", deleted: true));
        await using var space = Open(remote);
        var orders = await space.Query<RqOrder>().IncludeDeleted().ToListAsync();
        var toDelete = orders.Single(o => o.Id == live);
        var toRestore = orders.Single(o => o.Id == gone);
        space.Delete(toDelete);
        space.Restore(toRestore);
        var result = await space.CommitChangesAsync();
        var set = Assert.Single(remote.Sent);
        var delete = Assert.IsType<SpoChangeDelete>(Assert.Single(set.Entries, e => e is SpoChangeDelete));
        Assert.Equal(6, delete.Version);
        var restore = Assert.IsType<SpoChangeRestore>(Assert.Single(set.Entries, e => e is SpoChangeRestore));
        Assert.Equal(2, restore.Version);
        Assert.Contains(toDelete, result.Deleted);
        Assert.Contains(toRestore, result.Restored);
        // The deleted object is no longer tracked: asking for it reads again. The restored one is saved, at its new version.
        var reads = remote.Reads;
        await space.GetObjectByKeyAsync<RqOrder>(new SpoKeyValue(live));
        Assert.Equal(reads + 1, remote.Reads);
        Assert.Equal(3, toRestore.SystemVersion);
        Assert.False(space.IsModified);
    }

    [Fact]
    public async Task SavedHiddenLeavesTheSpaceAndUnchangedIsAccepted()
    {
        var hidden = Guid.CreateVersion7();
        var same = Guid.CreateVersion7();
        var remote = Orders(set => Answer([.. set.Entries.Select((e, i) => KeyOf(e) == hidden
            ? Saved(i, Row(typeof(RqOrder), hidden, 3), SpoRemoteEntryStatus.SavedHidden)
            : Saved(i, status: SpoRemoteEntryStatus.Unchanged))]), OrderRow(hidden, 2, "h"), OrderRow(same, 9, "s"));
        await using var space = Open(remote);
        var orders = await space.Query<RqOrder>().ToListAsync();
        var kept = orders.Single(o => o.Id == same);
        orders.Single(o => o.Id == hidden).Title = "x";
        kept.Title = "y";
        var result = await space.CommitChangesAsync();
        Assert.Equal(2, result.Updated.Count);
        Assert.False(space.IsModified);
        Assert.Equal(9, kept.SystemVersion); // unchanged: the version stays the one it was read with
        // Tracked: no read. The hidden one is gone from the space, so asking for it reads again.
        var reads = remote.Reads;
        await space.GetObjectByKeyAsync<RqOrder>(new SpoKeyValue(same));
        Assert.Equal(reads, remote.Reads);
        await space.GetObjectByKeyAsync<RqOrder>(new SpoKeyValue(hidden));
        Assert.Equal(reads + 1, remote.Reads);
    }

    [Fact]
    public async Task ServerValuesAndCreatedRowsArriveBeforeOnSaved()
    {
        var created = Guid.CreateVersion7();
        var seen = new List<string>();
        var remote = new CommitRemote(set =>
        {
            var key = (Guid)set.Entries[0].Key.ToClr(SpoWireType.Of(typeof(Guid)))!;
            return new SpoRemoteCommitAnswer
            {
                Entries = [Saved(0, Row(typeof(RqOrder), key, 1, Field(typeof(RqOrder), "Title", "N-0001"), Field(typeof(RqOrder), "Rank", 7)))],
                Created = [new SpoRemoteRow { Entity = Id(typeof(RqRegion)), Key = SpoWireValue.From(created), Fields = [Field(typeof(RqRegion), "Name", "made")] }],
            };
        });
        await using var space = Open(remote);
        var order = space.CreateObject<RqOrder>();
        order.Title = "";
        space.ObjectSaved += (_, e) => seen.Add(((RqOrder)e.Object).Title + "/" + ((RqOrder)e.Object).Rank + "/" + space.IsModified);
        await space.CommitChangesAsync();
        Assert.Equal(["N-0001/7/False"], seen);
        Assert.False(space.IsModified);
        // The row a server hook created is now tracked, as a saved object: no read is needed to find it.
        var region = await space.GetObjectByKeyAsync<RqRegion>(new SpoKeyValue(created));
        Assert.Equal("made", region!.Name);
        Assert.Equal(0, remote.Reads);
    }

    [Fact]
    public async Task LinkAndUnlinkChangesBecomeEntriesAfterTheInserts()
    {
        var remote = new CommitRemote(set => Answer([.. set.Entries.Select((_, i) => Saved(i, set.Entries[i] is SpoChangeInsert ? Row(typeof(CcPost), (Guid)set.Entries[i].Key.ToClr(SpoWireType.Of(typeof(Guid)))!, null) : null))]));
        await using var space = Open(remote);
        var post = space.CreateObject<CcPost>();
        var tag = space.CreateObject<CcTag>();
        post.Tags.Add(tag);
        var result = await space.CommitChangesAsync();
        var set = Assert.Single(remote.Sent);
        Assert.Equal(3, set.Entries.Count);
        Assert.IsType<SpoChangeInsert>(set.Entries[0]);
        Assert.IsType<SpoChangeInsert>(set.Entries[1]);
        var link = Assert.IsType<SpoChangeLink>(set.Entries[2]);
        Assert.Equal("CcPost-Tags", link.Association);
        Assert.Equal(2, new[] { link.Key.ToClr(SpoWireType.Of(typeof(Guid))), link.Target.ToClr(SpoWireType.Of(typeof(Guid))) }.Intersect([post.Id, tag.Id]).Count());
        Assert.Single(result.LinkChanges);

        post.Tags.Remove(tag);
        await space.CommitChangesAsync();
        Assert.IsType<SpoChangeUnlink>(Assert.Single(remote.Sent[1].Entries));
    }

    [Fact]
    public async Task AMalformedAnswerChangesNothingOnTheClient()
    {
        foreach (var bad in new Func<Guid, SpoRemoteCommitAnswer>[]
        {
            _ => Answer(),                                                                  // an entry unanswered
            key => Answer(Saved(0, Row(typeof(RqOrder), key, 1)), Saved(0)),                // two answers for one entry
            key => Answer(Saved(3, Row(typeof(RqOrder), key, 1))),                          // an index that was never sent
            key => Answer(Saved(0, Row(typeof(RqOrder), key, null))),                       // no version for a versioned row
            key => Answer(Saved(0, Row(typeof(RqOrder), key, 1, new SpoWireField(99, SpoWireValue.From(1))))), // a field the model does not know
            key => Answer(Saved(0, Row(typeof(RqOrder), Guid.CreateVersion7(), 1))),        // a row of another key
        })
        {
            var key = Guid.CreateVersion7();
            var remote = Orders(_ => bad(key), OrderRow(key, 1, "A"));
            await using var space = Open(remote);
            var order = (await space.GetObjectByKeyAsync<RqOrder>(new SpoKeyValue(key)))!;
            order.Title = "B";
            await Assert.ThrowsAsync<SpoWireException>(() => space.CommitChangesAsync());
            Assert.True(space.IsModified);
            Assert.Equal(1, order.SystemVersion);
        }
    }

    [Fact]
    public async Task ALinkAnswerWithAnObjectRowCannotAcceptTheOtherEntries()
    {
        var remote = new CommitRemote(set => Answer([.. set.Entries.Select((entry, index) =>
            Saved(index, Row(typeof(CcPost), KeyOf(entry), null)))]));
        await using var space = Open(remote);
        var post = space.CreateObject<CcPost>();
        var tag = space.CreateObject<CcTag>();
        post.Tags.Add(tag);

        var failure = await Assert.ThrowsAsync<SpoWireException>(() => space.CommitChangesAsync());

        Assert.Equal(SpoWireException.ErrorCode, failure.Code);
        Assert.IsType<SpoChangeLink>(Assert.Single(Assert.Single(remote.Sent).Entries, entry => entry is SpoChangeLink));
        Assert.True(space.IsNewObject(post));
        Assert.True(space.IsNewObject(tag));
        Assert.Same(tag, Assert.Single(post.Tags));
        Assert.True(space.IsModified);
    }

    [Theory]
    [InlineData("unchanged with a row")]
    [InlineData("versioned save without a row")]
    [InlineData("row of a different entity with the same key")]
    public async Task AnInconsistentCommitAnswerLeavesTheClientEditAndVersionPending(string shape)
    {
        var key = Guid.CreateVersion7();
        var serverRow = Row(typeof(RqOrder), key, 5, Field(typeof(RqOrder), nameof(RqOrder.Title), "server"));
        var entry = shape switch
        {
            "unchanged with a row" => Saved(0, serverRow, SpoRemoteEntryStatus.Unchanged),
            "versioned save without a row" => Saved(0),
            "row of a different entity with the same key" => Saved(0, serverRow with { Entity = Id(typeof(RqCustomer)) }),
            _ => throw new ArgumentOutOfRangeException(nameof(shape)),
        };
        var remote = Orders(_ => Answer(entry), OrderRow(key, 4, "original"));
        await using var space = Open(remote);
        var order = Assert.IsType<RqOrder>(await space.GetObjectByKeyAsync<RqOrder>(new SpoKeyValue(key)));
        order.Title = "pending edit";

        var failure = await Assert.ThrowsAsync<SpoWireException>(() => space.CommitChangesAsync());

        Assert.Equal(SpoWireException.ErrorCode, failure.Code);
        Assert.Equal("pending edit", order.Title);
        Assert.Equal(4, order.SystemVersion);
        Assert.True(space.IsModified);
        Assert.Single(remote.Sent);
    }

    [Fact]
    public async Task AVersionInTheAnswerForAnUnversionedInsertLeavesTheInsertPending()
    {
        var remote = new CommitRemote(set => Answer(Saved(0, Row(typeof(RqRegion), KeyOf(Assert.Single(set.Entries)), 1,
            Field(typeof(RqRegion), nameof(RqRegion.Name), "server")))));
        await using var space = Open(remote);
        var region = space.CreateObject<RqRegion>();
        region.Name = "pending insert";

        var failure = await Assert.ThrowsAsync<SpoWireException>(() => space.CommitChangesAsync());

        Assert.Equal(SpoWireException.ErrorCode, failure.Code);
        Assert.Equal("pending insert", region.Name);
        Assert.True(space.IsNewObject(region));
        Assert.True(space.IsModified);
        Assert.Single(remote.Sent);
    }

    [Fact]
    public async Task ACreatedRowTheClientAlreadyHoldsOrSeesTwiceIsAWireError()
    {
        var held = Guid.CreateVersion7();
        var other = Guid.CreateVersion7();
        var region = Id(typeof(RqRegion));
        SpoRemoteRow Made(Guid key) => new() { Entity = region, Key = SpoWireValue.From(key), Fields = [Field(typeof(RqRegion), "Name", "made")] };
        foreach (var created in new (SpoRemoteRow, bool)[]
        {
            (Made(held), false),                           // the key of an object the client tracks (here: the one it just inserted)
            (Made(other), true),                           // the same new row twice
        })
        {
            var remote = new CommitRemote(set =>
            {
                var key = KeyOf(set.Entries[0]);
                return new SpoRemoteCommitAnswer
                {
                    Entries = [Saved(0, Row(typeof(RqRegion), key, null))],
                    Created = created.Item2 ? [Made(other), Made(other)] : [Made(key)],
                };
            });
            await using var space = Open(remote);
            space.CreateObject<RqRegion>().Name = "mine";
            await Assert.ThrowsAsync<SpoWireException>(() => space.CommitChangesAsync());
            Assert.True(space.IsModified);
        }
    }

    [Fact]
    public async Task NothingPendingSendsNothing()
    {
        var remote = new CommitRemote(_ => throw new InvalidOperationException("commit"));
        await using var space = Open(remote);
        var result = await space.CommitChangesAsync();
        Assert.Equal(0, result.Count);
        Assert.Empty(remote.Sent);
    }

    [Fact]
    public void TheSyncFormSendsTheSameChangeSet()
    {
        var remote = new CommitRemote(set => Answer(Saved(0, Row(typeof(RqCustomer), (Guid)set.Entries[0].Key.ToClr(SpoWireType.Of(typeof(Guid)))!, null))));
        using var space = Open(remote, async: false);
        var customer = space.CreateObject<RqCustomer>();
        customer.Name = "Ada";
        space.CommitChanges();
        Assert.Equal(Id(typeof(RqCustomer)), Assert.IsType<SpoChangeInsert>(Assert.Single(Assert.Single(remote.Sent).Entries)).Entity);
        Assert.False(space.IsModified);
    }
}
