using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Core.Query;
using Frelis.SPO.MiddleTier;
using Frelis.SPO.MiddleTier.Client;
using Xunit;

namespace Frelis.SPO.Tests.MiddleTier.Client;

public sealed record MakeOrderArgs(string Name);

public sealed record MakeOrderResult(long Number, string Name);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(MakeOrderArgs))]
[JsonSerializable(typeof(MakeOrderResult))]
internal sealed partial class ClientActionJson : JsonSerializerContext;

/// <summary>Card P1.F26.11: <c>RunServerActionAsync</c> against a real server; the policy lets <c>alice</c> in and nobody else.</summary>
public sealed class ClientActionTests
{
    [Fact]
    public void CompanySelectionsAreReadOnlySnapshotsInRequestOrder()
    {
        var current = Guid.NewGuid();
        var second = Guid.NewGuid();
        var companyIds = new List<Guid> { current, second };
        var action = new SpoServerActionOptions { CompanyIds = companyIds };
        var space = new SpoMiddleTierObjectSpaceOptions { CompanyIds = companyIds };
        companyIds.Reverse();
        companyIds.Add(Guid.NewGuid());

        foreach (var snapshot in new[] { action.CompanyIds, space.CompanyIds })
        {
            Assert.Equal([current, second], snapshot);
            var view = Assert.IsAssignableFrom<IList<Guid>>(snapshot);
            Assert.Throws<NotSupportedException>(() => view[0] = second);
        }
    }

    private static async Task<(ClientHost Host, ScriptedHandler Handler, ServiceProvider Provider, SpoMiddleTierObjectSpaceFactory Factory)> StartAsync(string user = "alice")
    {
        var host = await ClientHost.StartAsync(
            o => o.MapAction<MakeOrderArgs, MakeOrderResult>("MakeOrder", async (context, args, ct) =>
            {
                var order = context.ObjectSpace.CreateObject<ClOrder>();
                order.Name = args.Name;
                await context.ObjectSpace.CommitChangesAsync(ct);
                return new MakeOrderResult(order.Number, order.Name);
            }, ClientActionJson.Default, "Alice"),
            s => s.AddAuthorization(a => a.AddPolicy("Alice", p => p.RequireClaim("sub", "alice"))));
        var handler = new ScriptedHandler(host.Server);
        var provider = ClientHost.Client(handler, o => o.AccessToken = (_, _) => ValueTask.FromResult<string?>(user));
        return (host, handler, provider, provider.GetRequiredService<SpoMiddleTierObjectSpaceFactory>());
    }

    private static async Task<int> CountOrdersAsync(SpoMiddleTierObjectSpaceFactory factory)
    {
        await using var space = await factory.CreateObjectSpaceAsync();
        return await space.Query<ClOrder>().CountAsync();
    }

    [Fact]
    public async Task AnActionRunsOnTheServerAndReturnsItsTypedResult()
    {
        var (host, _, provider, factory) = await StartAsync();
        await using var _h = host;
        await using var _p = provider;

        var result = await factory.RunServerActionAsync<MakeOrderArgs, MakeOrderResult>("MakeOrder", new("first"), ClientActionJson.Default);

        Assert.Equal(("first", 1L), (result.Name, result.Number));
        Assert.Equal(1, await CountOrdersAsync(factory));
    }

    [Fact]
    public async Task ALostAnswerIsRepeatedWithTheSameRequestIdAndAnsweredFromTheLogWithoutASecondWrite()
    {
        var (host, handler, provider, factory) = await StartAsync();
        await using var _h = host;
        await using var _p = provider;
        var lost = 0;
        handler.After = (route, response) => route == "MakeOrder" && Interlocked.Increment(ref lost) == 1 ? throw new HttpRequestException("answer lost") : response;

        var result = await factory.RunServerActionAsync<MakeOrderArgs, MakeOrderResult>("MakeOrder", new("once"), ClientActionJson.Default);

        Assert.Equal(2, handler.Count("MakeOrder"));
        Assert.Equal(1L, result.Number);
        Assert.Equal(1, await CountOrdersAsync(factory));
    }

    [Fact]
    public async Task ACallerRepeatsWithItsOwnRequestIdAndGetsTheStoredResult()
    {
        var (host, _, provider, factory) = await StartAsync();
        await using var _h = host;
        await using var _p = provider;
        var options = new SpoServerActionOptions { RequestId = Guid.CreateVersion7() };

        var first = await factory.RunServerActionAsync<MakeOrderArgs, MakeOrderResult>("MakeOrder", new("mine"), ClientActionJson.Default, options);
        var again = await factory.RunServerActionAsync<MakeOrderArgs, MakeOrderResult>("MakeOrder", new("mine"), ClientActionJson.Default, options);

        Assert.Equal(first, again);
        Assert.Equal(1, await CountOrdersAsync(factory));
    }

    [Fact]
    public async Task AnAnswerLostTwiceIsUnreachableAndTheServerKeepsOneResult()
    {
        var (host, handler, provider, factory) = await StartAsync();
        await using var _h = host;
        await using var _p = provider;
        var options = new SpoServerActionOptions { RequestId = Guid.CreateVersion7() };
        handler.After = (route, response) => route == "MakeOrder" ? throw new HttpRequestException("answer lost") : response;

        var error = await Assert.ThrowsAsync<SpoMiddleTierClientException>(() =>
            factory.RunServerActionAsync<MakeOrderArgs, MakeOrderResult>("MakeOrder", new("twice"), ClientActionJson.Default, options));
        handler.After = null;
        var settled = await factory.RunServerActionAsync<MakeOrderArgs, MakeOrderResult>("MakeOrder", new("twice"), ClientActionJson.Default, options);

        Assert.Equal(SpoMiddleTierClientException.Unreachable, error.Code);
        Assert.Equal(1L, settled.Number);
        Assert.Equal(1, await CountOrdersAsync(factory));
    }

    [Fact]
    public async Task ACleanSuccessWhoseBodyIsNotTheResultIsRepeatedAndAnsweredFromTheLog()
    {
        var (host, handler, provider, factory) = await StartAsync();
        await using var _h = host;
        await using var _p = provider;
        var mangled = 0;
        handler.After = (route, response) => route == "MakeOrder" && Interlocked.Increment(ref mangled) == 1
            ? new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent("<html>a proxy page</html>") }
            : response;

        var result = await factory.RunServerActionAsync<MakeOrderArgs, MakeOrderResult>("MakeOrder", new("proxy"), ClientActionJson.Default);

        Assert.Equal(2, handler.Count("MakeOrder"));
        Assert.Equal(("proxy", 1L), (result.Name, result.Number));
        Assert.Equal(1, await CountOrdersAsync(factory));
    }

    [Fact]
    public async Task AnUncertainServerCommitSpo1014IsRepeatedUnderTheSameRequestId()
    {
        var (host, handler, provider, factory) = await StartAsync();
        await using var _h = host;
        await using var _p = provider;
        var uncertain = 0;
        handler.After = (route, response) => route == "MakeOrder" && Interlocked.Increment(ref uncertain) == 1
            ? new HttpResponseMessage(System.Net.HttpStatusCode.InternalServerError) { Content = new StringContent("{\"code\":\"SPO1014\"}", System.Text.Encoding.UTF8, "application/json") }
            : response;

        var result = await factory.RunServerActionAsync<MakeOrderArgs, MakeOrderResult>("MakeOrder", new("uncertain"), ClientActionJson.Default);

        Assert.Equal(2, handler.Count("MakeOrder"));
        Assert.Equal(1L, result.Number);
        Assert.Equal(1, await CountOrdersAsync(factory));
    }

    [Fact]
    public async Task ALostAnswerIsNotRepeatedOnceTheCallersTokenIsCancelled()
    {
        var (host, handler, provider, factory) = await StartAsync();
        await using var _h = host;
        await using var _p = provider;
        using var cancel = new CancellationTokenSource();
        handler.After = (route, response) =>
        {
            if (route != "MakeOrder")
                return response;
            cancel.Cancel();
            throw new HttpRequestException("answer lost");
        };

        await Assert.ThrowsAnyAsync<Exception>(() =>
            factory.RunServerActionAsync<MakeOrderArgs, MakeOrderResult>("MakeOrder", new("cancelled"), ClientActionJson.Default, cancellationToken: cancel.Token));

        Assert.Equal(1, handler.Count("MakeOrder"));
    }

    [Fact]
    public async Task AnUnknownActionAndACallerOutsideThePolicyGetTheSameSecurityError()
    {
        var (host, _, provider, factory) = await StartAsync();
        await using var _h = host;
        await using var _p = provider;
        var (outsiderHost, _, outsiderProvider, outsider) = await StartAsync(user: "mallory");
        await using var _oh = outsiderHost;
        await using var _op = outsiderProvider;

        await Assert.ThrowsAsync<SpoAccessDeniedException>(() => factory.RunServerActionAsync<MakeOrderArgs, MakeOrderResult>("NoSuchAction", new("x"), ClientActionJson.Default));
        await Assert.ThrowsAsync<SpoAccessDeniedException>(() => outsider.RunServerActionAsync<MakeOrderArgs, MakeOrderResult>("MakeOrder", new("x"), ClientActionJson.Default));
        Assert.Equal(0, await CountOrdersAsync(outsider));
    }

    [Fact]
    public async Task AnInvalidNameOrRequestIdIsRefusedBeforeAnythingIsSent()
    {
        var (host, handler, provider, factory) = await StartAsync();
        await using var _h = host;
        await using var _p = provider;

        await Assert.ThrowsAsync<ArgumentException>(() => factory.RunServerActionAsync<MakeOrderArgs, MakeOrderResult>("1bad", new("x"), ClientActionJson.Default));
        await Assert.ThrowsAsync<ArgumentException>(() => factory.RunServerActionAsync<MakeOrderArgs, MakeOrderResult>("MakeOrder", new("x"), ClientActionJson.Default,
            new SpoServerActionOptions { RequestId = Guid.NewGuid() }));

        Assert.Empty(handler.Requests);
    }
}
