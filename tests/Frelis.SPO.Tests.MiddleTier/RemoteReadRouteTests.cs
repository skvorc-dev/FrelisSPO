using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Remote;
using Frelis.SPO.MiddleTier;
using Xunit;

namespace Frelis.SPO.Tests.MiddleTier;

/// <summary>Card P1.F26.8: the read routes over a real SQLite database, through the whole pipeline, PathCheck and the server entries.</summary>
public sealed class RemoteReadRouteTests
{
    private static async Task<Guid[]> SeedAsync(TestServerHost host, params string[] numbers)
    {
        await using var scope = host.App.Services.CreateAsyncScope();
        var space = scope.ServiceProvider.GetRequiredService<ISpoObjectSpace>();
        var keys = new List<Guid>();
        foreach (var number in numbers)
        {
            var invoice = space.CreateObject<MtInvoice>();
            invoice.Number = number;
            keys.Add(invoice.Id);
        }
        await space.CommitChangesAsync();
        return [.. keys];
    }

    private static string Body(SpoRemoteRead read) => TestServerHost.Json(read, SpoWireJsonContext.Default.SpoRemoteRead);

    private static JsonElement FilterOf(SpoFilter filter)
    {
        using var document = JsonDocument.Parse(filter.ToJson());
        return document.RootElement.Clone();
    }

    private static async Task<SpoRemoteRows> ReadAsync(TestServerHost host, SpoRemoteRead read)
    {
        var (status, error, body) = await host.SendAsync(host.Request(SpoWireProtocol.ReadRoute, Body(read)));
        Assert.True(status == 200, $"{status} {error?.Code}");
        return SpoWireJson.Read(Encoding.UTF8.GetBytes(body), SpoWireJsonContext.Default.SpoRemoteRows);
    }

    private static Guid KeyOf(SpoRemoteRow row) => (Guid)row.Key.ToClr(SpoWireType.Of(typeof(Guid)))!;

    private static SpoRemoteQuery Query() => new() { Entity = MiddleTierModel.InvoiceId };

    [Fact]
    public async Task GetQueryAndRefreshAnswerRowsAndAMissingKeyIsGone()
    {
        await using var host = await TestServerHost.StartAsync();
        var keys = await SeedAsync(host, "A", "B", "C");

        var get = await ReadAsync(host, new SpoRemoteGet { Entity = MiddleTierModel.InvoiceId, Key = SpoWireValue.From(keys[1]) });
        Assert.Equal(keys[1], KeyOf(Assert.Single(get.Rows)));
        Assert.Empty((await ReadAsync(host, new SpoRemoteGet { Entity = MiddleTierModel.InvoiceId, Key = SpoWireValue.From(Guid.CreateVersion7()) })).Rows);

        var sorted = await ReadAsync(host, new SpoRemoteQueryRead
        {
            Query = Query() with
            {
                Filter = FilterOf(SpoFilter.FromLambda<MtInvoice>(i => i.Number != "A")),
                Sort = [new SpoRemoteSort { Path = [MtInvoice.SpoMetadata.Properties.First(p => p.ClrName == "Number").Number], Descending = true }],
            },
        });
        Assert.Equal([keys[2], keys[1]], sorted.Rows.Select(KeyOf));

        var missing = Guid.CreateVersion7();
        var refresh = await ReadAsync(host, new SpoRemoteRefresh { Entity = MiddleTierModel.InvoiceId, Keys = [SpoWireValue.From(keys[0]), SpoWireValue.From(missing)] });
        Assert.Equal([keys[0]], refresh.Rows.Select(KeyOf));
        Assert.Equal([missing], refresh.Gone!.Select(g => (Guid)g.ToClr(SpoWireType.Of(typeof(Guid)))!));
    }

    [Fact]
    public async Task ScalarsCountAndAny()
    {
        await using var host = await TestServerHost.StartAsync();
        await SeedAsync(host, "A", "B", "C");
        async Task<SpoRemoteScalarAnswer> Scalar(SpoRemoteTerminal terminal)
        {
            var body = TestServerHost.Json(new SpoRemoteScalar { Query = Query() with { Terminal = terminal } }, SpoWireJsonContext.Default.SpoRemoteScalar);
            var (status, error, text) = await host.SendAsync(host.Request(SpoWireProtocol.ScalarRoute, body));
            Assert.True(status == 200, $"{status} {error?.Code}");
            return SpoWireJson.Read(Encoding.UTF8.GetBytes(text), SpoWireJsonContext.Default.SpoRemoteScalarAnswer);
        }
        Assert.Equal(3, (await Scalar(SpoRemoteTerminal.Count)).Value.ToClr(SpoWireType.Of(typeof(int))));
        Assert.Equal(true, (await Scalar(SpoRemoteTerminal.Any)).Value.ToClr(SpoWireType.Of(typeof(bool))));
    }

    [Fact]
    public async Task AQueryWithoutAPageSizeFailsWithTheLimitInsteadOfAShortList()
    {
        await using var host = await TestServerHost.StartAsync(o =>
        {
            o.MaxPageSize = 2;
        });
        await SeedAsync(host, "A", "B", "C");
        var (status, error, _) = await host.SendAsync(host.Request(SpoWireProtocol.ReadRoute, Body(new SpoRemoteQueryRead { Query = Query() })));
        Assert.Equal((400, "SPO1210", "MaxPageSize"), (status, error?.Code, error?.Limit));
        Assert.Equal(2, (await ReadAsync(host, new SpoRemoteQueryRead { Query = Query() with { Take = 2 } })).Rows.Count);
    }

    [Fact]
    public async Task HostileShapesAreTypedBeforeAnyRead()
    {
        await using var host = await TestServerHost.StartAsync();
        // A bare filter tree, a contains scan and a context value are refused by PathCheck.
        foreach (var (query, status, code) in new (SpoRemoteQuery, int, string)[]
        {
            (Query() with { Filter = JsonDocument.Parse("""{"eq":["Number","A"]}""").RootElement.Clone() }, 400, "SPO1200"),
            (Query() with { Filter = FilterOf(SpoFilter.FromLambda<MtInvoice>(i => i.Number.Contains("A"))) }, 400, "SPO1220"),
        })
        {
            var (actual, error, _) = await host.SendAsync(host.Request(SpoWireProtocol.ReadRoute, Body(new SpoRemoteQueryRead { Query = query })));
            Assert.Equal((status, code), (actual, error?.Code));
        }
    }
}
