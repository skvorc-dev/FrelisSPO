using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Remote;
using Frelis.SPO.MiddleTier;
using Frelis.SPO.MiddleTier.Pipeline;
using Xunit;

namespace Frelis.SPO.Tests.MiddleTier;

/// <summary>Card P1.F26.26: the outcome route in company mode, companies in the replay hash, and the discarded-edits warning of an action.</summary>
public sealed class RemoteRequestLogHardeningTests
{
    private static readonly Guid CompanyA = Guid.Parse("01a9b6c0-0000-7000-8000-0000000000a1");
    private static readonly Guid CompanyB = Guid.Parse("01a9b6c0-0000-7000-8000-0000000000b1");

    private static Task<TestServerHost> StartCompanyAsync() =>
        TestServerHost.StartAsync(o => o.Expose<MtLedger>().Expose<MtLedgerEntry>().Expose<MtCountry>(SpoRemoteAccess.Read),
            definition: MiddleTierModel.CompanyDefinition());

    private static HttpRequestMessage Allowed(HttpRequestMessage request)
    {
        request.Headers.Add("Test-Company", CompanyA.ToString());
        request.Headers.Add("Test-Company", CompanyB.ToString());
        return request;
    }

    private static SpoChangeSet Ledger() => new()
    {
        RequestId = Guid.CreateVersion7(),
        Entries = [new SpoChangeInsert { Entity = MiddleTierModel.LedgerId, Key = SpoWireValue.From(Guid.CreateVersion7()), Fields = [new SpoWireField(1, SpoWireValue.From("one"))] }],
    };

    private static HttpRequestMessage Commit(TestServerHost host, SpoChangeSet set, Guid company) =>
        Allowed(host.Request(SpoWireProtocol.CommitRoute, TestServerHost.Json(set, SpoWireJsonContext.Default.SpoChangeSet), companies: company.ToString()));

    private static HttpRequestMessage Outcome(TestServerHost host, Guid id, string? companies) =>
        Allowed(host.Request(SpoWireProtocol.OutcomeRoute, TestServerHost.Json(new SpoRemoteOutcomeRequest { RequestId = id }, SpoWireJsonContext.Default.SpoRemoteOutcomeRequest),
            companies: companies));

    [Fact]
    public async Task ACommitOutcomeIdOnlyFindsTheCurrentTenantsRequest()
    {
        await using var host = await TestServerHost.StartAsync(options => options.Expose<MtOrder>(),
            definition: MiddleTierModel.TenantDefinition());
        var tenant = Guid.CreateVersion7().ToString("D");
        var otherTenant = Guid.CreateVersion7().ToString("D");
        var changes = CommitWire.Insert("tenant order");
        var saved = await host.SendAsync(host.Request(SpoWireProtocol.CommitRoute, CommitWire.Body(changes), tenant: tenant));
        Assert.Equal(200, saved.Status);

        async Task<SpoRemoteOutcome> ReadOutcomeAsync(Guid id, string scope)
        {
            var body = TestServerHost.Json(new SpoRemoteOutcomeRequest { RequestId = id },
                SpoWireJsonContext.Default.SpoRemoteOutcomeRequest);
            var (status, _, text) = await host.SendAsync(host.Request(SpoWireProtocol.OutcomeRoute, body, tenant: scope));
            Assert.Equal(200, status);
            return SpoWireJson.Read(Encoding.UTF8.GetBytes(text), SpoWireJsonContext.Default.SpoRemoteOutcome);
        }

        var own = await ReadOutcomeAsync(changes.RequestId, tenant);
        Assert.Equal(SpoRemoteOutcomeStatus.Committed, own.Status);
        var foreign = await ReadOutcomeAsync(changes.RequestId, otherTenant);
        Assert.Equal(SpoRemoteOutcomeStatus.Voided, foreign.Status);
        Assert.Null(foreign.Created);
        Assert.Null(foreign.Entries);
    }

    [Fact]
    public async Task OutcomeInCompanyModeNeedsNoCompanyHeader()
    {
        await using var host = await StartCompanyAsync();
        var unknown = Guid.CreateVersion7();

        var (status, error, body) = await host.SendAsync(Outcome(host, unknown, null));

        Assert.True(status == 200, $"{status} {error?.Code}");
        Assert.Equal(SpoRemoteOutcomeStatus.Voided, SpoWireJson.Read(Encoding.UTF8.GetBytes(body), SpoWireJsonContext.Default.SpoRemoteOutcome).Status);
    }

    [Fact]
    public async Task OutcomeOfACommittedRequestWithoutCompaniesAnswersCommittedWithNoRows()
    {
        await using var host = await StartCompanyAsync();
        var set = Ledger();
        Assert.Equal(200, (await host.SendAsync(Commit(host, set, CompanyA))).Status);

        var (status, _, body) = await host.SendAsync(Outcome(host, set.RequestId, null));

        Assert.Equal(200, status);
        var outcome = SpoWireJson.Read(Encoding.UTF8.GetBytes(body), SpoWireJsonContext.Default.SpoRemoteOutcome);
        Assert.Equal(SpoRemoteOutcomeStatus.Committed, outcome.Status);
        // Status only (card P1.F26.36): no answer per entry, no created rows.
        Assert.Null(outcome.Entries);
        Assert.Null(outcome.Created);
    }

    [Fact]
    public async Task ARepeatedCommitUnderOtherCompaniesIsRequestReusedNotTheStoredAnswer()
    {
        await using var host = await StartCompanyAsync();
        var set = Ledger();
        Assert.Equal(200, (await host.SendAsync(Commit(host, set, CompanyA))).Status);

        Assert.Equal(200, (await host.SendAsync(Commit(host, set, CompanyA))).Status);
        var (status, error, _) = await host.SendAsync(Commit(host, set, CompanyB));

        Assert.Equal((409, RemoteErrorCodes.RequestReused), (status, error?.Code));
    }

    [Fact]
    public void TheReplayHashCoversTheBodyAndTheOrderedCompanyList()
    {
        byte[] body = [1, 2, 3];
        var same = RemotePipeline.ReplayHash(body, [CompanyA]);

        Assert.Equal(same, RemotePipeline.ReplayHash(body, [CompanyA]));
        Assert.NotEqual(same, RemotePipeline.ReplayHash(body, [CompanyB]));
        Assert.NotEqual(same, RemotePipeline.ReplayHash(body, [CompanyA, CompanyB]));
        Assert.NotEqual(RemotePipeline.ReplayHash(body, [CompanyA, CompanyB]), RemotePipeline.ReplayHash(body, [CompanyB, CompanyA]));
        Assert.NotEqual(same, RemotePipeline.ReplayHash([1, 2, 4], [CompanyA]));
    }

    [Fact]
    public async Task AnActionLeavingEditsPendingLogsTheDiscardedEditsWarning()
    {
        await using var host = await TestServerHost.StartAsync(o =>
        {
            o.MapAction<CreateArgs, CreateResult>("LeavePending", (context, args, _) =>
            {
                context.ObjectSpace.CreateObject<MtOrder>().Name = args.Name;
                return Task.FromResult(new CreateResult(0, "pending"));
            }, ActionJson.Default, ActionWire.Policy);
            o.MapAction<CreateArgs, CreateResult>("Quiet", (_, _, _) => Task.FromResult(new CreateResult(0, "quiet")), ActionJson.Default, ActionWire.Policy);
        }, services: ActionWire.Authorization);
        var logs = new CollectingLoggerProvider();
        host.App.Services.GetRequiredService<ILoggerFactory>().AddProvider(logs);

        await ActionWire.RunAsync(host, "Quiet", ActionWire.Create("q"));
        Assert.DoesNotContain(logs.Entries, e => e.Level == LogLevel.Warning);

        await ActionWire.RunAsync(host, "LeavePending", ActionWire.Create("p"));

        Assert.Contains(logs.Entries, e => e.Level == LogLevel.Warning);
        Assert.Equal(0, await CommitWire.CountOrdersAsync(host));
    }
}
