using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Remote;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Remote;

/// <summary>The abstract root of a hierarchy: it never has a row of its own.</summary>
[SpoEntity("7a1c0f00-5d11-4c3e-9a01-0e5f6b7c8f01")]
public abstract partial class HcDocument : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";
}

[SpoEntity("7a1c0f00-5d11-4c3e-9a01-0e5f6b7c8f02"), SpoMapInheritance(SpoInheritance.ParentTable)]
public sealed partial class HcNote : HcDocument
{
    [SpoField(2)] public int Pages { get => field; set => SetPropertyValue(nameof(Pages), ref field, value); }
}

[SpoCompanyOwned]
[SpoEntity("7a1c0f00-5d11-4c3e-9a01-0e5f6b7c8f03")]
public partial class HcLedger : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

public sealed class HcModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
        [RqRegion.SpoMetadata, RqCustomer.SpoMetadata, RqOrder.SpoMetadata, RqLine.SpoMetadata, HcDocument.SpoMetadata, HcNote.SpoMetadata];
}

public sealed class HcCompanyModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [HcLedger.SpoMetadata];
}

/// <summary>The seam double of these tests: a session of the test's choice, reads and commits from scripts, every call counted.</summary>
internal sealed class AnswerRemote(SpoRemoteSession session, Func<SpoRemoteRead, SpoRemoteRows>? read = null, Func<SpoChangeSet, SpoRemoteCommitAnswer>? commit = null)
    : ISpoRemoteOperations
{
    public ValueTask<SpoRemoteUploadAnswer> UploadAsync(bool async, SpoRemoteUploadRequest request, Stream content, CancellationToken cancellationToken) => throw new NotSupportedException();

    public ValueTask<Stream> OpenFileAsync(bool async, SpoRemoteFileRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

    public int Calls { get; private set; }

    public ValueTask<SpoRemoteSession> OpenAsync(bool async, SpoRemoteSessionRequest request, CancellationToken cancellationToken) => ValueTask.FromResult(session);

    public ValueTask<SpoRemoteRows> ReadAsync(bool async, SpoRemoteRead request, CancellationToken cancellationToken)
    {
        Calls++;
        return ValueTask.FromResult(read?.Invoke(request) ?? new SpoRemoteRows());
    }

    public ValueTask<object?> ScalarAsync(bool async, SpoRemoteQuery query, CancellationToken cancellationToken)
    {
        Calls++;
        return ValueTask.FromResult<object?>(SpoWireValue.From(0L));
    }

    public ValueTask<SpoRemoteCommitAnswer> CommitAsync(bool async, SpoChangeSet changes, CancellationToken cancellationToken)
    {
        Calls++;
        return ValueTask.FromResult(commit?.Invoke(changes) ?? throw new InvalidOperationException("commit"));
    }

    public ValueTask<SpoRemoteOutcome> OutcomeAsync(bool async, Guid requestId, CancellationToken cancellationToken) => throw new InvalidOperationException("outcome");
}

/// <summary>
/// Card P1.F26.21: the client checks every answer row before it touches an object (created rows as read rows, withheld fields, empty keys and
/// entity ids, inactive companies, abstract classes), and refuses the reads the middle tier cannot answer as one operation.
/// </summary>
public sealed class RemoteAnswerCheckTests
{
    private static readonly SpoModel Model = new SpoModelBuilder().AddModule<HcModule>().Define().BindRemote();
    private static readonly SpoModel CompanyModel = new SpoModelBuilder().AddModule<HcCompanyModule>().UseCompanyMode().Define().BindRemote();
    private static readonly Guid CompanyA = Guid.Parse("7a1c0f00-5d11-4c3e-9a01-0e5f6b7c8fa1");
    private static readonly Guid CompanyB = Guid.Parse("7a1c0f00-5d11-4c3e-9a01-0e5f6b7c8fa2");

    private static Guid Id(Type type) => Model.FindEntity(type)!.Metadata.Id.Value;

    private static int Num(SpoModel model, Type type, string name) => model.FindEntity(type)!.ColumnProperties.First(p => p.ClrName == name).Number;

    private static int Num(Type type, string name) => Num(Model, type, name);

    // A wire row of the class: every field at its default except the given ones, the named fields left out, the entity id where asked.
    private static SpoRemoteRow Row(SpoModel model, Type type, Guid key, object? values = null, string[]? omit = null, bool withEntity = false)
    {
        var info = model.FindEntity(type)!;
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
        return new SpoRemoteRow
        {
            Entity = withEntity ? info.Metadata.Id.Value : null,
            Key = SpoWireValue.From(key),
            Version = info.HasVersion ? 1 : null,
            Fields = fields,
        };
    }

    private static SpoRemoteRow Row(Type type, Guid key, object? values = null, string[]? omit = null, bool withEntity = false) =>
        Row(Model, type, key, values, omit, withEntity);

    private static async Task<SpoObjectSpace> OpenAsync(AnswerRemote remote, SpoModel? model = null, IReadOnlyList<Guid>? companies = null) =>
        await SpoObjectSpace.OpenRemoteAsync(true, model ?? Model, remote, companies ?? [], null, false, default);

    private static SpoRemoteSession Session(IReadOnlyList<Guid>? companies = null, int maxPageSize = 1000) =>
        RemoteTestKit.Session(companies: companies, allowed: companies is null ? null : [.. companies, CompanyB]) with
        {
            Limits = RemoteTestKit.Limits with { MaxPageSize = maxPageSize },
        };

    private static Guid KeyOf(SpoRemoteChange change) => (Guid)change.Key.ToClr(SpoWireType.Of(typeof(Guid)))!;

    // An answer that saves the first entry (an order) with the given row parts and reports the given created rows.
    private static Func<SpoChangeSet, SpoRemoteCommitAnswer> SaveOrder(Func<Guid, SpoRemoteRow>? row = null, params SpoRemoteRow[] created) => set => new()
    {
        Entries = [new SpoRemoteEntryAnswer
        {
            Index = 0,
            Status = SpoRemoteEntryStatus.Saved,
            Row = row?.Invoke(KeyOf(set.Entries[0])) ?? new SpoRemoteRow { Key = set.Entries[0].Key, Version = 1, Fields = [] },
        }],
        Created = created.Length == 0 ? null : created,
    };

    // ---- Created rows are read rows ----

    [Fact]
    public async Task AFieldACreatedRowWithholdsThrowsSpo1169AndNeverReadsAsADefault()
    {
        var made = Guid.CreateVersion7();
        var remote = new AnswerRemote(Session(), commit: SaveOrder(created: Row(typeof(RqCustomer), made, omit: ["Name"], withEntity: true) with { Withheld = [Num(typeof(RqCustomer), "Name")] }));
        await using var space = await OpenAsync(remote);
        space.CreateObject<RqOrder>().Title = "mine";

        await space.CommitChangesAsync();

        var customer = (await space.GetObjectByKeyAsync<RqCustomer>(new SpoKeyValue(made)))!;
        Assert.Throws<SpoFieldNotGrantedException>(() => { _ = customer.Name; });
        Assert.Null(customer.Region);
        Assert.Equal(1, remote.Calls); // the created row is tracked: no read was needed to find it
        customer.Name = "own";
        Assert.Equal("own", customer.Name);
    }

    [Fact]
    public async Task ACreatedRowACorrectServerNeverSendsChangesNothing()
    {
        var made = Guid.CreateVersion7();
        var name = Num(typeof(RqCustomer), "Name");
        var region = Num(typeof(RqCustomer), "Region");
        foreach (var (why, bad) in new (string, SpoRemoteRow)[]
        {
            ("a field that cannot be withheld is missing", Row(typeof(RqCustomer), made, omit: ["Region"], withEntity: true)),
            ("a soft-deleted row", Row(typeof(RqOrder), made, new { IsDeleted = true }, withEntity: true)),
            ("no entity id", Row(typeof(RqCustomer), made)),
            ("an empty entity id", Row(typeof(RqCustomer), made) with { Entity = Guid.Empty }),
            ("an abstract class", Row(typeof(HcNote), made) with { Entity = Id(typeof(HcDocument)), Fields = [new SpoWireField(Num(typeof(HcDocument), "Title"), SpoWireValue.From("t"))] }),
            ("an empty key", Row(typeof(RqCustomer), Guid.Empty, withEntity: true)),
            ("a company on a class that has none", Row(typeof(RqCustomer), made, withEntity: true) with { Company = CompanyA }),
            ("a withheld field that is also sent", Row(typeof(RqCustomer), made, withEntity: true) with { Withheld = [name] }),
            ("a withheld reference", Row(typeof(RqCustomer), made, omit: ["Region"], withEntity: true) with { Withheld = [region] }),
            ("a withheld field the model does not know", Row(typeof(RqCustomer), made, withEntity: true) with { Withheld = [99] }),
        })
        {
            var remote = new AnswerRemote(Session(), commit: SaveOrder(created: bad));
            await using var space = await OpenAsync(remote);
            var order = space.CreateObject<RqOrder>();
            order.Title = "mine";
            var error = await Record.ExceptionAsync(() => space.CommitChangesAsync());
            Assert.True(error is SpoWireException { Code: "SPO1200" }, why + ": " + error);
            Assert.True(space.IsModified, why);
            Assert.True(space.IsNewObject(order), why);
        }
    }

    // ---- Withheld fields of a saved entry ----

    [Fact]
    public async Task AReadDeniedFieldAServerHookChangedReadsAsNotGrantedOnTheInsertedObject()
    {
        var title = Num(typeof(RqOrder), "Title");
        var rank = Num(typeof(RqOrder), "Rank");
        var remote = new AnswerRemote(Session(), commit: SaveOrder(key => new SpoRemoteRow
        {
            Key = SpoWireValue.From(key),
            Version = 1,
            Fields = [new SpoWireField(rank, SpoWireValue.From(9))],
            Withheld = [title],
        }));
        await using var space = await OpenAsync(remote);
        var order = space.CreateObject<RqOrder>();
        order.Title = "the client's";
        order.Total = 5m;

        await space.CommitChangesAsync();

        Assert.Throws<SpoFieldNotGrantedException>(() => { _ = order.Title; });
        Assert.Equal((9, 5m), (order.Rank, order.Total)); // the server's value, and the client's own value the server left alone
        Assert.False(space.IsModified);
        order.Title = "again";
        Assert.Equal("again", order.Title);
    }

    [Fact]
    public async Task AFieldTheServerSendsAgainIsGrantedAgain()
    {
        var key = Guid.CreateVersion7();
        var title = Num(typeof(RqOrder), "Title");
        var commits = 0;
        var remote = new AnswerRemote(Session(), read => new SpoRemoteRows { Rows = [Row(typeof(RqOrder), key, omit: ["Title"])] }, set => new()
        {
            Entries = [new SpoRemoteEntryAnswer
            {
                Index = 0,
                Status = SpoRemoteEntryStatus.Saved,
                Row = new SpoRemoteRow { Key = set.Entries[0].Key, Version = 1 + ++commits, Fields = [new SpoWireField(title, SpoWireValue.From("granted"))] },
            }],
        });
        await using var space = await OpenAsync(remote);
        var order = (await space.GetObjectByKeyAsync<RqOrder>(new SpoKeyValue(key)))!;
        Assert.Throws<SpoFieldNotGrantedException>(() => { _ = order.Title; });
        order.Rank = 3;

        await space.CommitChangesAsync();

        Assert.Equal("granted", order.Title);
    }

    [Fact]
    public async Task AMalformedWithheldListOnASavedEntryChangesNothing()
    {
        var title = Num(typeof(RqOrder), "Title");
        var customer = Num(typeof(RqOrder), "Customer");
        foreach (var (why, withheld, fields) in new (string, int[], SpoWireField[])[]
        {
            ("unknown field", [99], []),
            ("also sent", [title], [new SpoWireField(title, SpoWireValue.From("x"))]),
            ("twice", [title, title], []),
            ("a reference", [customer], []),
            ("a system field", [1000002], []),
        })
        {
            var remote = new AnswerRemote(Session(), commit: SaveOrder(key => new SpoRemoteRow { Key = SpoWireValue.From(key), Version = 1, Fields = fields, Withheld = withheld }));
            await using var space = await OpenAsync(remote);
            var order = space.CreateObject<RqOrder>();
            order.Title = "mine";
            var error = await Record.ExceptionAsync(() => space.CommitChangesAsync());
            Assert.True(error is SpoWireException { Code: "SPO1200" }, why + ": " + error);
            Assert.True(space.IsNewObject(order), why);
            Assert.Equal("mine", order.Title);
        }
    }

    // ---- Keys, entity ids, companies and abstract classes of every answer row ----

    [Fact]
    public async Task AReadRowWithAnEmptyKeyOrOfAnAbstractClassIsAWireErrorNotANullReference()
    {
        foreach (var (why, bad) in new (string, SpoRemoteRows)[]
        {
            ("an empty key", new() { Rows = [Row(typeof(RqCustomer), Guid.Empty)] }),
            ("an empty entity id", new() { Rows = [Row(typeof(RqCustomer), Guid.CreateVersion7()) with { Entity = Guid.Empty }] }),
        })
        {
            await using var space = await OpenAsync(new AnswerRemote(Session(), _ => bad));
            var error = await Record.ExceptionAsync(() => space.Query<RqCustomer>().ToListAsync());
            Assert.True(error is SpoWireException { Code: "SPO1200" }, why + ": " + error);
        }

        // A row of the abstract root without the concrete class: the root has no objects of its own.
        var abstractRow = new SpoRemoteRow { Key = SpoWireValue.From(Guid.CreateVersion7()), Fields = [new SpoWireField(Num(typeof(HcDocument), "Title"), SpoWireValue.From("t"))] };
        await using (var space = await OpenAsync(new AnswerRemote(Session(), _ => new SpoRemoteRows { Rows = [abstractRow] })))
            Assert.Equal("SPO1200", (await Assert.ThrowsAsync<SpoWireException>(() => space.Query<HcDocument>().ToListAsync())).Code);

        // The concrete class decodes.
        var note = Row(typeof(HcNote), Guid.CreateVersion7(), new { Title = "n", Pages = 2 }, withEntity: true);
        await using (var space = await OpenAsync(new AnswerRemote(Session(), _ => new SpoRemoteRows { Rows = [note] })))
            Assert.IsType<HcNote>(Assert.Single(await space.Query<HcDocument>().ToListAsync()));
    }

    [Fact]
    public async Task ARowOfACompanyOutsideTheActiveOnesIsAWireErrorBeforeAnyObjectIsTouched()
    {
        var key = Guid.CreateVersion7();
        foreach (var (why, company) in new (string, Guid?)[] { ("an allowed company that is not active", CompanyB), ("an empty company", Guid.Empty), ("no company", null) })
        {
            var row = Row(CompanyModel, typeof(HcLedger), key) with { Company = company };
            var remote = new AnswerRemote(Session([CompanyA]), _ => new SpoRemoteRows { Rows = [row] });
            await using var space = await OpenAsync(remote, CompanyModel, [CompanyA]);
            var error = await Record.ExceptionAsync(() => space.Query<HcLedger>().ToListAsync());
            Assert.True(error is SpoWireException { Code: "SPO1200" }, why + ": " + error);
        }

        // The active company reads.
        var good = Row(CompanyModel, typeof(HcLedger), key, new { Name = "ok" }) with { Company = CompanyA };
        await using (var space = await OpenAsync(new AnswerRemote(Session([CompanyA]), _ => new SpoRemoteRows { Rows = [good] }), CompanyModel, [CompanyA]))
            Assert.Equal("ok", Assert.Single(await space.Query<HcLedger>().ToListAsync()).Name);
    }

    [Fact]
    public async Task ACommitAnswerRowOfACompanyOutsideTheActiveOnesChangesNothing()
    {
        var ledger = CompanyModel.FindEntity(typeof(HcLedger))!.Metadata.Id.Value;
        foreach (var (why, answer) in new (string, Func<SpoChangeSet, SpoRemoteCommitAnswer>)[]
        {
            ("an entry row of an inactive company", set => new()
            {
                Entries = [new SpoRemoteEntryAnswer { Index = 0, Status = SpoRemoteEntryStatus.Saved, Row = new SpoRemoteRow { Key = set.Entries[0].Key, Company = CompanyB, Fields = [] } }],
            }),
            ("a created row of an inactive company", set => new()
            {
                Entries = [new SpoRemoteEntryAnswer { Index = 0, Status = SpoRemoteEntryStatus.Saved }],
                Created = [Row(CompanyModel, typeof(HcLedger), Guid.CreateVersion7(), withEntity: true) with { Entity = ledger, Company = CompanyB }],
            }),
            ("a created row without its company", set => new()
            {
                Entries = [new SpoRemoteEntryAnswer { Index = 0, Status = SpoRemoteEntryStatus.Saved }],
                Created = [Row(CompanyModel, typeof(HcLedger), Guid.CreateVersion7(), withEntity: true) with { Entity = ledger }],
            }),
        })
        {
            var remote = new AnswerRemote(Session([CompanyA]), commit: answer);
            await using var space = await OpenAsync(remote, CompanyModel, [CompanyA]);
            var mine = space.CreateObject<HcLedger>();
            mine.Name = "mine";
            var error = await Record.ExceptionAsync(() => space.CommitChangesAsync());
            Assert.True(error is SpoWireException { Code: "SPO1200" }, why + ": " + error);
            Assert.True(space.IsNewObject(mine), why);
        }

        // A created row of the active company is brought in with that company.
        var made = Guid.CreateVersion7();
        var good = new AnswerRemote(Session([CompanyA]), commit: _ => new()
        {
            Entries = [new SpoRemoteEntryAnswer { Index = 0, Status = SpoRemoteEntryStatus.Saved }],
            Created = [Row(CompanyModel, typeof(HcLedger), made, new { Name = "made" }, withEntity: true) with { Company = CompanyA }],
        });
        await using var ok = await OpenAsync(good, CompanyModel, [CompanyA]);
        ok.CreateObject<HcLedger>().Name = "mine";
        await ok.CommitChangesAsync();
        var brought = (await ok.GetObjectByKeyAsync<HcLedger>(new SpoKeyValue(made)))!;
        Assert.Equal("made", brought.Name);
        Assert.Equal(CompanyA, ok.GetCompanyOf(brought));
    }

    // ---- Paging edges ----

    [Fact]
    public async Task ToPageTakesTheSmallerOfTheModelAndTheSessionMaxPageSize()
    {
        var remote = new AnswerRemote(Session(maxPageSize: 10));
        await using var space = await OpenAsync(remote);

        Assert.Throws<ArgumentOutOfRangeException>(() => space.Query<RqCustomer>().OrderBy(x => x.Name).ToPage(1, 11));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => space.Query<RqCustomer>().OrderBy(x => x.Name).ToPageAsync(1, 11));
        Assert.Throws<ArgumentOutOfRangeException>(() => space.Query<RqCustomer>().OrderBy(x => x.Name).ToPageAfter(null, 11));
        Assert.Equal(0, remote.Calls);

        var page = await space.Query<RqCustomer>().OrderBy(x => x.Name).ToPageAsync(1, 10, count: false);
        Assert.Empty(page.Items);
        Assert.Equal(1, remote.Calls);
    }

    [Fact]
    public async Task ToPageWithTotalsAndChunkedStreamingAreRefusedBeforeAnyRead()
    {
        var remote = new AnswerRemote(Session());
        await using var space = await OpenAsync(remote);
        var sorted = space.Query<RqOrder>().OrderBy(x => x.Title);

        Assert.Equal("SPO1216", Assert.Throws<SpoObjectSpaceException>(() => sorted.ToPage(1, 10, q => q.Sum(x => x.Rank))).Code);
        Assert.Equal("SPO1216", (await Assert.ThrowsAsync<SpoObjectSpaceException>(() => sorted.ToPageAsync(1, 10, q => q.Sum(x => x.Rank)))).Code);
        Assert.Equal("SPO1216", Assert.Throws<SpoObjectSpaceException>(() => sorted.AsEnumerable(50)).Code);
        Assert.Equal("SPO1216", Assert.Throws<SpoObjectSpaceException>(() => sorted.AsAsyncEnumerable(50)).Code);
        Assert.Equal("SPO1216", Assert.Throws<SpoObjectSpaceException>(() => space.Query<RqOrder>().Include(x => x.Lines).AsEnumerable()).Code);
        Assert.Equal(0, remote.Calls);
    }
}
