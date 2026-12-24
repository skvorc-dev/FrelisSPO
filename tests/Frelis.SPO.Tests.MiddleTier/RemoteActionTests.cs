using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Remote;
using Frelis.SPO.MiddleTier;
using Xunit;

namespace Frelis.SPO.Tests.MiddleTier;

public sealed record CreateArgs(string Name, bool Fail = false);

public sealed record CreateResult(long Number, string Note);

public sealed record RenameArgs(Guid Key, string Name);

public sealed record BigResult(string Text);

public sealed record NodeArgs(List<NodeArgs>? Children);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Skip)]
public sealed record LenientArgs(string Name);

public sealed record HoldsEntity(List<MtInvoice> Invoices);

public sealed record NotInContext(string Name);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(CreateArgs))]
[JsonSerializable(typeof(CreateResult))]
[JsonSerializable(typeof(RenameArgs))]
[JsonSerializable(typeof(BigResult))]
[JsonSerializable(typeof(NodeArgs))]
[JsonSerializable(typeof(LenientArgs))]
[JsonSerializable(typeof(HoldsEntity))]
internal sealed partial class ActionJson : JsonSerializerContext;

/// <summary>The named server actions of the tests (card P1.F26.11), behind the policy <c>Accounting</c> (role <c>accountant</c>).</summary>
internal static class ActionWire
{
    public const string Policy = "Accounting";
    public const string Role = "accountant";

    public static void Map(SpoMiddleTierOptions o)
    {
        o.MapAction<CreateArgs, CreateResult>("CreateOrder", CreateAsync, ActionJson.Default, Policy);
        o.MapAction<RenameArgs, CreateResult>("Orders.Rename", RenameAsync, ActionJson.Default, Policy);
        o.MapAction<CreateArgs, BigResult>("Big", async (c, a, ct) =>
        {
            await CreateAsync(c, a, ct);
            return new BigResult(new string('x', 200));
        }, ActionJson.Default, Policy);
        o.MapAction<NodeArgs, CreateResult>("Deep", (_, _, _) => Task.FromResult(new CreateResult(0, "deep")), ActionJson.Default, Policy);
        o.MapAction<LenientArgs, CreateResult>("Lenient", (_, a, _) => Task.FromResult(new CreateResult(0, a.Name)), ActionJson.Default, Policy);
    }

    public static Action<IServiceCollection> Authorization => s => s.AddAuthorization(a => a.AddPolicy(Policy, p => p.RequireClaim("role", Role)));

    public static Task<TestServerHost> StartAsync(Action<SpoMiddleTierOptions>? configure = null) =>
        TestServerHost.StartAsync(o => { Map(o); configure?.Invoke(o); }, services: Authorization);

    private static async Task<CreateResult> CreateAsync(SpoActionContext context, CreateArgs args, CancellationToken ct)
    {
        var order = context.ObjectSpace.CreateObject<MtOrder>();
        order.Name = args.Name;
        await context.ObjectSpace.CommitChangesAsync(ct);
        if (args.Fail)
            throw new InvalidOperationException("The test action fails after its write.");
        return new CreateResult(order.Number, order.Note);
    }

    // Locks the row, changes it and writes a second row, all in the action's one transaction.
    private static async Task<CreateResult> RenameAsync(SpoActionContext context, RenameArgs args, CancellationToken ct)
    {
        var space = context.ObjectSpace;
        var order = await space.GetForUpdateAsync<MtOrder>(new SpoKeyValue(args.Key), SpoLockMode.Exclusive, cancellationToken: ct)
            ?? throw new InvalidOperationException("No such order.");
        order.Name = args.Name;
        space.CreateObject<MtOrder>().Name = "audit:" + args.Name;
        await space.CommitChangesAsync(ct);
        return new CreateResult(order.Number, order.Note);
    }

    public static string Create(string name, bool fail = false) => JsonSerializer.Serialize(new CreateArgs(name, fail), ActionJson.Default.CreateArgs);

    public static HttpRequestMessage Request(TestServerHost host, string action, string body, bool inPolicy = true, Guid? requestId = null, string user = "u1")
    {
        var request = host.Request(SpoWireProtocol.ActionRoutePrefix + action, body, user, requestId: requestId);
        if (inPolicy)
            request.Headers.Add("Test-Role", Role);
        return request;
    }

    public static async Task<CreateResult> RunAsync(TestServerHost host, string action, string body, Guid? requestId = null)
    {
        var (status, error, text) = await host.SendAsync(Request(host, action, body, requestId: requestId));
        Assert.True(status == 200, $"{status} {error?.Code} {error?.Limit}");
        return JsonSerializer.Deserialize(text, ActionJson.Default.CreateResult)!;
    }
}

/// <summary>Card P1.F26.11: named server actions run in one transaction under the caller's context, idempotent through the request log.</summary>
public sealed class RemoteActionTests
{
    [Fact]
    public async Task AnActionLocksAndWritesInOneTransactionAndItsMarkerKeepsTheResult()
    {
        await using var host = await ActionWire.StartAsync();
        var seeded = await CommitWire.SeedAsync(host, "first");
        var id = Guid.CreateVersion7();

        var result = await ActionWire.RunAsync(host, "Orders.Rename", JsonSerializer.Serialize(new RenameArgs(seeded.Id, "renamed"), ActionJson.Default.RenameArgs), id);

        Assert.Equal((1L, "server:renamed"), (result.Number, result.Note));
        Assert.Equal(2, await CommitWire.CountOrdersAsync(host));
        var marker = await CommitWire.MarkerAsync(host, id);
        Assert.NotNull(marker);
        Assert.False(marker.Void);
        Assert.Equal("Orders.Rename", marker.ActionName);
        Assert.Equal(JsonSerializer.Serialize(result, ActionJson.Default.CreateResult), marker.ActionResult);
    }

    [Fact]
    public async Task AHandlerThatFailsAfterItsWriteLeavesNoRowAndNoMarker()
    {
        await using var host = await ActionWire.StartAsync();
        var id = Guid.CreateVersion7();

        var (status, error, _) = await host.SendAsync(ActionWire.Request(host, "CreateOrder", ActionWire.Create("doomed", fail: true), requestId: id));

        Assert.Equal((500, "SPO1225"), (status, error?.Code));
        Assert.Equal(0, await CommitWire.CountOrdersAsync(host));
        Assert.Null(await CommitWire.MarkerAsync(host, id));
    }

    [Fact]
    public async Task AKnownFailureOfTheHandlerTravelsByItsCodeAndRollsBack()
    {
        await using var host = await ActionWire.StartAsync();
        var id = Guid.CreateVersion7();

        var (status, error, _) = await host.SendAsync(ActionWire.Request(host, "CreateOrder", ActionWire.Create("reject-me"), requestId: id));

        Assert.Equal((422, SpoCommitRejectedException.ErrorCode), (status, error?.Code));
        Assert.Equal(0, await CommitWire.CountOrdersAsync(host));
        Assert.Null(await CommitWire.MarkerAsync(host, id));
    }

    [Fact]
    public async Task ARepeatedIdAnswersTheStoredResultAndWritesOnce()
    {
        await using var host = await ActionWire.StartAsync();
        var id = Guid.CreateVersion7();
        var body = ActionWire.Create("once");

        var first = await host.SendAsync(ActionWire.Request(host, "CreateOrder", body, requestId: id));
        var repeat = await host.SendAsync(ActionWire.Request(host, "CreateOrder", body, requestId: id));

        Assert.Equal((200, 200), (first.Status, repeat.Status));
        Assert.Equal(first.Body, repeat.Body);
        Assert.Equal(1, await CommitWire.CountOrdersAsync(host));
        Assert.Equal(1, await CommitWire.CountMarkersAsync(host));
    }

    [Fact]
    public async Task TwoConcurrentRequestsWithOneIdWriteOnceAndAnswerTheSame()
    {
        await using var host = await ActionWire.StartAsync();
        var id = Guid.CreateVersion7();
        var body = ActionWire.Create("racing");

        var answers = await Task.WhenAll(
            Task.Run(() => host.SendAsync(ActionWire.Request(host, "CreateOrder", body, requestId: id))),
            Task.Run(() => host.SendAsync(ActionWire.Request(host, "CreateOrder", body, requestId: id))));

        Assert.All(answers, a => Assert.True(a.Status == 200, $"{a.Status} {a.Error?.Code}"));
        Assert.Equal(answers[0].Body, answers[1].Body);
        Assert.Equal(1, await CommitWire.CountOrdersAsync(host));
    }

    [Fact]
    public async Task TheSameIdWithAnotherBodyOrAnotherActionOrOnTheCommitRouteIsReused()
    {
        await using var host = await ActionWire.StartAsync();
        var id = Guid.CreateVersion7();
        await ActionWire.RunAsync(host, "CreateOrder", ActionWire.Create("first"), id);

        var otherBody = await host.SendAsync(ActionWire.Request(host, "CreateOrder", ActionWire.Create("second"), requestId: id));
        var otherAction = await host.SendAsync(ActionWire.Request(host, "Big", ActionWire.Create("first"), requestId: id));
        var commit = await CommitWire.FailAsync(host, CommitWire.Insert("third", id));

        Assert.Equal((409, "SPO1222", (Guid?)id), (otherBody.Status, otherBody.Error?.Code, otherBody.Error?.RequestId));
        Assert.Equal((409, "SPO1222"), (otherAction.Status, otherAction.Error?.Code));
        Assert.Equal((409, "SPO1222"), (commit.Status, commit.Error?.Code));
        Assert.Equal(1, await CommitWire.CountOrdersAsync(host));
    }

    [Fact]
    public async Task AnIdVoidedByOutcomeIsNotRunAndAnswersNotCommitted()
    {
        await using var host = await ActionWire.StartAsync();
        var id = Guid.CreateVersion7();

        Assert.Equal(SpoRemoteOutcomeStatus.Voided, (await CommitWire.OutcomeAsync(host, id)).Status);
        var (status, error, _) = await host.SendAsync(ActionWire.Request(host, "CreateOrder", ActionWire.Create("late"), requestId: id));

        Assert.Equal((409, "SPO1223", (Guid?)id), (status, error?.Code, error?.RequestId));
        Assert.Equal(0, await CommitWire.CountOrdersAsync(host));
        Assert.Equal(SpoRemoteOutcomeStatus.NotCommitted, (await CommitWire.OutcomeAsync(host, id)).Status);
    }

    [Fact]
    public async Task OutcomeOfAnActionIdIsCommittedWithNoRows()
    {
        await using var host = await ActionWire.StartAsync();
        var id = Guid.CreateVersion7();
        await ActionWire.RunAsync(host, "CreateOrder", ActionWire.Create("done"), id);

        var outcome = await CommitWire.OutcomeAsync(host, id);

        Assert.Equal(SpoRemoteOutcomeStatus.Committed, outcome.Status);
        Assert.Empty(outcome.Entries ?? []);
        Assert.Null(outcome.Created);
    }

    [Fact]
    public async Task ACallerOutsideThePolicyGetsTheSecurityErrorAndNothingRuns()
    {
        await using var host = await ActionWire.StartAsync();

        var (status, error, _) = await host.SendAsync(ActionWire.Request(host, "CreateOrder", ActionWire.Create("sneaky"), inPolicy: false));

        Assert.Equal((403, "SPO1168"), (status, error?.Code));
        Assert.Equal(0, await CommitWire.CountOrdersAsync(host));
        Assert.Equal(0, await CommitWire.CountMarkersAsync(host));
    }

    [Fact]
    public async Task OutsideThePolicyAnUnknownActionAndAKnownOneWithABadBodyAnswerTheSame()
    {
        await using var host = await ActionWire.StartAsync();
        var answers = new List<(int, string?, string)>();
        foreach (var (action, body) in new[]
        {
            ("CreateOrder", ActionWire.Create("fine")),
            ("CreateOrder", "{\"name\":\"x\",\"name\":\"y\"}"),
            ("CreateOrder", "{\"name\":\"x\",\"tenant\":\"t\"}"),
            ("CreateOrder", "not json"),
            ("CreateOrder", "{\"name\":\"\\uD800\"}"),
            ("NoSuchAction", "not json"),
            ("NoSuchAction", ActionWire.Create("fine")),
        })
        {
            var (status, error, text) = await host.SendAsync(ActionWire.Request(host, action, body, inPolicy: false));
            answers.Add((status, error?.Code, text));
        }

        Assert.All(answers, a => Assert.Equal(answers[0], a));
        Assert.Equal((403, "SPO1168"), (answers[0].Item1, answers[0].Item2));
    }

    [Fact]
    public async Task InsideThePolicyATextThatIsNotUnicodeIsRefused()
    {
        await using var host = await ActionWire.StartAsync();

        var (status, error, _) = await host.SendAsync(ActionWire.Request(host, "CreateOrder", "{\"name\":\"\\uD800\"}"));

        Assert.Equal((400, "SPO1317"), (status, error?.Code));
        Assert.Equal(0, await CommitWire.CountOrdersAsync(host));
    }

    [Theory]
    [InlineData("NoSuchAction")]
    [InlineData("createorder")]
    [InlineData("1CreateOrder")]
    [InlineData("_CreateOrder")]
    [InlineData("Create%20Order")]
    [InlineData("Cre%C3%A4teOrder")]
    [InlineData("A0123456789012345678901234567890123456789012345678901234567890123")]
    public async Task AnUnknownOrInvalidNameAnswersLikeADeniedOneAlsoInsideThePolicy(string action)
    {
        await using var host = await ActionWire.StartAsync();

        var (status, error, _) = await host.SendAsync(ActionWire.Request(host, action, ActionWire.Create("x")));

        Assert.Equal((403, "SPO1168"), (status, error?.Code));
    }

    [Fact]
    public async Task WithoutAUserAnActionIsRefusedBeforeTheNameIsLookedUp()
    {
        await using var host = await ActionWire.StartAsync();

        var known = await host.SendAsync(host.Request(SpoWireProtocol.ActionRoutePrefix + "CreateOrder", ActionWire.Create("x"), user: null));
        var unknown = await host.SendAsync(host.Request(SpoWireProtocol.ActionRoutePrefix + "NoSuchAction", ActionWire.Create("x"), user: null));

        Assert.Equal((401, "SPO1206"), (known.Status, known.Error?.Code));
        Assert.Equal((known.Status, known.Body), (unknown.Status, unknown.Body));
    }

    [Theory]
    [InlineData("{\"name\":\"x\",\"name\":\"y\"}")]
    [InlineData("{\"name\":\"x\",\"tenantId\":\"019ab5e2-7c00-7d1e-9f00-000000000001\"}")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{\"name\":")]
    public async Task InsideThePolicyArgumentsWithDuplicateOrUnknownMembersOrAWrongShapeAreMalformed(string body)
    {
        await using var host = await ActionWire.StartAsync();

        var (status, error, _) = await host.SendAsync(ActionWire.Request(host, "CreateOrder", body));

        Assert.Equal((400, "SPO1200"), (status, error?.Code));
        Assert.Equal(0, await CommitWire.CountOrdersAsync(host));
    }

    [Fact]
    public async Task ATypeThatSkipsUnknownMembersIsHeldToTheRuleAnyway()
    {
        await using var host = await ActionWire.StartAsync();

        var refused = await host.SendAsync(ActionWire.Request(host, "Lenient", "{\"name\":\"x\",\"extra\":1}"));
        var accepted = await ActionWire.RunAsync(host, "Lenient", "{\"name\":\"x\"}");

        Assert.Equal((400, "SPO1200"), (refused.Status, refused.Error?.Code));
        Assert.Equal("x", accepted.Note);
    }

    [Fact]
    public async Task ArgumentsDeeperThanTheBoundAreMalformed()
    {
        await using var host = await ActionWire.StartAsync();
        static string Nest(int depth) => depth == 0 ? "{\"children\":null}" : "{\"children\":[" + Nest(depth - 1) + "]}";

        var shallow = await host.SendAsync(ActionWire.Request(host, "Deep", Nest(10)));
        // Depth 41 is past the action bound of 32 and within the System.Text.Json default of 64, so the bound is the action's own.
        var deep = await host.SendAsync(ActionWire.Request(host, "Deep", Nest(20)));

        Assert.Equal(200, shallow.Status);
        Assert.Equal((400, "SPO1200"), (deep.Status, deep.Error?.Code));
    }

    [Fact]
    public async Task ABodyPastMaxBodyBytesIsRefusedBeforeTheArgumentsAreRead()
    {
        await using var host = await ActionWire.StartAsync(o => o.MaxBodyBytes = 64);

        var (status, error, _) = await host.SendAsync(ActionWire.Request(host, "CreateOrder", ActionWire.Create(new string('n', 100))));

        Assert.Equal((413, "SPO1210", "MaxBodyBytes"), (status, error?.Code, error?.Limit));
        Assert.Equal(0, await CommitWire.CountOrdersAsync(host));
    }

    [Fact]
    public async Task AResultPastTheCapFailsTheActionAndRollsItBack()
    {
        await using var host = await ActionWire.StartAsync(o => o.MaxActionResultBytes = 64);
        var id = Guid.CreateVersion7();

        var (status, error, _) = await host.SendAsync(ActionWire.Request(host, "Big", ActionWire.Create("big"), requestId: id));

        Assert.Equal((400, "SPO1210", "MaxActionResultBytes"), (status, error?.Code, error?.Limit));
        Assert.Equal(0, await CommitWire.CountOrdersAsync(host));
        Assert.Null(await CommitWire.MarkerAsync(host, id));
    }
}

/// <summary>Card P1.F26.11: what <c>MapAction</c> and <c>MapSpoMiddleTier</c> refuse before any request is served.</summary>
public sealed class ServerActionStartupTests
{
    private static Task<CreateResult> Noop(SpoActionContext context, CreateArgs args, CancellationToken ct) => Task.FromResult(new CreateResult(0, ""));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void AnActionWithoutAPolicyIsAStartupError(string? policy)
    {
        var error = Assert.Throws<SpoMiddleTierException>(() => new SpoMiddleTierOptions().MapAction<CreateArgs, CreateResult>("A", Noop, ActionJson.Default, policy!));
        Assert.Equal(SpoMiddleTierException.ActionPolicyMissing, error.Code);
    }

    [Theory]
    [InlineData("")]
    [InlineData("1a")]
    [InlineData("a b")]
    [InlineData("a/b")]
    [InlineData("ä")]
    [InlineData("A0123456789012345678901234567890123456789012345678901234567890123")]
    public void AnInvalidNameIsRefused(string name) =>
        Assert.Throws<ArgumentException>(() => new SpoMiddleTierOptions().MapAction<CreateArgs, CreateResult>(name, Noop, ActionJson.Default, "P"));

    [Fact]
    public void ANameAtTheLimitIsAcceptedAndANameMappedTwiceIsRefused()
    {
        var options = new SpoMiddleTierOptions().MapAction<CreateArgs, CreateResult>("A012345678901234567890123456789012345678901234567890123456789.-_", Noop, ActionJson.Default, "P");
        options.MapAction<CreateArgs, CreateResult>("Same", Noop, ActionJson.Default, "P");
        Assert.Throws<ArgumentException>(() => options.MapAction<CreateArgs, CreateResult>("Same", Noop, ActionJson.Default, "P"));
    }

    [Fact]
    public void AnEntityAsArgumentsOrResultOrInsideThemIsAStartupError()
    {
        var options = new SpoMiddleTierOptions();
        var asArgs = Assert.Throws<SpoMiddleTierException>(() => options.MapAction<MtInvoice, CreateResult>("A", (_, _, _) => Task.FromResult(new CreateResult(0, "")), ActionJson.Default, "P"));
        var asResult = Assert.Throws<SpoMiddleTierException>(() => options.MapAction<CreateArgs, MtInvoice>("B", (_, _, _) => Task.FromResult<MtInvoice>(null!) /* never runs: MapAction refuses the type */, ActionJson.Default, "P"));
        var inside = Assert.Throws<SpoMiddleTierException>(() => options.MapAction<HoldsEntity, CreateResult>("C", (_, _, _) => Task.FromResult(new CreateResult(0, "")), ActionJson.Default, "P"));

        Assert.All(new[] { asArgs, asResult, inside }, e => Assert.Equal(SpoMiddleTierException.ActionTypeRefused, e.Code));
        Assert.Contains(typeof(MtInvoice).Name, inside.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ATypeTheContextDoesNotHoldIsAStartupError()
    {
        var error = Assert.Throws<SpoMiddleTierException>(() =>
            new SpoMiddleTierOptions().MapAction<CreateArgs, NotInContext>("A", (_, _, _) => Task.FromResult(new NotInContext("")), ActionJson.Default, "P"));
        Assert.Equal(SpoMiddleTierException.ActionTypeRefused, error.Code);
    }

    [Fact]
    public async Task ActionsWithoutTheAuthorizationServicesOrWithAnUnknownPolicyDoNotStart()
    {
        var (bare, bareFile) = TestServerHost.Build(ActionWire.Map);
        var (unknown, unknownFile) = TestServerHost.Build(ActionWire.Map, services: s => s.AddAuthorization(a => a.AddPolicy("Other", p => p.RequireAssertion(_ => true))));
        try
        {
            var noServices = Assert.Throws<SpoMiddleTierException>(() => bare.MapSpoMiddleTier());
            var noPolicy = Assert.Throws<SpoMiddleTierException>(() => unknown.MapSpoMiddleTier());

            Assert.Equal(SpoMiddleTierException.ActionPolicyMissing, noServices.Code);
            Assert.Equal(SpoMiddleTierException.ActionPolicyMissing, noPolicy.Code);
            Assert.Contains(ActionWire.Policy, noPolicy.Message, StringComparison.Ordinal);
        }
        finally
        {
            await bare.DisposeAsync();
            await unknown.DisposeAsync();
            foreach (var file in new[] { bareFile, unknownFile })
                File.Delete(file);
        }
    }
}
