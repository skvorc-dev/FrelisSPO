using Frelis.SPO.Core.Remote;
using Frelis.SPO.MiddleTier;
using Xunit;

namespace Frelis.SPO.Tests.MiddleTier;

/// <summary>Card P1.F26.45: where in the pipeline the context items function runs.</summary>
public sealed class ContextItemsPipelineTests
{
    private static readonly Guid Company = Guid.Parse("01a9b6c0-0000-7000-8000-0000000000a1");

    [Fact]
    public async Task TheFunctionRunsOnlyForARequestThatPassedEveryCheckAndNotForAnOutcomeWithoutACompany()
    {
        var calls = new List<int>();
        var refuse = true;
        await using var host = await TestServerHost.StartAsync(o =>
        {
            o.Expose<MtLedger>().Expose<MtCountry>(SpoRemoteAccess.Read);
            o.UseRequestAuthenticator((_, _, _) => ValueTask.FromResult(!refuse));
            o.UseContextItems((request, _) =>
            {
                calls.Add(request.CompanyIds.Count);
                request.SetSharedItem("app.companies", request.CompanyIds.Count);
                return ValueTask.CompletedTask;
            });
        }, definition: MiddleTierModel.CompanyDefinition());
        HttpRequestMessage Allowed(HttpRequestMessage request)
        {
            request.Headers.Add("Test-Company", Company.ToString());
            return request;
        }
        var outcome = TestServerHost.Json(new SpoRemoteOutcomeRequest { RequestId = Guid.CreateVersion7() }, SpoWireJsonContext.Default.SpoRemoteOutcomeRequest);

        // Refused by the authenticator, by a company the identity may not use and by a body the route does not know: the function never runs.
        Assert.Equal(403, (await host.SendAsync(Allowed(host.Request(SpoWireProtocol.SessionRoute, companies: Company.ToString())))).Status);
        refuse = false;
        Assert.Equal(403, (await host.SendAsync(host.Request(SpoWireProtocol.SessionRoute, companies: Company.ToString()))).Status);
        Assert.Equal(400, (await host.SendAsync(Allowed(host.Request(SpoWireProtocol.SessionRoute, """{"items":[]}""", companies: Company.ToString())))).Status);
        Assert.Equal(401, (await host.SendAsync(host.Request(SpoWireProtocol.SessionRoute, user: null))).Status);
        // The way to settle a lost commit without a company does not depend on the function.
        Assert.Equal(200, (await host.SendAsync(Allowed(host.Request(SpoWireProtocol.OutcomeRoute, outcome)))).Status);
        Assert.Empty(calls);

        var session = await host.SendAsync(Allowed(host.Request(SpoWireProtocol.SessionRoute, companies: Company.ToString())));
        Assert.Equal(200, session.Status);
        Assert.Contains("""{"key":"app.companies","kind":"int32","set":false,"values":[1]}""", session.Body, StringComparison.Ordinal);
        Assert.Equal(200, (await host.SendAsync(Allowed(host.Request(SpoWireProtocol.OutcomeRoute, outcome, companies: Company.ToString())))).Status);
        Assert.Equal([1, 1], calls);
    }
}
