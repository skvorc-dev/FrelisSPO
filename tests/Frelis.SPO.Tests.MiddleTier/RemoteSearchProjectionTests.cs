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

/// <summary>Card P1.F26.18: member-path projections and the opt-in substring search, over the wire on a real SQLite database.</summary>
public sealed class RemoteSearchProjectionTests
{
    private static int Num(EntityMetadata metadata, string name) => metadata.Properties.First(p => p.ClrName == name).Number;

    private static readonly int InvoiceNumber = Num(MtInvoice.SpoMetadata, "Number");
    private static readonly int SaleName = Num(MtSale.SpoMetadata, "Name");
    private static readonly int LineSale = Num(MtSaleLine.SpoMetadata, "Sale");
    private static readonly int LineProduct = Num(MtSaleLine.SpoMetadata, "Product");
    private const SpoRemoteAccess WithSearch = SpoRemoteAccess.All | SpoRemoteAccess.Search;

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

    // One line per sale: "alpha", "beta" and "hidden"; the product of each is named after its sale.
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

    private static Task<(int Status, SpoWireError? Error, string Body)> SendAsync(TestServerHost host, SpoRemoteQuery query) =>
        host.SendAsync(host.Request(SpoWireProtocol.ReadRoute, TestServerHost.Json(new SpoRemoteQueryRead { Query = query }, SpoWireJsonContext.Default.SpoRemoteRead)));

    private static async Task<SpoRemoteRows> ReadAsync(TestServerHost host, SpoRemoteQuery query)
    {
        var (status, error, body) = await SendAsync(host, query);
        Assert.True(status == 200, $"{status} {error?.Code} {error?.Limit}");
        return SpoWireJson.Read(Encoding.UTF8.GetBytes(body), SpoWireJsonContext.Default.SpoRemoteRows);
    }

    private static SpoRemoteQuery Invoices(SpoFilter filter) => new() { Entity = MiddleTierModel.InvoiceId, Filter = FilterOf(filter) };

    private static async Task<string[]> NumbersAsync(TestServerHost host, SpoFilter filter) =>
        [.. (await ReadAsync(host, Invoices(filter))).Rows.Select(r => (string)r.Fields.First(f => f.Number == InvoiceNumber).Value.ToClr(SpoWireType.Of(typeof(string)))!).Order()];

    private static async Task<(int, string?, string?)> RefusedAsync(TestServerHost host, SpoRemoteQuery query)
    {
        var (status, error, _) = await SendAsync(host, query);
        return (status, error?.Code, error?.Limit);
    }

    private static string?[] Cells(SpoRemoteRows rows, int column, Type type) =>
        [.. rows.Values!.Select(v => (string?)v[column].ToClr(SpoWireType.Of(type) with { IsNullable = true }))];

    // ---- Projections ----

    [Fact]
    public async Task AProjectionOverAReferencePathAnswersTheValuesAndAHiddenTargetIsNull()
    {
        await using var host = await TestServerHost.StartAsync(layer: o => o.DataLayer.UseQueryFilter(new HideSales()));
        await SeedLinesAsync(host);
        var rows = await ReadAsync(host, new SpoRemoteQuery
        {
            Entity = MiddleTierModel.SaleLineId,
            Sort = [new SpoRemoteSort { Path = [LineProduct] }],
            Select = [[LineProduct], [LineSale, SaleName]],
        });

        Assert.Empty(rows.Rows);
        Assert.Equal<IEnumerable<string?>>(["p-alpha", "p-beta", "p-hidden"], Cells(rows, 0, typeof(string)));
        // The same as a local read of the same data, except that the sale the caller may not read is NULL.
        Assert.Equal<IEnumerable<string?>>(["alpha", "beta", null], Cells(rows, 1, typeof(string)));
        // An empty answer still carries an empty list of values, never none.
        var none = await ReadAsync(host, new SpoRemoteQuery
        {
            Entity = MiddleTierModel.SaleLineId,
            Filter = FilterOf(SpoFilter.FromLambda<MtSaleLine>(l => l.Product == "nothing")),
            Select = [[LineProduct]],
        });
        Assert.Empty(none.Values!);
    }

    [Fact]
    public async Task AProjectionOfAFieldTheCallerMayNotReadIsTheFieldAccessErrorAndAnUnexposedTargetIsRefused()
    {
        await using var host = await TestServerHost.StartAsync(layer: o => o.DataLayer.UseFieldAccess(new DenyRead(MtSale.SpoMetadata.ClrName, nameof(MtSale.Name))));
        await SeedLinesAsync(host);
        var denied = new SpoRemoteQuery { Entity = MiddleTierModel.SaleLineId, Select = [[LineProduct], [LineSale, SaleName]] };
        var (status, error, body) = await SendAsync(host, denied);
        Assert.Equal((403, "SPO1169", (Guid?)MiddleTierModel.SaleId, (int?)SaleName), (status, error?.Code, error?.Entity, error?.Field));
        Assert.DoesNotContain("alpha", body, StringComparison.Ordinal);
        Assert.DoesNotContain("values", body, StringComparison.OrdinalIgnoreCase);
        // The class's own fields still project.
        Assert.Equal(3, (await ReadAsync(host, denied with { Select = [[LineProduct]] })).Values!.Count);

        await using var narrow = await TestServerHost.StartAsync(o => o.Expose<MtSaleLine>(), definition: MiddleTierModel.Definition());
        Assert.Equal((403, "SPO1215", null), await RefusedAsync(narrow, denied));
        // Malformed: an empty list, an unknown field, a path through a plain field.
        await using var open = await TestServerHost.StartAsync();
        foreach (var select in new[] { new List<IReadOnlyList<int>>(), [[9999]], [[LineProduct, SaleName]] })
            Assert.Equal(400, (await RefusedAsync(open, denied with { Select = select })).Item1);
    }

    [Fact]
    public async Task AnUnpagedProjectionIsBoundedLikeRowsAndFailsInsteadOfBeingShort()
    {
        await using var host = await TestServerHost.StartAsync(o => o.MaxPageSize = 2);
        await SeedInvoicesAsync(host, "A", "B", "C");
        var all = new SpoRemoteQuery { Entity = MiddleTierModel.InvoiceId, Select = [[InvoiceNumber]] };
        Assert.Equal((400, "SPO1210", "MaxPageSize"), await RefusedAsync(host, all));
        Assert.Equal(2, (await ReadAsync(host, all with { Take = 2 })).Values!.Count);
        // The look-ahead row of the client (page size + 1) is the most it may ask for.
        Assert.Equal(3, (await ReadAsync(host, all with { Take = 3 })).Values!.Count);
        Assert.Equal((400, "SPO1210", "MaxPageSize"), await RefusedAsync(host, all with { Take = 4 }));
        // Select in a scalar request makes no sense.
        var body = TestServerHost.Json(new SpoRemoteScalar { Query = all with { Terminal = SpoRemoteTerminal.Count } }, SpoWireJsonContext.Default.SpoRemoteScalar);
        Assert.Equal(400, (await host.SendAsync(host.Request(SpoWireProtocol.ScalarRoute, body))).Status);
    }

    // ---- Search ----

    [Fact]
    public async Task ContainsWithoutTheSearchFlagIsRefusedAndWithItATermOfTheMinimumLengthWorks()
    {
        await using var host = await TestServerHost.StartAsync(o => o.Expose<MtInvoice>(WithSearch));
        await using var plain = await TestServerHost.StartAsync();
        await SeedInvoicesAsync(host, "INV-100", "INV-200", "XYZ");
        await SeedInvoicesAsync(plain, "INV-100");

        var contains = SpoFilter.FromLambda<MtInvoice>(i => i.Number.Contains("INV"));
        Assert.Equal((400, "SPO1220", null), await RefusedAsync(plain, Invoices(contains)));
        Assert.Equal((400, "SPO1220", null), await RefusedAsync(plain, Invoices(SpoFilter.FromLambda<MtInvoice>(i => i.Number.EndsWith("100")))));
        // StartsWith needs no flag.
        Assert.Single(await NumbersAsync(plain, SpoFilter.FromLambda<MtInvoice>(i => i.Number.StartsWith("INV"))));

        Assert.Equal(["INV-100", "INV-200"], await NumbersAsync(host, contains));
        Assert.Equal(["INV-100"], await NumbersAsync(host, SpoFilter.FromLambda<MtInvoice>(i => i.Number.EndsWith("100"))));
        Assert.Equal((400, "SPO1220", null), await RefusedAsync(host, Invoices(SpoFilter.FromLambda<MtInvoice>(i => i.Number.Contains("IN")))));
        Assert.Equal(["INV-100", "INV-200"], await NumbersAsync(host, SpoFilter.FromLambda<MtInvoice>(i => i.Number.Contains("INV"))));
    }

    [Fact]
    public async Task SearchTermsWithLikeAndSqlCharactersMatchLiterally()
    {
        await using var host = await TestServerHost.StartAsync(o => o.Expose<MtInvoice>(WithSearch));
        await SeedInvoicesAsync(host, "x%y!", "xay!", "x_y!", "xzy!", "x[1]y", "it's--;", "plain");

        Assert.Equal(["x%y!"], await NumbersAsync(host, SpoFilter.FromLambda<MtInvoice>(i => i.Number.Contains("%y!"))));
        Assert.Equal(["x_y!"], await NumbersAsync(host, SpoFilter.FromLambda<MtInvoice>(i => i.Number.Contains("_y!"))));
        Assert.Equal(["x[1]y"], await NumbersAsync(host, SpoFilter.FromLambda<MtInvoice>(i => i.Number.Contains("[1]"))));
        Assert.Equal(["it's--;"], await NumbersAsync(host, SpoFilter.FromLambda<MtInvoice>(i => i.Number.Contains("'s-"))));
        Assert.Equal(["it's--;"], await NumbersAsync(host, SpoFilter.FromLambda<MtInvoice>(i => i.Number.EndsWith("--;"))));
        // A tautology and a statement end are only text.
        Assert.Empty(await NumbersAsync(host, SpoFilter.FromLambda<MtInvoice>(i => i.Number.Contains("' OR 1=1 --"))));
        Assert.Empty(await NumbersAsync(host, SpoFilter.FromLambda<MtInvoice>(i => i.Number.Contains("%'; DROP TABLE x; --"))));
        Assert.Equal(7, (await ReadAsync(host, new SpoRemoteQuery { Entity = MiddleTierModel.InvoiceId, Take = 100 })).Rows.Count);
    }

    [Fact]
    public async Task SearchIsCheckedOnTheEntityThatDeclaresTheFieldAlsoThroughAReferenceAndACollection()
    {
        // Lines carry the flag, sales do not: a search in the line's own field works, one through the reference to the sale does not.
        await using var linesOnly = await TestServerHost.StartAsync(o => o.Expose<MtSaleLine>(WithSearch));
        await SeedLinesAsync(linesOnly);
        Assert.Single((await ReadAsync(linesOnly, new SpoRemoteQuery { Entity = MiddleTierModel.SaleLineId, Filter = FilterOf(SpoFilter.FromLambda<MtSaleLine>(l => l.Product.Contains("alp"))) })).Rows);
        Assert.Equal((400, "SPO1220", null), await RefusedAsync(linesOnly,
            new SpoRemoteQuery { Entity = MiddleTierModel.SaleLineId, Filter = FilterOf(SpoFilter.FromLambda<MtSaleLine>(l => l.Sale!.Name.Contains("alp"))) }));
        // Sales carry the flag, lines do not: the sale's own field works, a search in the lines under an Any does not.
        await using var salesOnly = await TestServerHost.StartAsync(o => o.Expose<MtSale>(WithSearch));
        await SeedLinesAsync(salesOnly);
        Assert.Single((await ReadAsync(salesOnly, new SpoRemoteQuery { Entity = MiddleTierModel.SaleId, Filter = FilterOf(SpoFilter.FromLambda<MtSale>(s => s.Name.Contains("alp"))) })).Rows);
        Assert.Equal((400, "SPO1220", null), await RefusedAsync(salesOnly,
            new SpoRemoteQuery { Entity = MiddleTierModel.SaleId, Filter = FilterOf(SpoFilter.FromLambda<MtSale>(s => s.Lines.Any(l => l.Product.Contains("alp")))) }));
        // Both flagged: through the reference and through the collection.
        await using var both = await TestServerHost.StartAsync(o => o.Expose<MtSale>(WithSearch).Expose<MtSaleLine>(WithSearch));
        await SeedLinesAsync(both);
        Assert.Single((await ReadAsync(both, new SpoRemoteQuery { Entity = MiddleTierModel.SaleLineId, Filter = FilterOf(SpoFilter.FromLambda<MtSaleLine>(l => l.Sale!.Name.Contains("alp"))) })).Rows);
        Assert.Single((await ReadAsync(both, new SpoRemoteQuery { Entity = MiddleTierModel.SaleId, Filter = FilterOf(SpoFilter.FromLambda<MtSale>(s => s.Lines.Any(l => l.Product.Contains("alp")))) })).Rows);
    }

    [Fact]
    public async Task AFilterMayHoldAtMostMaxSearchClausesAndTheOptionsAreValidated()
    {
        await using var host = await TestServerHost.StartAsync(o => { o.Expose<MtInvoice>(WithSearch); o.MaxSearchClauses = 2; });
        await SeedInvoicesAsync(host, "INV-100", "INV-200");
        Assert.Equal(2, (await NumbersAsync(host, SpoFilter.FromLambda<MtInvoice>(i => i.Number.Contains("100") || i.Number.Contains("200")))).Length);
        Assert.Equal((400, "SPO1210", "MaxSearchClauses"), await RefusedAsync(host,
            Invoices(SpoFilter.FromLambda<MtInvoice>(i => i.Number.Contains("100") || i.Number.Contains("200") || i.Number.EndsWith("300")))));

        var options = new SpoMiddleTierOptions();
        Assert.Equal((3, 4), (options.MinSearchTermLength, options.MaxSearchClauses));
        Assert.Throws<ArgumentOutOfRangeException>(() => options.Expose<MtInvoice>(SpoRemoteAccess.Search));
        Assert.Throws<ArgumentOutOfRangeException>(() => options.MinSearchTermLength = 0);
        Assert.Throws<ArgumentOutOfRangeException>(() => options.MaxSearchClauses = 0);
        Assert.Equal(SpoRemoteAccess.None, SpoRemoteAccess.All & SpoRemoteAccess.Search);
    }
}
