using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Remote;
using Frelis.SPO.MiddleTier;
using Xunit;

namespace Frelis.SPO.Tests.MiddleTier;

/// <summary>
/// Card P1.F26.17: keyset pages with signed, dated cursors, sorts and filters through reference paths, and the field-access error, over the wire
/// through the whole pipeline on a real SQLite database.
/// </summary>
public sealed class RemoteKeysetReadTests
{
    private static int Num(EntityMetadata metadata, string name) => metadata.Properties.First(p => p.ClrName == name).Number;

    private static readonly int InvoiceNumber = Num(MtInvoice.SpoMetadata, "Number");
    private static readonly int SaleName = Num(MtSale.SpoMetadata, "Name");
    private static readonly int LineSale = Num(MtSaleLine.SpoMetadata, "Sale");
    private static readonly int LineProduct = Num(MtSaleLine.SpoMetadata, "Product");

    private sealed class Clock(DateTimeOffset start) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = start;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    // A sale named "hidden" is not readable for a request's user; the seeding scope has no user and sees everything.
    private sealed class HideSales : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) =>
            operation == SpoOperation.Read && context.UserId is not null && type.ClrName == MtSale.SpoMetadata.ClrName ? SpoFilter.FromLambda<MtSale>(s => s.Name != "hidden") : null;
    }

    private sealed class DenyRead(string entity, string field) : ISpoFieldAccess
    {
        public SpoFieldGrant Grant(EntityMetadata type, PropertyMetadata property, SpoOperation operation, ISpoExecutionContext context) =>
            operation == SpoOperation.Read && context.UserId is not null && type.ClrName == entity && property.ClrName == field ? SpoFieldGrant.Denied : SpoFieldGrant.Granted;
    }

    private static async Task SeedInvoicesAsync(TestServerHost host, params string[] numbers)
    {
        await using var scope = host.App.Services.CreateAsyncScope();
        var space = scope.ServiceProvider.GetRequiredService<ISpoObjectSpace>();
        foreach (var number in numbers)
            space.CreateObject<MtInvoice>().Number = number;
        await space.CommitChangesAsync();
    }

    // Lines of three sales: "alpha", "beta" and "hidden", one line each, product named after the sale.
    private static async Task SeedLinesAsync(TestServerHost host)
    {
        await using var scope = host.App.Services.CreateAsyncScope();
        var space = scope.ServiceProvider.GetRequiredService<ISpoObjectSpace>();
        foreach (var name in new[] { "alpha", "beta", "hidden" })
        {
            var sale = space.CreateObject<MtSale>();
            sale.Name = name;
            var line = space.CreateObject<MtSaleLine>();
            line.Product = "p-" + name;
            line.Sale = sale;
        }
        await space.CommitChangesAsync();
    }

    private static JsonElement FilterOf(SpoFilter filter)
    {
        using var document = JsonDocument.Parse(filter.ToJson());
        return document.RootElement.Clone();
    }

    private static Task<(int Status, SpoWireError? Error, string Body)> SendAsync(TestServerHost host, SpoRemoteQuery query, string user = "u1") =>
        host.SendAsync(host.Request(SpoWireProtocol.ReadRoute, TestServerHost.Json(new SpoRemoteQueryRead { Query = query }, SpoWireJsonContext.Default.SpoRemoteRead), user));

    private static async Task<SpoRemoteRows> ReadAsync(TestServerHost host, SpoRemoteQuery query, string user = "u1")
    {
        var (status, error, body) = await SendAsync(host, query, user);
        Assert.True(status == 200, $"{status} {error?.Code}");
        return SpoWireJson.Read(Encoding.UTF8.GetBytes(body), SpoWireJsonContext.Default.SpoRemoteRows);
    }

    private static string Text(SpoRemoteRow row, int field) => (string)row.Fields.First(f => f.Number == field).Value.ToClr(SpoWireType.Of(typeof(string)))!;

    private static SpoRemoteQuery Invoices(string? after = null, int size = 1, bool descending = false) => new()
    {
        Entity = MiddleTierModel.InvoiceId,
        Sort = [new SpoRemoteSort { Path = [InvoiceNumber], Descending = descending }],
        Keyset = true,
        Take = size,
        After = after,
    };

    private static SpoRemoteQuery Lines(params SpoRemoteSort[] sort) => new() { Entity = MiddleTierModel.SaleLineId, Sort = sort };

    [Fact]
    public async Task KeysetPagingOverThreePagesReturnsEveryRowOnceInOrderAndAnyServerInstanceAcceptsTheCursor()
    {
        await using var host = await TestServerHost.StartAsync();
        await using var other = await TestServerHost.StartAsync();
        await SeedInvoicesAsync(host, "A", "B", "C");
        await SeedInvoicesAsync(other, "A", "B", "C");

        var seen = new List<string>();
        string? cursor = null;
        for (var page = 0; page < 3; page++)
        {
            var answer = await ReadAsync(host, Invoices(cursor, descending: true));
            seen.AddRange(answer.Rows.Select(r => Text(r, InvoiceNumber)));
            cursor = answer.Continuation;
            Assert.Equal(page < 2, cursor is not null);
        }
        Assert.Equal(["C", "B", "A"], seen);

        // Another server instance with the same keys and model accepts the cursor (the rows are its own, so only the acceptance is compared).
        var first = (await ReadAsync(host, Invoices(descending: true))).Continuation;
        var (status, error, _) = await SendAsync(other, Invoices(first, descending: true));
        Assert.True(status == 200, $"{status} {error?.Code}");
    }

    [Fact]
    public async Task ATamperedTruncatedOrForeignCursorIsATypedErrorAndAnotherUsersCursorIsAnotherQuery()
    {
        await using var host = await TestServerHost.StartAsync();
        await SeedInvoicesAsync(host, "A", "B", "C");
        var cursor = (await ReadAsync(host, Invoices())).Continuation!;

        async Task<(int, string?)> Refused(string after, string user = "u1", bool descending = false)
        {
            var (status, error, _) = await SendAsync(host, Invoices(after, descending: descending), user);
            return (status, error?.Code);
        }

        Assert.Equal((400, "SPO1282"), await Refused(cursor[..20] + (cursor[20] == 'A' ? 'B' : 'A') + cursor[21..]));
        Assert.Equal((400, "SPO1282"), await Refused(cursor[..^4]));
        Assert.Equal((400, "SPO1284"), await Refused(cursor, descending: true));
        // The user id is in the fingerprint: user B cannot use the cursor of user A.
        Assert.Equal((400, "SPO1284"), await Refused(cursor, user: "u2"));
        // Not the cursor's alphabet, past the cap: refused by the pipeline before anything is decoded.
        Assert.Equal((400, "SPO1200"), await Refused("'; DROP TABLE x; --"));
        Assert.Equal((400, "SPO1200"), await Refused(cursor + "=="));
        var (status, error, _) = await SendAsync(host, Invoices(new string('A', 1025)));
        Assert.Equal((400, "SPO1210", "MaxCursorChars"), (status, error?.Code, error?.Limit));
        // Still good for the right user and query.
        Assert.Single((await ReadAsync(host, Invoices(cursor))).Rows);
    }

    [Fact]
    public async Task ACursorExpiresAfterCursorLifetimeOnTheServersClock()
    {
        var clock = new Clock(new DateTimeOffset(2026, 11, 24, 12, 0, 0, TimeSpan.Zero));
        await using var host = await TestServerHost.StartAsync(o => o.CursorLifetime = TimeSpan.FromMinutes(10), services: s => s.AddSingleton<TimeProvider>(clock));
        await SeedInvoicesAsync(host, "A", "B");
        var cursor = (await ReadAsync(host, Invoices())).Continuation!;

        clock.Now += TimeSpan.FromMinutes(10);
        Assert.Single((await ReadAsync(host, Invoices(cursor))).Rows);
        clock.Now += TimeSpan.FromSeconds(1);
        var (status, error, _) = await SendAsync(host, Invoices(cursor));
        Assert.Equal((400, "SPO1283"), (status, error?.Code));
    }

    [Fact]
    public async Task APageSizePastMaxPageSizeIsTheLimitError()
    {
        await using var host = await TestServerHost.StartAsync(o => o.MaxPageSize = 2);
        await SeedInvoicesAsync(host, "A", "B", "C");
        Assert.Equal(2, (await ReadAsync(host, Invoices(size: 2))).Rows.Count);
        var (status, error, _) = await SendAsync(host, Invoices(size: 3));
        Assert.Equal((400, "SPO1210", "MaxPageSize"), (status, error?.Code, error?.Limit));
    }

    [Fact]
    public async Task SortAndFilterThroughAReferenceAnswerLikeALocalQueryAndAHiddenTargetIsMissing()
    {
        await using var host = await TestServerHost.StartAsync(layer: o => o.DataLayer.UseQueryFilter(new HideSales()));
        await SeedLinesAsync(host);
        var byName = new SpoRemoteSort { Path = [LineSale, SaleName] };

        // The hidden sale reads as no sale: NULL first ascending, last descending.
        var up = await ReadAsync(host, Lines(byName));
        Assert.Equal(["p-hidden", "p-alpha", "p-beta"], up.Rows.Select(r => Text(r, LineProduct)));
        var down = await ReadAsync(host, Lines(byName with { Descending = true }));
        Assert.Equal(["p-beta", "p-alpha", "p-hidden"], down.Rows.Select(r => Text(r, LineProduct)));

        var alpha = await ReadAsync(host, Lines() with { Filter = FilterOf(SpoFilter.FromLambda<MtSaleLine>(l => l.Sale!.Name == "alpha")) });
        Assert.Equal("p-alpha", Text(Assert.Single(alpha.Rows), LineProduct));
        var hidden = await ReadAsync(host, Lines() with { Filter = FilterOf(SpoFilter.FromLambda<MtSaleLine>(l => l.Sale!.Name == "hidden")) });
        Assert.Empty(hidden.Rows);

        // A keyset page sorted through the reference.
        var first = await ReadAsync(host, Lines(byName) with { Keyset = true, Take = 2 });
        var second = await ReadAsync(host, Lines(byName) with { Keyset = true, Take = 2, After = first.Continuation });
        Assert.Equal(["p-hidden", "p-alpha", "p-beta"], first.Rows.Concat(second.Rows).Select(r => Text(r, LineProduct)));
        Assert.Null(second.Continuation);
    }

    [Fact]
    public async Task AFilterSortOrCursorKeyOnAFieldTheCallerMayNotReadIsTheFieldAccessErrorWithoutRowsOrNames()
    {
        await using var host = await TestServerHost.StartAsync(layer: o =>
        {
            o.DataLayer.UseFieldAccess(new DenyRead(MtInvoice.SpoMetadata.ClrName, nameof(MtInvoice.Number)));
            o.DataLayer.UseFieldAccess(new DenyRead(MtSale.SpoMetadata.ClrName, nameof(MtSale.Name)));
        });
        await SeedInvoicesAsync(host, "A", "B");
        await SeedLinesAsync(host);

        var number = new SpoRemoteSort { Path = [InvoiceNumber] };
        var saleName = new SpoRemoteSort { Path = [LineSale, SaleName] };
        foreach (var (query, entity, field) in new (SpoRemoteQuery, Guid, int)[]
        {
            (new() { Entity = MiddleTierModel.InvoiceId, Sort = [number] }, MiddleTierModel.InvoiceId, InvoiceNumber),
            (new() { Entity = MiddleTierModel.InvoiceId, Filter = FilterOf(SpoFilter.FromLambda<MtInvoice>(i => i.Number == "A")) }, MiddleTierModel.InvoiceId, InvoiceNumber),
            (Invoices(), MiddleTierModel.InvoiceId, InvoiceNumber),
            // Through a reference it is the target's field that counts, named by the target's entity id.
            (Lines(saleName), MiddleTierModel.SaleId, SaleName),
            (Lines() with { Filter = FilterOf(SpoFilter.FromLambda<MtSaleLine>(l => l.Sale!.Name == "alpha")) }, MiddleTierModel.SaleId, SaleName),
        })
        {
            var (status, error, body) = await SendAsync(host, query);
            Assert.True((403, "SPO1169", (Guid?)entity, (int?)field) == (status, error?.Code, error?.Entity, error?.Field), $"{query.Sort?.Count} {query.Filter is not null} {query.Keyset} -> {status} {error?.Code} {body}");
            Assert.DoesNotContain("alpha", body, StringComparison.Ordinal);
            Assert.DoesNotContain("Number", body, StringComparison.Ordinal);
            Assert.DoesNotContain("rows", body, StringComparison.OrdinalIgnoreCase);
        }
        // Another cursor decode never happens for a denied key: even a garbage cursor answers the field-access error first.
        var denied = await SendAsync(host, Invoices(new string('A', 100)));
        Assert.Equal("SPO1169", denied.Error?.Code);
    }

    [Fact]
    public async Task APathThroughAnUnexposedClassIsTheNotExposedErrorAndBadPathsAreMalformed()
    {
        await using var host = await TestServerHost.StartAsync(o => o.Expose<MtSaleLine>(), definition: MiddleTierModel.Definition());
        var byName = new SpoRemoteSort { Path = [LineSale, SaleName] };
        var (status, error, _) = await SendAsync(host, Lines(byName));
        Assert.Equal((403, "SPO1215"), (status, error?.Code));
        (status, error, _) = await SendAsync(host, Lines() with { Filter = FilterOf(SpoFilter.FromLambda<MtSaleLine>(l => l.Sale!.Name == "x")) });
        Assert.Equal((403, "SPO1215"), (status, error?.Code));

        await using var open = await TestServerHost.StartAsync();
        // A field number the class has not, a path that continues past a plain field, and a path of four references.
        foreach (var path in new[] { new[] { LineSale, 9999 }, [LineProduct, SaleName], [LineSale, LineSale, LineSale, LineSale, SaleName] })
        {
            (status, error, _) = await SendAsync(open, Lines(new SpoRemoteSort { Path = path }));
            Assert.True(status is 400 && error?.Code is "SPO1200" or "SPO1221", $"{status} {error?.Code}");
        }
    }
}
