using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Remote;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Remote;

/// <summary>The seam double of the read tests: answers each read and scalar call from a script and records what was sent.</summary>
internal sealed class ScriptedRemote(Func<SpoRemoteRead, SpoRemoteRows> read, Func<SpoRemoteQuery, object?>? scalar = null) : ISpoRemoteOperations
{
    public ValueTask<SpoRemoteUploadAnswer> UploadAsync(bool async, SpoRemoteUploadRequest request, Stream content, CancellationToken cancellationToken) => throw new NotSupportedException();

    public ValueTask<Stream> OpenFileAsync(bool async, SpoRemoteFileRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

    public List<SpoRemoteRead> Reads { get; } = [];

    public List<SpoRemoteQuery> Scalars { get; } = [];

    public ValueTask<SpoRemoteSession> OpenAsync(bool async, SpoRemoteSessionRequest request, CancellationToken cancellationToken) =>
        ValueTask.FromResult(RemoteTestKit.Session());

    public ValueTask<SpoRemoteRows> ReadAsync(bool async, SpoRemoteRead request, CancellationToken cancellationToken)
    {
        Reads.Add(request);
        return ValueTask.FromResult(read(request));
    }

    public ValueTask<object?> ScalarAsync(bool async, SpoRemoteQuery query, CancellationToken cancellationToken)
    {
        Scalars.Add(query);
        return ValueTask.FromResult(scalar?.Invoke(query));
    }

    public ValueTask<SpoRemoteCommitAnswer> CommitAsync(bool async, SpoChangeSet changes, CancellationToken cancellationToken) => throw new InvalidOperationException("commit");

    public ValueTask<SpoRemoteOutcome> OutcomeAsync(bool async, Guid requestId, CancellationToken cancellationToken) => throw new InvalidOperationException("outcome");
}

/// <summary>Remote reads (card P1.F26.4): each read entry sends one operation and gives the objects, identity map and lazy loads of the local path.</summary>
public sealed class RemoteReadTests
{
    private static readonly SpoModel Model = new SpoModelBuilder().AddModule<RqModule>().Define().BindRemote();

    private static Guid Id(Type type) => Model.FindEntity(type)!.Metadata.Id.Value;

    // A wire row with every field of the class at its default, the given values and the given fields left out.
    private static SpoRemoteRow Row(Type type, Guid key, object? values = null, string[]? omit = null, int[]? extraNumbers = null)
    {
        var info = Model.FindEntity(type)!;
        var instance = info.Metadata.CreateInstance!();
        var given = values?.GetType().GetProperties().ToDictionary(p => p.Name, p => p.GetValue(values)) ?? [];
        var fields = new List<SpoWireField>();
        for (var column = 0; column < info.ColumnProperties.Count; column++)
        {
            var property = info.ColumnProperties[column];
            if (column == info.KeyColumns[0] || (info.HasVersion && column == info.VersionColumn) || omit?.Contains(property.ClrName) == true)
                continue;
            fields.Add(new SpoWireField(property.Number, SpoWireValue.From(given.TryGetValue(property.ClrName, out var value) ? value : property.GetValue!(instance))));
        }
        foreach (var number in extraNumbers ?? [])
            fields.Add(new SpoWireField(number, SpoWireValue.From(1)));
        return new SpoRemoteRow { Key = SpoWireValue.From(key), Version = info.HasVersion ? 1 : null, Fields = fields };
    }

    private static SpoRemoteRows Rows(params SpoRemoteRow[] rows) => new() { Rows = rows };

    private static SpoObjectSpace Open(ScriptedRemote remote, bool async = true) =>
        SpoObjectSpace.OpenRemoteAsync(async, Model, remote, [], null, false, default).AsTask().GetAwaiter().GetResult();

    private static ScriptedRemote Customers(params (Guid Key, string Name)[] customers) => new(read => read switch
    {
        SpoRemoteGet get => Rows([.. customers.Where(c => c.Key.ToString() == KeyText(get.Key)).Select(c => Row(typeof(RqCustomer), c.Key, new { Name = c.Name }))]),
        _ => Rows([.. customers.Select(c => Row(typeof(RqCustomer), c.Key, new { Name = c.Name }))]),
    });

    private static string KeyText(SpoWireValue key) => key.ToClr(SpoWireType.Of(typeof(Guid)))!.ToString()!;

    [Fact]
    public async Task GetByKeyReadsOnceAndThenTheIdentityMapAnswers()
    {
        var key = Guid.CreateVersion7();
        var remote = Customers((key, "Ada"));
        await using var space = Open(remote);
        var first = await space.GetObjectByKeyAsync<RqCustomer>(new SpoKeyValue(key));
        var second = await space.GetObjectByKeyAsync<RqCustomer>(new SpoKeyValue(key));
        Assert.Equal("Ada", first!.Name);
        Assert.Same(first, second);
        var get = Assert.IsType<SpoRemoteGet>(Assert.Single(remote.Reads));
        Assert.Equal(Id(typeof(RqCustomer)), get.Entity);
    }

    [Fact]
    public void AMissingRowIsNullAndTheSyncFormWorksToo()
    {
        using var space = Open(Customers(), async: false);
        Assert.Null(space.GetObjectByKey<RqCustomer>(new SpoKeyValue(Guid.CreateVersion7())));
    }

    [Fact]
    public async Task AQueryReturnsTheTrackedInstanceWithItsPendingChange()
    {
        var key = Guid.CreateVersion7();
        var remote = Customers((key, "Ada"));
        await using var space = Open(remote);
        var customer = (await space.GetObjectByKeyAsync<RqCustomer>(new SpoKeyValue(key)))!;
        customer.Name = "Changed";
        var listed = await space.Query<RqCustomer>().Where(c => c.Name != "x").ToListAsync();
        Assert.Same(customer, Assert.Single(listed));
        Assert.Equal("Changed", customer.Name);
        Assert.True(space.IsModified);
        var query = Assert.IsType<SpoRemoteQueryRead>(remote.Reads[1]).Query;
        Assert.NotNull(query.Filter);
        Assert.Equal(SpoRemoteTerminal.List, query.Terminal);
    }

    [Fact]
    public async Task FirstAndSingleReadAListWithTheLimitOfTheTerminal()
    {
        var a = Guid.CreateVersion7();
        var remote = Customers((a, "Ada"));
        await using var space = Open(remote);
        Assert.Equal("Ada", (await space.Query<RqCustomer>().FirstAsync()).Name);
        Assert.Equal(1, Assert.IsType<SpoRemoteQueryRead>(remote.Reads[0]).Query.Take);
        Assert.Equal(SpoRemoteTerminal.List, Assert.IsType<SpoRemoteQueryRead>(remote.Reads[0]).Query.Terminal);
        await space.Query<RqCustomer>().SingleOrDefaultAsync();
        Assert.Equal(2, Assert.IsType<SpoRemoteQueryRead>(remote.Reads[1]).Query.Take);

        await using var empty = Open(Customers());
        await Assert.ThrowsAsync<InvalidOperationException>(() => empty.Query<RqCustomer>().FirstAsync());
        Assert.Null(await empty.Query<RqCustomer>().FirstOrDefaultAsync());

        await using var two = Open(Customers((a, "Ada"), (Guid.CreateVersion7(), "Bo")));
        await Assert.ThrowsAsync<InvalidOperationException>(() => two.Query<RqCustomer>().SingleAsync());
    }

    [Fact]
    public async Task CountAnyAndAggregatesDecodeTheirAnswersAndRefuseAWrongType()
    {
        var remote = new ScriptedRemote(_ => Rows(), query => query.Terminal switch
        {
            SpoRemoteTerminal.Count => 7,
            SpoRemoteTerminal.LongCount => SpoWireValue.From(8L),
            SpoRemoteTerminal.Any => true,
            SpoRemoteTerminal.Sum => SpoWireValue.From(9L),
            SpoRemoteTerminal.Max => SpoWireValue.From(null),
            _ => "wrong",
        });
        await using var space = Open(remote);
        Assert.Equal(7, await space.Query<RqLine>().CountAsync());
        Assert.Equal(8L, await space.Query<RqLine>().LongCountAsync());
        Assert.True(await space.Query<RqLine>().AnyAsync());
        Assert.Equal(9, await space.Query<RqLine>().SumAsync(x => x.Quantity));
        // The maximum of nothing, over a column that cannot be null, is LINQ's empty-sequence error.
        await Assert.ThrowsAsync<InvalidOperationException>(() => space.Query<RqLine>().MaxAsync(x => x.Quantity));
        var bad = await Assert.ThrowsAsync<SpoWireException>(() => space.Query<RqLine>().MinAsync(x => x.Quantity));
        Assert.Equal("SPO1200", bad.Code);
        Assert.All(remote.Scalars, query => Assert.Equal(Id(typeof(RqLine)), query.Entity));
    }

    [Fact]
    public async Task AProjectionBuildsItsResultFromTheValuesOnly()
    {
        var remote = new ScriptedRemote(_ => new SpoRemoteRows { Values = [[SpoWireValue.From("Ada"), SpoWireValue.From(3)]] });
        await using var space = Open(remote);
        var list = await space.Query<RqOrder>().Select(x => new RqDto(x.Title, x.Rank)).ToListAsync();
        Assert.Equal(new RqDto("Ada", 3), Assert.Single(list));
        Assert.Equal(2, Assert.IsType<SpoRemoteQueryRead>(remote.Reads[0]).Query.Select!.Count);
        Assert.Equal(new RqDto("Ada", 3), await space.Query<RqOrder>().Select(x => new RqDto(x.Title, x.Rank)).FirstAsync());
    }

    [Fact]
    public async Task ToPageAfterMarksTheFirstPageAndReturnsTheContinuation()
    {
        var a = Guid.CreateVersion7();
        var remote = new ScriptedRemote(_ => new SpoRemoteRows { Rows = [Row(typeof(RqCustomer), a, new { Name = "Ada" })], Continuation = "next" },
            _ => SpoWireValue.From(5L));
        await using var space = Open(remote);
        var page = await space.Query<RqCustomer>().OrderBy(x => x.Name).ToPageAfterAsync(null, 1, count: true);
        Assert.Equal("next", page.NextCursor);
        Assert.Equal(5L, page.TotalCount);
        Assert.Equal("Ada", Assert.Single(page.Items).Name);
        var sent = Assert.IsType<SpoRemoteQueryRead>(remote.Reads[0]).Query;
        Assert.True(sent.Keyset);
        Assert.Null(sent.After);
        Assert.Equal(1, sent.Take);
        Assert.False(Assert.Single(remote.Scalars).Keyset);

        var tooMany = new ScriptedRemote(_ => Rows(Row(typeof(RqCustomer), Guid.CreateVersion7()), Row(typeof(RqCustomer), Guid.CreateVersion7())));
        await using var other = Open(tooMany);
        await Assert.ThrowsAsync<SpoWireException>(() => other.Query<RqCustomer>().OrderBy(x => x.Name).ToPageAfterAsync(null, 1));
    }

    [Fact]
    public async Task AnIncludeTakesItsRowsFromTheAnswerAndLaterReadsLazyLoadByKey()
    {
        var region = Guid.CreateVersion7();
        var other = Guid.CreateVersion7();
        var customer = Guid.CreateVersion7();
        var remote = new ScriptedRemote(read => read switch
        {
            SpoRemoteQueryRead => new SpoRemoteRows
            {
                Rows = [Row(typeof(RqCustomer), customer, new { Name = "Ada", Region = region })],
                Included = [new SpoRemoteIncluded { Path = ["Region"], Rows = [Row(typeof(RqRegion), region, new { Name = "North" })] }],
            },
            SpoRemoteRefresh refresh => Rows(Row(typeof(RqRegion), other, new { Name = "South" })),
            _ => Rows(),
        });
        await using var space = Open(remote);
        var loaded = Assert.Single(await space.Query<RqCustomer>().Include(x => x.Region).ToListAsync());
        Assert.Single(remote.Reads);
        Assert.Equal("North", loaded.Region!.Name);
        Assert.Single(remote.Reads);
        Assert.Equal([["Region"]], Assert.IsType<SpoRemoteQueryRead>(remote.Reads[0]).Query.Include!);

        // A reference that was not included loads by the key of its target, in the sync form too.
        loaded.Region = null;
        await using var lazy = Open(new ScriptedRemote(read => read is SpoRemoteQueryRead
            ? Rows(Row(typeof(RqCustomer), customer, new { Name = "Ada", Region = other }))
            : Rows(Row(typeof(RqRegion), other, new { Name = "South" }))), async: false);
        var plain = lazy.Query<RqCustomer>().ToList().Single();
        Assert.Equal("South", plain.Region!.Name);
    }

    [Fact]
    public async Task AMissingIncludePathIsAWireError()
    {
        var remote = new ScriptedRemote(_ => Rows(Row(typeof(RqCustomer), Guid.CreateVersion7())));
        await using var space = Open(remote);
        await Assert.ThrowsAsync<SpoWireException>(() => space.Query<RqCustomer>().Include(x => x.Region).ToListAsync());
    }

    [Fact]
    public async Task ACollectionLoadsByTheKeysOfItsOwnersAndBothEndsAreFixedUp()
    {
        var order = Guid.CreateVersion7();
        var line = Guid.CreateVersion7();
        var remote = new ScriptedRemote(read => read switch
        {
            SpoRemoteGet => Rows(Row(typeof(RqOrder), order, new { Title = "T" })),
            SpoRemoteLoad => Rows(Row(typeof(RqLine), line, new { Order = order, Quantity = 4 })),
            _ => Rows(),
        });
        await using var space = Open(remote);
        var owner = (await space.GetObjectByKeyAsync<RqOrder>(new SpoKeyValue(order)))!;
        await space.LoadAsync(owner, x => x.Lines);
        var load = Assert.IsType<SpoRemoteLoad>(remote.Reads[1]);
        Assert.Equal("Lines", load.Association);
        Assert.Equal(Id(typeof(RqOrder)), load.Entity);
        Assert.False(load.IncludeDeleted);
        Assert.Equal(4, Assert.Single(owner.Lines).Quantity);
        Assert.Same(owner, owner.Lines.Single().Order);
        Assert.Equal(2, remote.Reads.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AProjectionRequiresAValueBagWithTheRequestedNumberOfColumns(bool wrongColumnCount)
    {
        var answer = wrongColumnCount ? new SpoRemoteRows { Values = [[SpoWireValue.From("extra"), SpoWireValue.From("column")]] } : Rows();
        var remote = new ScriptedRemote(_ => answer);
        await using var space = Open(remote);

        var failure = await Assert.ThrowsAsync<SpoWireException>(() => space.Query<RqCustomer>().Select(customer => customer.Name).ToListAsync());

        Assert.Equal(SpoWireException.ErrorCode, failure.Code);
        Assert.IsType<SpoRemoteQueryRead>(Assert.Single(remote.Reads));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AKeyedReadRequiresAtMostOneRowMatchingTheRequestedKey(bool multipleRows)
    {
        var key = Guid.CreateVersion7();
        var correct = Row(typeof(RqCustomer), key, new { Name = "correct row" });
        var other = Row(typeof(RqCustomer), Guid.CreateVersion7(), new { Name = "other row" });
        var reply = multipleRows ? Rows(correct, other) : Rows(other);
        var remote = new ScriptedRemote(_ => reply);
        await using var space = Open(remote);

        var failure = await Assert.ThrowsAsync<SpoWireException>(() => space.GetObjectByKeyAsync<RqCustomer>(new SpoKeyValue(key)));

        Assert.Equal(SpoWireException.ErrorCode, failure.Code);
        reply = Rows(correct);
        var customer = Assert.IsType<RqCustomer>(await space.GetObjectByKeyAsync<RqCustomer>(new SpoKeyValue(key)));
        Assert.Equal("correct row", customer.Name);
        Assert.Equal(2, remote.Reads.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DuplicateReadbackRowsLeaveTrackedEditsPending(bool wholeSpace)
    {
        var key = Guid.CreateVersion7();
        var stored = Row(typeof(RqCustomer), key, new { Name = "stored" });
        var changed = Row(typeof(RqCustomer), key, new { Name = "server change" });
        var reply = Rows(changed, changed);
        var remote = new ScriptedRemote(request => request is SpoRemoteRefresh ? reply : Rows(stored));
        await using var space = Open(remote);
        var customer = Assert.IsType<RqCustomer>(await space.GetObjectByKeyAsync<RqCustomer>(new SpoKeyValue(key)));
        customer.Name = "pending edit";
        Task Refresh() => wholeSpace ? space.RefreshAsync() : space.ReloadObjectAsync(customer);

        var failure = await Assert.ThrowsAsync<SpoWireException>(Refresh);

        Assert.Equal(SpoWireException.ErrorCode, failure.Code);
        Assert.Equal("pending edit", customer.Name);
        Assert.True(space.IsModified);
        reply = Rows(changed);
        await Refresh();
        Assert.Equal("server change", customer.Name);
        Assert.False(space.IsModified);
    }

    [Fact]
    public async Task ReloadAppliesTheRowAndDropsChangesAndAGoneRowIsSpo1092()
    {
        var key = Guid.CreateVersion7();
        var gone = false;
        var remote = new ScriptedRemote(read => read switch
        {
            SpoRemoteGet => Rows(Row(typeof(RqCustomer), key, new { Name = "Ada" })),
            SpoRemoteRefresh => gone ? Rows() : Rows(Row(typeof(RqCustomer), key, new { Name = "Fresh" })),
            _ => Rows(),
        });
        await using var space = Open(remote);
        var customer = (await space.GetObjectByKeyAsync<RqCustomer>(new SpoKeyValue(key)))!;
        customer.Name = "Mine";
        await space.ReloadObjectAsync(customer);
        Assert.Equal("Fresh", customer.Name);
        Assert.False(space.IsModified);
        gone = true;
        var failure = await Assert.ThrowsAsync<SpoObjectSpaceException>(() => space.ReloadObjectAsync(customer));
        Assert.Equal(SpoObjectSpaceException.ReloadRowGone, failure.Code);
    }

    [Fact]
    public async Task RefreshReadsEveryStoredObjectAndDropsThoseThatAreGone()
    {
        var kept = Guid.CreateVersion7();
        var lost = Guid.CreateVersion7();
        var remote = new ScriptedRemote(read => read switch
        {
            SpoRemoteQueryRead => Rows(Row(typeof(RqCustomer), kept, new { Name = "A" }), Row(typeof(RqCustomer), lost, new { Name = "B" })),
            SpoRemoteRefresh => Rows(Row(typeof(RqCustomer), kept, new { Name = "A2" })),
            _ => Rows(),
        });
        await using var space = Open(remote);
        var all = await space.Query<RqCustomer>().ToListAsync();
        all[0].Name = "edited";
        await space.RefreshAsync();
        Assert.Equal("A2", all.Single(c => c.Name == "A2").Name);
        Assert.False(space.IsModified);
        var refresh = Assert.IsType<SpoRemoteRefresh>(remote.Reads[1]);
        Assert.Equal(2, refresh.Keys.Count);
        Assert.Null(await space.GetObjectByKeyAsync<RqCustomer>(new SpoKeyValue(lost)));
    }

    [Fact]
    public async Task AFieldTheServerWithholdsReadsAsSpo1169AndNeverAsADefault()
    {
        var key = Guid.CreateVersion7();
        var remote = new ScriptedRemote(_ => Rows(Row(typeof(RqCustomer), key, omit: ["Name"])));
        await using var space = Open(remote);
        var customer = Assert.Single(await space.Query<RqCustomer>().ToListAsync());
        Assert.Throws<SpoFieldNotGrantedException>(() => { _ = customer.Name; });
        customer.Name = "set";
        Assert.Equal("set", customer.Name);
    }

    [Fact]
    public async Task ARowACorrectServerNeverSendsIsAWireError()
    {
        var key = Guid.CreateVersion7();
        var region = Model.FindEntity(typeof(RqCustomer))!.Metadata.Properties.First(p => p.ClrName == "Region").Number;
        foreach (var bad in new[]
        {
            Row(typeof(RqCustomer), key, omit: ["Region"]),                   // a reference cannot be withheld
            Row(typeof(RqCustomer), key, extraNumbers: [99]),                 // a field the model does not know
            Row(typeof(RqCustomer), key, extraNumbers: [region]),             // a field twice
            Row(typeof(RqCustomer), key) with { Entity = Guid.CreateVersion7() }, // a row of another class
            Row(typeof(RqCustomer), key) with { Company = Guid.CreateVersion7() }, // a company on a class that has none
        })
        {
            await using var space = Open(new ScriptedRemote(_ => Rows(bad)));
            await Assert.ThrowsAsync<SpoWireException>(() => space.Query<RqCustomer>().ToListAsync());
        }
        // A soft-deleted row where deleted rows were not asked for would load as a live object.
        var deleted = Row(typeof(RqOrder), key);
        var isDeleted = Model.FindEntity(typeof(RqOrder))!.PropertyAt(Model.FindEntity(typeof(RqOrder))!.IsDeletedColumn).Number;
        var fields = deleted.Fields.Select(f => f.Number == isDeleted ? new SpoWireField(f.Number, SpoWireValue.From(true)) : f).ToList();
        await using var orders = Open(new ScriptedRemote(_ => Rows(deleted with { Fields = fields })));
        await Assert.ThrowsAsync<SpoWireException>(() => orders.Query<RqOrder>().ToListAsync());
        await using var withDeleted = Open(new ScriptedRemote(_ => Rows(deleted with { Fields = fields })));
        Assert.True(Assert.Single(await withDeleted.Query<RqOrder>().IncludeDeleted().ToListAsync()).SystemIsDeleted);
    }

    [Fact]
    public async Task FindObjectUsesTheIdentityMapForAKeyAndOtherwiseTheFirstMatch()
    {
        var key = Guid.CreateVersion7();
        var remote = Customers((key, "Ada"));
        await using var space = Open(remote);
        var found = await space.FindObjectAsync<RqCustomer>(c => c.Name == "Ada");
        Assert.Equal(key, found!.Id);
        var sent = Assert.IsType<SpoRemoteQueryRead>(Assert.Single(remote.Reads)).Query;
        Assert.Equal(1, sent.Take);
        Assert.Same(found, await space.FindObjectAsync<RqCustomer>(c => c.Id == key));
        Assert.Single(remote.Reads);
    }

    [Fact]
    public async Task QueryOfAParentsCollectionSendsTheParentKeyAsAFilter()
    {
        var order = Guid.CreateVersion7();
        var line = Guid.CreateVersion7();
        var remote = new ScriptedRemote(read => read is SpoRemoteGet
            ? Rows(Row(typeof(RqOrder), order))
            : Rows(Row(typeof(RqLine), line, new { Order = order })));
        await using var space = Open(remote);
        var owner = (await space.GetObjectByKeyAsync<RqOrder>(new SpoKeyValue(order)))!;
        var lines = await space.Query(owner, o => o.Lines).ToListAsync();
        Assert.Equal(line, Assert.Single(lines).Id);
        Assert.Contains(order.ToString(), Assert.IsType<SpoRemoteQueryRead>(remote.Reads[1]).Query.Filter!.Value.GetRawText(), StringComparison.OrdinalIgnoreCase);
    }
}
