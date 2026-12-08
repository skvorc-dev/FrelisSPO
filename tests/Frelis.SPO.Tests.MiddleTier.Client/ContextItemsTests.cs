using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Remote;
using Frelis.SPO.Hosting;
using Frelis.SPO.MiddleTier;
using Frelis.SPO.MiddleTier.Client;
using Xunit;

namespace Frelis.SPO.Tests.MiddleTier.Client;

/// <summary>An order whose hook, on both sides, takes only a user with the permission <c>orders.write</c> from the context items.</summary>
[SpoEntity("01a9b6c0-3f21-7c4d-8e5a-2b7d9f1c0b31")]
public partial class CiOrder : SPOBaseObject
{
    public const string Permissions = "app.permissions";

    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    protected override void OnSaving(SpoSavingContext save)
    {
        if (!save.ExecutionContext.TryGetItem<IReadOnlySet<string>>(Permissions, out var granted) || !granted!.Contains("orders.write"))
            save.Reject("CI01", "The user may not write orders.", nameof(Name));
    }
}

/// <summary>An application type that never leaves the server.</summary>
public sealed record CiGrant(string Who);

/// <summary>A note whose server hook needs a server-only item and stamps what it holds.</summary>
[SpoEntity("01a9b6c0-3f21-7c4d-8e5a-2b7d9f1c0b32")]
public partial class CiNote : SPOLiteObject<Guid>
{
    public const string Grant = "app.grant";

    [SpoField(1)] public string Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); } = "";

    [SpoField(2)] public string CheckedBy { get => field; set => SetPropertyValue(nameof(CheckedBy), ref field, value); } = "";

    [SpoHook(SpoHookSide.Server)]
    protected override void OnSaving(SpoSavingContext save)
    {
        if (save.ExecutionContext.TryGetItem<CiGrant>(Grant, out var grant))
            CheckedBy = grant!.Who;
        else
            save.Reject("CI02", "No grant.", nameof(Text));
    }
}

/// <summary>A document the server's query filter limits to the region of the context item <c>app.region</c>.</summary>
[SpoEntity("01a9b6c0-3f21-7c4d-8e5a-2b7d9f1c0b33")]
public partial class CiDoc : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Region { get => field; set => SetPropertyValue(nameof(Region), ref field, value); } = "";
}

public sealed class ContextItemsModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [CiOrder.SpoMetadata, CiNote.SpoMetadata, CiDoc.SpoMetadata];
}

/// <summary>
/// Card P1.F26.45: application items on a remote execution context. The server's function sets them from the authenticated user, the shared ones
/// reach the client read-only through the session answer, and the server never takes one from the client.
/// </summary>
public sealed class ContextItemsTests
{
    private static SpoModelDefinition Definition() => new SpoModelBuilder().AddModule<ContextItemsModule>().UseMiddleTierRequestLog().Define();

    private sealed class RegionFilter : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) =>
            operation == SpoOperation.Read && type.ClrName == CiDoc.SpoMetadata.ClrName
                ? SpoFilter.FromLambda<CiDoc>(d => d.Region == SpoFilterContext.Item<string>("app.region"))
                : null;
    }

    /// <summary>The permissions of each user as the application's own store keeps them; a test changes them.</summary>
    private sealed class PermissionStore
    {
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string[]> granted = new()
        {
            ["alice"] = ["orders.write", "orders.read"],
            ["bob"] = ["orders.read"],
        };

        public void Set(string user, params string[] permissions) => granted[user] = permissions;

        public HashSet<string> Of(string user) => new(granted.GetValueOrDefault(user) ?? [], StringComparer.Ordinal);
    }

    private static Task<ClientHost> StartAsync(PermissionStore store, Func<SpoContextItemsRequest, CancellationToken, ValueTask>? items = null,
        Action<SpoMiddleTierOptions>? configure = null) =>
        ClientHost.StartAsync(o =>
        {
            o.Expose<CiOrder>().Expose<CiNote>().Expose<CiDoc>();
            o.UseContextItems(items ?? ((request, _) =>
            {
                var user = request.Identity.UserId!;
                request.SetSharedItem(CiOrder.Permissions, store.Of(user));
                request.SetItem(CiNote.Grant, new CiGrant(user));
                request.SetItem("app.region", "north");
                return ValueTask.CompletedTask;
            }));
            configure?.Invoke(o);
        }, s => s.AddSingleton(store), Definition(), o => o.DataLayer.UseQueryFilter(new RegionFilter()));

    private static ServiceProvider Client(HttpMessageHandler handler, string user = "alice", TimeSpan? cache = null) =>
        ClientHost.Client(handler, o =>
        {
            o.AccessToken = (_, _) => ValueTask.FromResult<string?>(user);
            o.AccessTokenSync = _ => user;
            if (cache is { } duration)
                o.SessionCacheDuration = duration;
        }, definition: Definition());

    private static ValueTask<ISpoObjectSpace> OpenAsync(ServiceProvider client) =>
        client.CreateScope().ServiceProvider.GetRequiredService<SpoMiddleTierObjectSpaceFactory>().CreateObjectSpaceAsync();

    private static async Task<int> CountOrdersAsync(ServiceProvider client)
    {
        await using var space = await OpenAsync(client);
        return await space.Query<CiOrder>().CountAsync();
    }

    [Fact]
    public async Task APermittedUserWritesThroughTheHookOnBothSides()
    {
        await using var host = await StartAsync(new PermissionStore());
        var handler = new ScriptedHandler(host.Server);
        await using var client = Client(handler);

        await using var space = await OpenAsync(client);
        space.CreateObject<CiOrder>().Name = "first";
        await space.CommitChangesAsync();

        Assert.Equal(1, handler.Count("commit"));
        Assert.Equal(1, await CountOrdersAsync(client));
    }

    [Fact]
    public async Task TheClientsHookRefusesEarlyWithoutACommitRequest()
    {
        await using var host = await StartAsync(new PermissionStore());
        var handler = new ScriptedHandler(host.Server);
        await using var client = Client(handler, "bob");

        await using var space = await OpenAsync(client);
        space.CreateObject<CiOrder>().Name = "refused";
        var rejected = await Assert.ThrowsAsync<SpoCommitRejectedException>(() => space.CommitChangesAsync());

        Assert.Equal("CI01", Assert.Single(rejected.Rejections).Code);
        Assert.Equal(0, handler.Count("commit"));
        Assert.Equal(0, await CountOrdersAsync(client));
    }

    [Fact]
    public async Task ServerOnlyItemsReachServerHooksAndFiltersAndNeverTheClient()
    {
        await using var host = await StartAsync(new PermissionStore());
        await using var client = Client(host.Server);

        await using var space = await OpenAsync(client);
        Assert.False(space.Context.TryGetItem<object>(CiNote.Grant, out _));
        Assert.False(space.Context.TryGetItem<object>("app.region", out _));
        var note = space.CreateObject<CiNote>();
        note.Text = "hello";
        space.CreateObject<CiDoc>().Region = "north";
        space.CreateObject<CiDoc>().Region = "south";
        await space.CommitChangesAsync();

        // The server hook read its item and stamped it; the server's query filter read its item and hides the other region.
        Assert.Equal("alice", note.CheckedBy);
        await using var reader = await OpenAsync(client);
        Assert.Equal("north", Assert.Single(await reader.Query<CiDoc>().ToListAsync()).Region);
    }

    [Fact]
    public async Task SharedItemsOfEveryTypeReachTheClientReadOnly()
    {
        var text = "tekst č 😀";
        var id = Guid.CreateVersion7();
        var at = new DateTimeOffset(2026, 11, 29, 10, 11, 12, 345, TimeSpan.FromHours(2)).AddTicks(6789);
        var day = new DateOnly(2027, 1, 1);
        await using var host = await StartAsync(new PermissionStore(), (request, _) =>
        {
            request.SetSharedItem("bool", true);
            request.SetSharedItem("int", int.MinValue);
            request.SetSharedItem("long", long.MaxValue);
            request.SetSharedItem("decimal", 79_228_162_514.123_456_789m);
            request.SetSharedItem("string", text);
            request.SetSharedItem("guid", id);
            request.SetSharedItem("at", at);
            request.SetSharedItem("day", day);
            request.SetSharedItem("strings", new HashSet<string> { "a", "A" });
            request.SetSharedItem("guids", System.Collections.Frozen.FrozenSet.ToFrozenSet([id]));
            request.SetSharedItem("ints", System.Collections.Immutable.ImmutableHashSet.Create(1, 2));
            request.SetSharedItem("empty", new HashSet<string>(StringComparer.Ordinal));
            request.SetSharedItem("replaced", "shared");
            request.SetItem("replaced", "server only");
            return ValueTask.CompletedTask;
        });
        await using var client = Client(host.Server);

        await using var space = await OpenAsync(client);
        using var synchronous = client.CreateScope().ServiceProvider.GetRequiredService<SpoMiddleTierObjectSpaceFactory>().CreateObjectSpace();
        await using var nested = space.CreateNestedObjectSpace();
        foreach (var context in new[] { space.Context, synchronous.Context, nested.Context })
        {
            Assert.True(context.TryGetItem<bool>("bool", out var flag) && flag);
            Assert.True(context.TryGetItem<int>("int", out var small) && small == int.MinValue);
            Assert.True(context.TryGetItem<long>("long", out var big) && big == long.MaxValue);
            Assert.True(context.TryGetItem<decimal>("decimal", out var price) && price == 79_228_162_514.123_456_789m);
            Assert.True(context.TryGetItem<string>("string", out var word) && word == text);
            Assert.True(context.TryGetItem<Guid>("guid", out var key) && key == id);
            Assert.True(context.TryGetItem<DateTimeOffset>("at", out var instant) && instant.EqualsExact(at));
            Assert.True(context.TryGetItem<DateOnly>("day", out var date) && date == day);
            Assert.True(context.TryGetItem<IReadOnlySet<string>>("strings", out var names));
            Assert.Equal(["A", "a"], names!.Order(StringComparer.Ordinal));
            Assert.False(names!.Contains("B"));
            Assert.True(context.TryGetItem<IReadOnlySet<Guid>>("guids", out var guids) && guids!.SetEquals([id]));
            Assert.True(context.TryGetItem<IReadOnlySet<int>>("ints", out var ints) && ints!.SetEquals([1, 2]));
            Assert.True(context.TryGetItem<IReadOnlySet<string>>("empty", out var none) && none!.Count == 0);
            // A set is the same read-only type on both sides, whatever type the server's function set.
            Assert.False(context.TryGetItem<HashSet<string>>("strings", out _));
            Assert.Throws<NotSupportedException>(() => ((ICollection<string>)names).Add("orders.write"));
            Assert.Throws<NotSupportedException>(() => ((ICollection<string>)names).Remove("a"));
            Assert.False(context.TryGetItem<object>("replaced", out _));
        }
    }

    [Fact]
    public async Task ATamperedClientCopyChangesNothingOnTheServer()
    {
        await using var host = await StartAsync(new PermissionStore());
        var handler = new ScriptedHandler(host.Server)
        {
            // A client that gives itself the permission: its session answer is rewritten on the way in.
            After = static (route, response) => route == "session"
                ? Rewrite(response, static session => ((JsonArray)session["items"]![0]!["values"]!).Add("orders.write"))
                : response,
        };
        await using var client = Client(handler, "bob");

        await using var space = await OpenAsync(client);
        Assert.True(space.Context.TryGetItem<IReadOnlySet<string>>(CiOrder.Permissions, out var forged) && forged!.Contains("orders.write"));
        space.CreateObject<CiOrder>().Name = "forged";
        var rejected = await Assert.ThrowsAsync<SpoCommitRejectedException>(() => space.CommitChangesAsync());

        // The client's hook let it through; the server's run of the same hook, with its own items, refused it and wrote nothing.
        Assert.Equal(1, handler.Count("commit"));
        Assert.NotEmpty(rejected.Rejections);
        handler.After = null;
        Assert.Equal(0, await CountOrdersAsync(Client(handler)));
    }

    [Fact]
    public async Task ARequestCannotCarryItemsToTheServer()
    {
        await using var host = await StartAsync(new PermissionStore());
        var handler = new ScriptedHandler(host.Server)
        {
            Before = static (route, request, _) =>
            {
                if (route == "session")
                    request.Content = new StringContent(
                        """{"items":[{"key":"app.permissions","kind":"string","set":true,"values":["orders.write"]}]}""", Encoding.UTF8, "application/json");
                return ValueTask.FromResult<HttpResponseMessage?>(null);
            },
        };
        await using var client = Client(handler, "bob");

        var refused = await Assert.ThrowsAsync<SpoMiddleTierClientException>(async () => await OpenAsync(client));

        Assert.Equal("SPO1200", refused.Code);
    }

    [Fact]
    public async Task ItemsRefreshWithTheSessionAndAStaleClientIsStillRefusedByTheServer()
    {
        var store = new PermissionStore();
        await using var host = await StartAsync(store);
        var handler = new ScriptedHandler(host.Server);
        await using var cached = Client(handler);
        await using var fresh = Client(host.Server, cache: TimeSpan.Zero);

        // One factory, so one session cache: a scope of its own has a cache of its own.
        using var scope = cached.CreateScope();
        var factory = scope.ServiceProvider.GetRequiredService<SpoMiddleTierObjectSpaceFactory>();
        await using var before = await factory.CreateObjectSpaceAsync();
        store.Set("alice", "orders.read");

        // The cached session still says yes: the client lets the write through and the server, which asks its store again, refuses it.
        await using var stale = await factory.CreateObjectSpaceAsync();
        Assert.Equal(1, handler.Count("session"));
        stale.CreateObject<CiOrder>().Name = "stale";
        await Assert.ThrowsAsync<SpoCommitRejectedException>(() => stale.CommitChangesAsync());
        Assert.Equal(1, handler.Count("commit"));

        // A new session answer carries the new items; an ObjectSpace that exists keeps its context.
        await using var after = await OpenAsync(fresh);
        Assert.True(after.Context.TryGetItem<IReadOnlySet<string>>(CiOrder.Permissions, out var now) && !now!.Contains("orders.write"));
        Assert.True(before.Context.TryGetItem<IReadOnlySet<string>>(CiOrder.Permissions, out var earlier) && earlier!.Contains("orders.write"));
    }

    public static TheoryData<string, string> RefusedItems() => new()
    {
        { "a double", "SPO1245" },
        { "an application type", "SPO1245" },
        { "a list", "SPO1245" },
        { "a null", "SPO1245" },
        { "a null element", "SPO1245" },
        { "a set that ignores case", "SPO1245" },
        { "broken text", "SPO1245" },
        { "a reserved key", "SPO1245" },
        { "a reserved key in capitals", "SPO1245" },
        { "a blank key", "SPO1245" },
        { "a long key", "SPO1245" },
        { "too many bytes", "SPO1246" },
        { "too many bytes together", "SPO1246" },
        { "too many elements", "SPO1246" },
        { "too many items", "SPO1246" },
    };

    private static void SetRefused(SpoContextItemsRequest request, string what)
    {
        switch (what)
        {
            case "a double": request.SetSharedItem("x", 1.5); break;
            case "an application type": request.SetSharedItem("x", new CiGrant("x")); break;
            case "a list": request.SetSharedItem("x", new List<string> { "a" }); break;
            case "a null": request.SetSharedItem<string?>("x", null); break;
            case "a null element": request.SetSharedItem("x", new HashSet<string?> { null }); break;
            case "a set that ignores case": request.SetSharedItem("x", new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "a" }); break;
            case "broken text": request.SetSharedItem("x", "a\ud800"); break;
            case "a reserved key": request.SetItem("spo.user_key", Guid.CreateVersion7()); break;
            case "a reserved key in capitals": request.SetSharedItem("SPO.x", 1); break;
            case "a blank key": request.SetItem(" ", 1); break;
            case "a long key": request.SetItem(new string('k', 129), 1); break;
            case "too many bytes": request.SetSharedItem("x", new string('v', 2000)); break;
            case "too many bytes together":
                request.SetSharedItem("x", new string('v', 600));
                request.SetSharedItem("y", new string('v', 600));
                break;
            case "too many elements": request.SetSharedItem("x", Enumerable.Range(0, 5000).ToHashSet()); break;
            case "too many items":
                for (var i = 0; i <= 64; i++)
                    request.SetSharedItem("k" + i, i == 0);
                break;
        }
    }

    [Theory]
    [MemberData(nameof(RefusedItems))]
    public async Task ARefusedItemFailsTheRequestWithItsCode(string what, string code)
    {
        SpoMiddleTierException? thrown = null;
        await using var host = await StartAsync(new PermissionStore(), (request, _) =>
        {
            try
            {
                SetRefused(request, what);
            }
            catch (SpoMiddleTierException e)
            {
                thrown = e;
                throw;
            }
            return ValueTask.CompletedTask;
        }, o => o.MaxSharedItemBytes = code == "SPO1246" && what.StartsWith("too many bytes", StringComparison.Ordinal) || what == "too many elements" ? 1024 : 64 * 1024);
        await using var client = Client(host.Server);

        var refused = await Assert.ThrowsAsync<SpoMiddleTierClientException>(async () => await OpenAsync(client));

        Assert.Equal(code, thrown?.Code);
        Assert.Equal(code, refused.Code);
        Assert.Equal(500, refused.StatusCode);
    }

    [Fact]
    public async Task ItemsAtTheLimitsAndReplacedItemsAreAccepted()
    {
        await using var host = await StartAsync(new PermissionStore(), (request, _) =>
        {
            for (var i = 0; i < 64; i++)
                request.SetSharedItem("k" + i, i);
            request.SetSharedItem("k0", 100); // a replaced item counts once
            request.SetItem(new string('k', 128), 1);
            return ValueTask.CompletedTask;
        });
        await using var client = Client(host.Server);

        await using var space = await OpenAsync(client);

        Assert.True(space.Context.TryGetItem<int>("k0", out var first) && first == 100);
        Assert.True(space.Context.TryGetItem<int>("k63", out var last) && last == 63);
    }

    public static TheoryData<string> BrokenAnswers() => new()
    {
        """[{"key":"a","kind":"double","set":false,"values":[1.5]}]""",
        """[{"key":"a","kind":"binary","set":false,"values":["AA=="]}]""",
        """[{"key":"a","kind":"System.Version","set":false,"values":["1.0"]}]""",
        """[{"key":"a","kind":3,"set":false,"values":[1]}]""",
        """[{"key":"a","kind":"int32","set":false,"values":["1"]}]""",
        """[{"key":"a","kind":"int32","set":false,"values":[1,2]}]""",
        """[{"key":"a","kind":"int32","set":false,"values":[]}]""",
        """[{"key":"a","kind":"int32","set":false,"values":[null]}]""",
        """[{"key":"a","kind":"int64","set":true,"values":["1"]}]""",
        """[{"key":"a","kind":"int32","set":true,"values":[1,1]}]""",
        """[{"key":"a","kind":"string","set":true,"values":[null]}]""",
        """[{"key":"a","kind":"string","set":false,"values":["\ud800"]}]""",
        """[{"key":"spo.user_key","kind":"guid","set":false,"values":["01a9b6c0-3f21-7c4d-8e5a-2b7d9f1c0b31"]}]""",
        """[{"key":" ","kind":"boolean","set":false,"values":[true]}]""",
        """[{"key":"a","kind":"boolean","set":false,"values":[true]},{"key":"a","kind":"boolean","set":false,"values":[false]}]""",
        """[{"key":"a","kind":"boolean","set":false,"values":[true],"type":"x"}]""",
        """[{"key":"a","kind":"boolean","values":[true]}]""",
        """[null]""",
        "[" + string.Join(',', Enumerable.Range(0, 65).Select(static i => $$"""{"key":"k{{i}}","kind":"boolean","set":false,"values":[true]}""")) + "]",
    };

    [Theory]
    [MemberData(nameof(BrokenAnswers))]
    public async Task ASessionAnswerWithABrokenItemIsRefusedByTheClient(string items)
    {
        await using var host = await StartAsync(new PermissionStore());
        var handler = new ScriptedHandler(host.Server)
        {
            After = (route, response) => route == "session" ? Replace(response, items) : response,
        };
        await using var client = Client(handler);

        var refused = await Assert.ThrowsAsync<SpoWireException>(async () => await OpenAsync(client));

        Assert.Equal("SPO1200", refused.Code);
    }

    [Fact]
    public async Task AFailingFunctionFailsTheRequestWithTheGenericErrorAndNothingIsWritten()
    {
        var fail = false;
        await using var host = await StartAsync(new PermissionStore(), (request, _) =>
        {
            if (fail)
                // An exception the middle tier answers by its own code when an operation raises it: from the function it is the generic one.
                throw new SpoCommitUncertainException([], SpoCommitResult.Empty, new InvalidOperationException("secret detail"));
            request.SetSharedItem(CiOrder.Permissions, new HashSet<string> { "orders.write" });
            return ValueTask.CompletedTask;
        });
        await using var client = Client(host.Server);
        await using var space = await OpenAsync(client);
        space.CreateObject<CiOrder>().Name = "never";

        fail = true;
        var failed = await Assert.ThrowsAsync<SpoMiddleTierClientException>(() => space.CommitChangesAsync());

        Assert.Equal("SPO1225", failed.Code);
        fail = false;
        Assert.Equal(0, await CountOrdersAsync(client));
    }

    [Fact]
    public async Task TheFunctionReadsInAScopeOfItsOwnAsTheCallerWithoutItems()
    {
        var seen = new List<(string? User, bool Items, int Docs, IReadOnlyList<Guid> Companies)>();
        await using var host = await StartAsync(new PermissionStore(), async (request, cancellationToken) =>
        {
            var own = request.Services.GetRequiredService<ISpoObjectSpace>();
            var count = await own.Query<CiDoc>().CountAsync(cancellationToken);
            lock (seen)
                seen.Add((own.Context.UserId, own.Context.TryGetItem<object>("app.region", out _), count, request.CompanyIds));
            request.SetItem("app.region", "north");
            request.SetItem(CiNote.Grant, new CiGrant(request.User.FindFirst("sub")!.Value));
        });
        await using var client = Client(host.Server);

        await using var space = await OpenAsync(client);
        var note = space.CreateObject<CiNote>();
        await space.CommitChangesAsync();

        Assert.Equal("alice", note.CheckedBy);
        Assert.All(seen, s => Assert.Equal(("alice", false, 0), (s.User, s.Items, s.Docs)));
        Assert.All(seen, static s => Assert.Empty(s.Companies));
    }

    [Fact]
    public async Task TheRequestCannotBeSetAfterTheFunctionReturned()
    {
        SpoContextItemsRequest? kept = null;
        await using var host = await StartAsync(new PermissionStore(), (request, _) =>
        {
            kept = request;
            return ValueTask.CompletedTask;
        });
        await using var client = Client(host.Server);
        await using var space = await OpenAsync(client);

        Assert.Throws<InvalidOperationException>(() => kept!.SetItem("late", 1));
        Assert.Throws<InvalidOperationException>(() => kept!.SetSharedItem("late", 1));
    }

    [Fact]
    public async Task ARequestWhoseObjectSpaceExistedBeforeItsContextWasSetIsRefused()
    {
        await using var host = await StartAsync(new PermissionStore(), configure: o => o.UseRequestAuthenticator((http, _, _) =>
        {
            // The application resolves the scoped ObjectSpace too early: it has the application's own context, never the request's.
            _ = http.RequestServices.GetRequiredService<ISpoObjectSpace>();
            return ValueTask.FromResult(true);
        }));
        await using var client = Client(host.Server);
        await using var space = await OpenAsync(client);

        var refused = await Assert.ThrowsAsync<SpoMiddleTierClientException>(() => space.Query<CiDoc>().ToListAsync());

        Assert.Equal("SPO1225", refused.Code);
    }

    [Fact]
    public async Task WithoutTheFunctionTheSessionAnswerHasNoItems()
    {
        await using var host = await ClientHost.StartAsync();
        string? answer = null;
        var handler = new ScriptedHandler(host.Server)
        {
            After = (route, response) =>
            {
                if (route == "session")
                    return Rewrite(response, session => answer = session.ToJsonString());
                return response;
            },
        };
        await using var client = ClientHost.Client(handler);

        await using var space = await OpenAsync(client);

        Assert.NotNull(answer);
        Assert.DoesNotContain("\"items\"", answer, StringComparison.Ordinal);
    }

    private static HttpResponseMessage Rewrite(HttpResponseMessage response, Action<JsonNode> change)
    {
        var session = JsonNode.Parse(response.Content.ReadAsStream())!;
        change(session);
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(session.ToJsonString(), Encoding.UTF8, "application/json") };
    }

    // The items are put in as text, so that a text a JSON document object would refuse or rewrite reaches the client as it is.
    private static HttpResponseMessage Replace(HttpResponseMessage response, string items)
    {
        var session = (JsonObject)JsonNode.Parse(response.Content.ReadAsStream())!;
        session.Remove("items");
        var text = session.ToJsonString();
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(text[..^1] + ",\"items\":" + items + "}", Encoding.UTF8, "application/json"),
        };
    }
}
