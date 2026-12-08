using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Remote;
using Frelis.SPO.Provider.SQLite;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

[SpoEntity("7a1c0f00-5d11-4c3e-9a01-0e5f6b7c9a01")]
public partial class SeCustomer : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    // Stored as text on SQLite, where it does not compare in SQL (D-46, D-67).
    [SpoField(2)] public decimal Credit { get => field; set => SetPropertyValue(nameof(Credit), ref field, value); }

    [SpoAssociation("SeOrder-Customer")] public partial SpoCollection<SeOrder> Orders { get; }
}

[SpoEntity("7a1c0f00-5d11-4c3e-9a01-0e5f6b7c9a02")]
public partial class SeOrder : SPOBaseObject
{
    [SpoField(1)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";
    [SpoField(2), SpoAssociation("SeOrder-Customer")] public partial SeCustomer? Customer { get; set; }
}

[SpoEntity("7a1c0f00-5d11-4c3e-9a01-0e5f6b7c9a03")]
public partial class SePost : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";

    [SpoAssociation("SePost-Tags")] public partial SpoCollection<SeTag> Tags { get; }
}

[SpoEntity("7a1c0f00-5d11-4c3e-9a01-0e5f6b7c9a04")]
public partial class SeTag : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoAssociation("SePost-Tags")] public partial SpoCollection<SePost> Posts { get; }
}

public sealed class SeModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [SeCustomer.SpoMetadata, SeOrder.SpoMetadata, SePost.SpoMetadata, SeTag.SpoMetadata];
}

/// <summary>Server read entries (card P1.F26.6) on real SQLite: by entity id and field number, under the caller's read filter.</summary>
public sealed class ServerEntriesTests
{
    // Customers named "hidden" are not readable for this context, as a row restriction of the data layer.
    private sealed class HideCustomers : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) =>
            operation == SpoOperation.Read && type.ClrName == SeCustomer.SpoMetadata.ClrName ? SpoFilter.FromLambda<SeCustomer>(c => c.Name != "hidden") : null;
    }

    private static Guid Id(EntityMetadata metadata) => metadata.Id.Value;

    private static int Num(EntityMetadata metadata, string name) => metadata.Properties.First(p => p.ClrName == name).Number;

    private static Guid KeyOf(SpoRemoteRow row) => (Guid)row.Key.ToClr(SpoWireType.Of(typeof(Guid)))!;

    private static object? FieldOf(SpoRemoteRow row, EntityMetadata metadata, string name, Type type) =>
        row.Fields.Where(f => f.Number == Num(metadata, name)).Select(f => f.Value.ToClr(SpoWireType.Of(type))).FirstOrDefault();

    private sealed record Seed(SpoObjectSpace Server, Guid Visible, Guid Hidden, Guid OrderA, Guid OrderB, Guid OrderOfHidden, Guid Post, Guid Tag, Guid TagTwo) : IDisposable
    {
        public ISpoObjectSpaceFactory? Factory { get; init; }

        public ISpoObjectSpaceFactory? Seeding { get; init; }

        public void Dispose()
        {
            Server.Dispose();
            (Factory as IDisposable)?.Dispose();
            (Seeding as IDisposable)?.Dispose();
        }
    }

    private static Seed Open()
    {
        // The seed writes through a layer without the restriction (a write that refers to a row the context cannot read is denied), onto the same shared database.
        var connection = "Data Source=spo-se-" + Guid.NewGuid().ToString("N") + ";Mode=Memory;Cache=Shared";
        var definition = new SpoModelBuilder().AddModule<SeModule>().Define();
        var seeding = SpoDataLayers.Create(d => d.Default(definition, new SqliteProvider(), connection));
        var factory = SpoDataLayers.Create(d => d.Default(definition, new SqliteProvider(), connection, o => o.UseQueryFilter(new HideCustomers())));
        Guid visible, hidden, a, b, c, post, tag, tag2;
        using (var writer = seeding.CreateObjectSpace())
        {
            var v = writer.CreateObject<SeCustomer>();
            v.Name = "visible";
            var h = writer.CreateObject<SeCustomer>();
            h.Name = "hidden";
            var oa = writer.CreateObject<SeOrder>();
            oa.Title = "A";
            oa.Customer = v;
            var ob = writer.CreateObject<SeOrder>();
            ob.Title = "B";
            ob.Customer = v;
            var oc = writer.CreateObject<SeOrder>();
            oc.Title = "C";
            oc.Customer = h;
            var p = writer.CreateObject<SePost>();
            p.Title = "post";
            var t = writer.CreateObject<SeTag>();
            t.Name = "tag";
            var t2 = writer.CreateObject<SeTag>();
            t2.Name = "tag2";
            p.Tags.Add(t);
            p.Tags.Add(t2);
            writer.CommitChanges();
            (visible, hidden, a, b, c, post, tag, tag2) = (v.Id, h.Id, oa.Id, ob.Id, oc.Id, p.Id, t.Id, t2.Id);
        }
        return new Seed((SpoObjectSpace)factory.CreateObjectSpace(), visible, hidden, a, b, c, post, tag, tag2) { Factory = factory, Seeding = seeding };
    }

    [Fact]
    public async Task GetAnswersTheRowWithKeyVersionAndFieldsAndAHiddenRowLikeAMissingOne()
    {
        using var seed = Open();
        var answer = await seed.Server.ServerGetAsync(true, Id(SeCustomer.SpoMetadata), SpoWireValue.From(seed.Visible), false, default);
        var row = Assert.Single(answer.Rows);
        Assert.Equal(seed.Visible, KeyOf(row));
        Assert.Equal("visible", FieldOf(row, SeCustomer.SpoMetadata, "Name", typeof(string)));
        Assert.Null(row.Version);
        Assert.Empty((await seed.Server.ServerGetAsync(true, Id(SeCustomer.SpoMetadata), SpoWireValue.From(seed.Hidden), false, default)).Rows);
        Assert.Empty((await seed.Server.ServerGetAsync(true, Id(SeCustomer.SpoMetadata), SpoWireValue.From(Guid.CreateVersion7()), false, default)).Rows);
        var order = Assert.Single((await seed.Server.ServerGetAsync(false, Id(SeOrder.SpoMetadata), SpoWireValue.From(seed.OrderA), false, default)).Rows);
        Assert.Equal(1, order.Version);
        // The reference travels as the key of its target, and the system fields and the key are not among the fields.
        Assert.Equal(seed.Visible, FieldOf(order, SeOrder.SpoMetadata, "Customer", typeof(Guid)));
        Assert.DoesNotContain(order.Fields, f => f.Number == Num(SeOrder.SpoMetadata, "Id"));
    }

    [Fact]
    public async Task AQueryUsesTheFilterTheSortAndThePagingAndNeverReturnsAHiddenRow()
    {
        using var seed = Open();
        var customers = await seed.Server.ServerQueryAsync(true, new ServerQuery(Id(SeCustomer.SpoMetadata), null, null, null, null, false, false), default);
        Assert.Equal([seed.Visible], customers.Rows.Select(KeyOf));

        var filter = SpoFilter.FromLambda<SeOrder>(o => o.Title != "A");
        var sorted = await seed.Server.ServerQueryAsync(true,
            new ServerQuery(Id(SeOrder.SpoMetadata), filter, [new SpoRemoteSort { Path = [Num(SeOrder.SpoMetadata, "Title")], Descending = true }], null, null, false, false), default);
        // Order C belongs to a customer the context cannot read, but orders are readable on their own: the filter on the order decides.
        Assert.Equal(["C", "B"], sorted.Rows.Select(r => (string)FieldOf(r, SeOrder.SpoMetadata, "Title", typeof(string))!));
        var page = await seed.Server.ServerQueryAsync(false,
            new ServerQuery(Id(SeOrder.SpoMetadata), null, [new SpoRemoteSort { Path = [Num(SeOrder.SpoMetadata, "Title")] }], 1, 1, false, false), default);
        Assert.Equal("B", (string)FieldOf(Assert.Single(page.Rows), SeOrder.SpoMetadata, "Title", typeof(string))!);
    }

    private static string Title(SpoRemoteRow row) => (string)FieldOf(row, SeOrder.SpoMetadata, "Title", typeof(string))!;

    // Card P1.F26.17: a sort and a filter through a reference join the target as a local query does; a target row the caller cannot read is NULL.
    [Fact]
    public async Task SortAndFilterThroughAReferenceJoinTheTargetAndAHiddenTargetReadsAsMissing()
    {
        using var seed = Open();
        var order = Id(SeOrder.SpoMetadata);
        int[] customerName = [Num(SeOrder.SpoMetadata, "Customer"), Num(SeCustomer.SpoMetadata, "Name")];
        // Order C's customer is hidden: its name is NULL, which sorts first ascending (D-61) and last descending; A and B tie and follow by key (a Guid v7 is not ordered within a millisecond, so only the sets are compared).
        var up = await seed.Server.ServerQueryAsync(true, new ServerQuery(order, null, [new SpoRemoteSort { Path = customerName }], null, null, false, false), default);
        Assert.Equal("C", Title(up.Rows[0]));
        Assert.Equal(["A", "B"], up.Rows.Skip(1).Select(Title).Order());
        var down = await seed.Server.ServerQueryAsync(true, new ServerQuery(order, null, [new SpoRemoteSort { Path = customerName, Descending = true }], null, null, false, false), default);
        Assert.Equal("C", Title(down.Rows[2]));
        Assert.Equal(["A", "B"], down.Rows.Take(2).Select(Title).Order());

        var visible = SpoFilter.FromLambda<SeOrder>(o => o.Customer!.Name == "visible");
        Assert.Equal(["A", "B"], (await seed.Server.ServerQueryAsync(true, new ServerQuery(order, visible, [new SpoRemoteSort { Path = [Num(SeOrder.SpoMetadata, "Title")] }], null, null, false, false), default)).Rows.Select(Title));
        var hidden = SpoFilter.FromLambda<SeOrder>(o => o.Customer!.Name == "hidden");
        Assert.Empty((await seed.Server.ServerQueryAsync(true, new ServerQuery(order, hidden, null, null, null, false, false), default)).Rows);
        // The same through a scalar: the join works for a count.
        Assert.Equal(2, await seed.Server.ServerScalarAsync(true, new ServerQuery(order, visible, null, null, null, false, false), SpoRemoteTerminal.Count, null, default));
    }

    private sealed class Clock(DateTimeOffset start) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = start;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static ServerQuery Page(string? after, Clock clock, int size = 1, TimeSpan? lifetime = null, string? sortBy = "Title", bool descending = false) =>
        new(Id(SeOrder.SpoMetadata), null, sortBy is null ? null : [new SpoRemoteSort { Path = [Num(SeOrder.SpoMetadata, sortBy)], Descending = descending }], null, size, false, false, null, null,
            new ServerCursor(after, clock, lifetime ?? TimeSpan.FromHours(1)));

    // Card P1.F26.17: a keyset page is at most its size, with a signed continuation; three pages give every row once, in order.
    [Fact]
    public async Task KeysetPagesGiveEveryRowOnceInOrderAndTheLastPageHasNoContinuation()
    {
        using var seed = Open();
        var clock = new Clock(new DateTimeOffset(2026, 11, 24, 12, 0, 0, TimeSpan.Zero));
        var titles = new List<string>();
        string? cursor = null;
        var pages = 0;
        do
        {
            var answer = await seed.Server.ServerQueryAsync(true, Page(cursor, clock, descending: true), default);
            Assert.True(answer.Rows.Count <= 1);
            titles.AddRange(answer.Rows.Select(Title));
            cursor = answer.Continuation;
            pages++;
        }
        while (cursor is not null && pages < 10);
        Assert.Equal(["C", "B", "A"], titles);
        Assert.Equal(3, pages);

        // A page through a reference path sort pages the same way (the key behind the path is read beside the entity's columns).
        int[] customerName = [Num(SeOrder.SpoMetadata, "Customer"), Num(SeCustomer.SpoMetadata, "Name")];
        var first = await seed.Server.ServerQueryAsync(true, new ServerQuery(Id(SeOrder.SpoMetadata), null, [new SpoRemoteSort { Path = customerName, Descending = true }], null, 2, false, false, null, null, new ServerCursor(null, clock, TimeSpan.FromHours(1))), default);
        Assert.Equal(["A", "B"], first.Rows.Select(Title).Order()); // they tie on the customer name; their order follows a Guid v7 key
        var second = await seed.Server.ServerQueryAsync(true, new ServerQuery(Id(SeOrder.SpoMetadata), null, [new SpoRemoteSort { Path = customerName, Descending = true }], null, 2, false, false, null, null, new ServerCursor(first.Continuation, clock, TimeSpan.FromHours(1))), default);
        Assert.Equal(["C"], second.Rows.Select(Title));
        Assert.Null(second.Continuation);
    }

    [Fact]
    public async Task AKeysetCursorExpiresAfterItsLifetimeAndIsRefusedForAnotherQueryOrWhenChanged()
    {
        using var seed = Open();
        var clock = new Clock(new DateTimeOffset(2026, 11, 24, 12, 0, 0, TimeSpan.Zero));
        var cursor = (await seed.Server.ServerQueryAsync(true, Page(null, clock), default)).Continuation!;

        // Valid up to the lifetime, expired after it.
        clock.Now += TimeSpan.FromHours(1);
        Assert.NotNull((await seed.Server.ServerQueryAsync(true, Page(cursor, clock), default)).Rows);
        clock.Now += TimeSpan.FromSeconds(1);
        Assert.Equal(SpoCursorException.ExpiredCode, (await Assert.ThrowsAsync<SpoCursorException>(() => seed.Server.ServerQueryAsync(true, Page(cursor, clock), default))).Code);
        clock.Now = new DateTimeOffset(2026, 11, 24, 12, 0, 0, TimeSpan.Zero);

        // Another sort is another query; a changed or truncated cursor is invalid; none of them reads a row.
        Assert.Equal(SpoCursorException.NotThisQueryCode, (await Assert.ThrowsAsync<SpoCursorException>(() => seed.Server.ServerQueryAsync(true, Page(cursor, clock, descending: true), default))).Code);
        var flipped = cursor[..20] + (cursor[20] == 'A' ? 'B' : 'A') + cursor[21..];
        Assert.Equal(SpoCursorException.InvalidCode, (await Assert.ThrowsAsync<SpoCursorException>(() => seed.Server.ServerQueryAsync(true, Page(flipped, clock), default))).Code);
        Assert.Equal(SpoCursorException.InvalidCode, (await Assert.ThrowsAsync<SpoCursorException>(() => seed.Server.ServerQueryAsync(true, Page(cursor[..^4], clock), default))).Code);
        // A local cursor (version 1) is not a server cursor.
        var local = await seed.Server.Query<SeOrder>().OrderBy(o => o.Title).ToPageAfterAsync(null, 1);
        Assert.Equal(SpoCursorException.InvalidCode, (await Assert.ThrowsAsync<SpoCursorException>(() => seed.Server.ServerQueryAsync(true, Page(local.NextCursor, clock), default))).Code);
    }

    [Fact]
    public async Task SoftDeletedRowsComeOnlyWhenAsked()
    {
        using var seed = Open();
        seed.Server.Delete((await seed.Server.GetObjectByKeyAsync<SeOrder>(seed.OrderA))!);
        await seed.Server.CommitChangesAsync();
        var order = Id(SeOrder.SpoMetadata);
        Assert.Equal(2, (await seed.Server.ServerQueryAsync(true, new ServerQuery(order, null, null, null, null, false, false), default)).Rows.Count);
        Assert.Equal(3, (await seed.Server.ServerQueryAsync(true, new ServerQuery(order, null, null, null, null, true, false), default)).Rows.Count);
        Assert.Equal([seed.OrderA], (await seed.Server.ServerQueryAsync(true, new ServerQuery(order, null, null, null, null, false, true), default)).Rows.Select(KeyOf));
        Assert.Empty((await seed.Server.ServerGetAsync(true, order, SpoWireValue.From(seed.OrderA), false, default)).Rows);
        Assert.Single((await seed.Server.ServerGetAsync(true, order, SpoWireValue.From(seed.OrderA), true, default)).Rows);
    }

    [Fact]
    public async Task ALoadAnswersTheChildrenOfVisibleOwnersOnlyAndAHiddenOwnerIsMissing()
    {
        using var seed = Open();
        var answer = await seed.Server.ServerLoadAsync(true, new SpoRemoteLoad
        {
            Entity = Id(SeCustomer.SpoMetadata),
            Association = "Orders",
            OwnerKeys = [SpoWireValue.From(seed.Visible), SpoWireValue.From(seed.Hidden), SpoWireValue.From(Guid.CreateVersion7())],
        }, default);
        Assert.Equal(new[] { seed.OrderA, seed.OrderB }.Order(), answer.Rows.Select(KeyOf).Order());
        Assert.DoesNotContain(seed.OrderOfHidden, answer.Rows.Select(KeyOf));
        Assert.Null(answer.Links);
        // Only a hidden owner asked: nothing at all.
        var none = await seed.Server.ServerLoadAsync(false, new SpoRemoteLoad { Entity = Id(SeCustomer.SpoMetadata), Association = "Orders", OwnerKeys = [SpoWireValue.From(seed.Hidden)] }, default);
        Assert.Empty(none.Rows);
    }

    [Fact]
    public async Task AManyToManyLoadAnswersThePairsAndTheTargetRows()
    {
        using var seed = Open();
        var answer = await seed.Server.ServerLoadAsync(true, new SpoRemoteLoad { Entity = Id(SePost.SpoMetadata), Association = "Tags", OwnerKeys = [SpoWireValue.From(seed.Post)] }, default);
        Assert.Equal(new[] { seed.Tag, seed.TagTwo }.Order(), answer.Rows.Select(KeyOf).Order());
        Assert.Equal(2, answer.Links!.Count);
        Assert.All(answer.Links, pair => Assert.Equal(seed.Post, (Guid)pair[0].ToClr(SpoWireType.Of(typeof(Guid)))!));
        Assert.Equal(new[] { seed.Tag, seed.TagTwo }.Order(), answer.Links.Select(p => (Guid)p[1].ToClr(SpoWireType.Of(typeof(Guid)))!).Order());
    }

    [Fact]
    public async Task ARefreshAnswersCurrentRowsAndTellsMissingAndHiddenApartFromNothing()
    {
        using var seed = Open();
        seed.Server.Delete((await seed.Server.GetObjectByKeyAsync<SeOrder>(seed.OrderA))!);
        await seed.Server.CommitChangesAsync();
        var gone = Guid.CreateVersion7();
        var orders = await seed.Server.ServerRefreshAsync(true, new SpoRemoteRefresh
        {
            Entity = Id(SeOrder.SpoMetadata),
            Keys = [SpoWireValue.From(seed.OrderA), SpoWireValue.From(seed.OrderB), SpoWireValue.From(gone)],
        }, default);
        // A soft-deleted row is a row; only the key that is not there is gone.
        Assert.Equal(new[] { seed.OrderA, seed.OrderB }.Order(), orders.Rows.Select(KeyOf).Order());
        Assert.Equal([gone], orders.Gone!.Select(g => (Guid)g.ToClr(SpoWireType.Of(typeof(Guid)))!));
        var customers = await seed.Server.ServerRefreshAsync(false, new SpoRemoteRefresh
        {
            Entity = Id(SeCustomer.SpoMetadata),
            Keys = [SpoWireValue.From(seed.Visible), SpoWireValue.From(seed.Hidden)],
        }, default);
        Assert.Equal([seed.Visible], customers.Rows.Select(KeyOf));
        Assert.Equal([seed.Hidden], customers.Gone!.Select(g => (Guid)g.ToClr(SpoWireType.Of(typeof(Guid)))!));
    }

    // Card P1.F26.23: a count or an aggregate after a sort and a page answers over the page, as a local query does.
    [Fact]
    public async Task AScalarAfterAPageAnswersOverThePage()
    {
        using var seed = Open();
        var order = Id(SeOrder.SpoMetadata);
        var title = Num(SeOrder.SpoMetadata, "Title");
        Assert.Equal(1, await seed.Server.ServerScalarAsync(true, new ServerQuery(order, null, [new SpoRemoteSort { Path = [title] }], 1, 1, false, false), SpoRemoteTerminal.Count, null, default));
        Assert.Equal(1L, await seed.Server.ServerScalarAsync(true, new ServerQuery(order, null, [new SpoRemoteSort { Path = [title] }], 2, null, false, false), SpoRemoteTerminal.LongCount, null, default));
        Assert.Equal(false, await seed.Server.ServerScalarAsync(true, new ServerQuery(order, null, [new SpoRemoteSort { Path = [title] }], 3, 1, false, false), SpoRemoteTerminal.Any, null, default));
    }

    // Card P1.F26.23: an aggregate the local translator refuses (a column that does not compare in SQL) is refused on the server by the same rule,
    // naming the class and field for the wire.
    [Fact]
    public async Task AnAggregateOverAColumnThatDoesNotCompareInSqlIsRefusedLikeLocally()
    {
        using var seed = Open();
        var credit = Num(SeCustomer.SpoMetadata, "Credit");
        var local = Assert.Throws<SpoQueryNotSupportedException>(() => seed.Server.Query<SeCustomer>().Max(c => c.Credit));

        var refused = await Assert.ThrowsAsync<SpoQueryNotSupportedException>(() =>
            seed.Server.ServerScalarAsync(true, new ServerQuery(Id(SeCustomer.SpoMetadata), null, null, null, null, false, false), SpoRemoteTerminal.Max, credit, default));

        Assert.Equal(local.Operator, refused.Operator);
        Assert.Equal((Id(SeCustomer.SpoMetadata), credit), (refused.Entity, refused.Field));
    }

    // Card P1.F26.24: a sort the local translator refuses (a column that does not compare in SQL) is refused on the server by the same rule, for a
    // list and a scalar alike and through a reference too, before anything is read, naming the class and field of the column for the wire.
    [Fact]
    public async Task ASortByAColumnThatDoesNotCompareInSqlIsRefusedLikeLocally()
    {
        using var seed = Open();
        var (customer, order) = (Id(SeCustomer.SpoMetadata), Id(SeOrder.SpoMetadata));
        var credit = Num(SeCustomer.SpoMetadata, "Credit");
        var local = Assert.Throws<SpoQueryNotSupportedException>(() => seed.Server.Query<SeCustomer>().OrderBy(c => c.Credit).ToList());
        Assert.Throws<SpoQueryNotSupportedException>(() => seed.Server.Query<SeCustomer>().OrderBy(c => c.Credit).Count());

        var list = await Assert.ThrowsAsync<SpoQueryNotSupportedException>(() =>
            seed.Server.ServerQueryAsync(true, new ServerQuery(customer, null, [new SpoRemoteSort { Path = [credit] }], null, 5, false, false), default));
        var scalar = await Assert.ThrowsAsync<SpoQueryNotSupportedException>(() =>
            seed.Server.ServerScalarAsync(true, new ServerQuery(customer, null, [new SpoRemoteSort { Path = [credit], Descending = true }], null, null, false, false), SpoRemoteTerminal.Count, null, default));
        var throughReference = await Assert.ThrowsAsync<SpoQueryNotSupportedException>(() =>
            seed.Server.ServerQueryAsync(false, new ServerQuery(order, null, [new SpoRemoteSort { Path = [Num(SeOrder.SpoMetadata, "Customer"), credit] }], null, null, false, false), default));

        Assert.All([list, scalar, throughReference], refused =>
        {
            Assert.Equal(local.Message, refused.Message);
            Assert.Equal((customer, credit), (refused.Entity, refused.Field));
        });
        // A column that compares sorts as before.
        Assert.NotNull(await seed.Server.ServerQueryAsync(true, new ServerQuery(customer, null, [new SpoRemoteSort { Path = [Num(SeCustomer.SpoMetadata, "Name")] }], null, 5, false, false), default));
    }

    // Card P1.F26.23: a related load under a server row budget binds the page size too; every keyed statement stays under the parameter limit
    // (SQL Server binds an offset and a row count: 2,500 owners failed at its limit of 2,100). The keys, the soft-delete condition and the paging
    // are counted as the renderer binds them.
    [Fact]
    public async Task AServerLoadUnderARowBudgetKeepsEveryStatementUnderTheParameterLimit()
    {
        const int limit = 20;
        var connection = "Data Source=spo-se-" + Guid.NewGuid().ToString("N") + ";Mode=Memory;Cache=Shared";
        var definition = new SpoModelBuilder().AddModule<SeModule>().Define();
        var statements = new List<SpoQuery>();
        var seeding = SpoDataLayers.Create(d => d.Default(definition, new SqliteProvider(), connection));
        using var disposeSeeding = seeding as IDisposable;
        var owners = new List<Guid>();
        using (var writer = seeding.CreateObjectSpace())
        {
            for (var i = 0; i < 60; i++)
            {
                var customer = writer.CreateObject<SeCustomer>();
                customer.Name = "c" + i;
                writer.CreateObject<SeOrder>().Customer = customer;
                owners.Add(customer.Id);
            }
            writer.CommitChanges();
        }
        var factory = SpoDataLayers.Create(d => d.Default(definition, CommitFaultProvider.Wrap(new SqliteProvider(), onQuery: statements.Add, maxParameters: limit), connection));
        using var disposeFactory = factory as IDisposable;
        using var server = (SpoObjectSpace)factory.CreateObjectSpace();

        var answer = await server.ServerLoadAsync(true,
            new SpoRemoteLoad { Entity = Id(SeCustomer.SpoMetadata), Association = "Orders", OwnerKeys = [.. owners.Select(o => SpoWireValue.From(o))] }, 100, default);

        Assert.Equal(60, answer.Rows.Count);
        var keyed = statements.Where(q => Keys(q.Where) > 0).ToList();
        Assert.True(keyed.Count >= 4);
        Assert.All(keyed, q => Assert.True(Bound(q.Where) + (q.Skip is null && q.Take is null ? 0 : 2) <= limit, $"{Bound(q.Where)} parameters and paging"));

        static int Keys(SpoPredicate? p) => p switch
        {
            SpoKeyInPredicate k => k.Keys.Count,
            SpoAndPredicate a => Keys(a.Left) + Keys(a.Right),
            _ => 0,
        };

        static int Bound(SpoPredicate? p) => p switch
        {
            null or SpoConstantPredicate or SpoNullCheckPredicate => 0,
            SpoKeyInPredicate k => k.Keys.Count * k.Columns.Count,
            SpoAndPredicate a => Bound(a.Left) + Bound(a.Right),
            SpoOrPredicate o => Bound(o.Left) + Bound(o.Right),
            SpoNotPredicate n => Bound(n.Operand),
            _ => 1,
        };
    }

    [Fact]
    public async Task AnUnknownEntityOrAssociationIsAWireErrorBeforeAnyRead()
    {
        using var seed = Open();
        await Assert.ThrowsAsync<SpoWireException>(() => seed.Server.ServerGetAsync(true, Guid.CreateVersion7(), SpoWireValue.From(seed.Visible), false, default));
        await Assert.ThrowsAsync<SpoWireException>(() => seed.Server.ServerQueryAsync(true, new ServerQuery(Id(SeOrder.SpoMetadata), null, [new SpoRemoteSort { Path = [99] }], null, null, false, false), default));
        await Assert.ThrowsAsync<SpoWireException>(() => seed.Server.ServerLoadAsync(true,
            new SpoRemoteLoad { Entity = Id(SeCustomer.SpoMetadata), Association = "Nope", OwnerKeys = [SpoWireValue.From(seed.Visible)] }, default));
    }
}
