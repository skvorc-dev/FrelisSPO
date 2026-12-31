using System.Collections.Concurrent;
using System.Net;
using System.Reflection;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Remote;
using Frelis.SPO.MiddleTier.Client;
using Frelis.SPO.Provider.SQLite;
using Xunit;

namespace Frelis.SPO.Tests.MiddleTier.Client;

public sealed class ClientSetupTests
{
    private static void Add(Action<SpoMiddleTierClientOptions> configure) =>
        new ServiceCollection().AddSpoMiddleTierClient(ClientModel.Definition(), configure);

    [Fact]
    public void ASecondRegistrationIsRefusedWithALocalizedMessageInsteadOfBeingIgnored()
    {
        var previous = System.Globalization.CultureInfo.CurrentUICulture;
        try
        {
            var messages = new HashSet<string>();
            foreach (var culture in new[] { "en", "de", "hr", "es" })
            {
                System.Globalization.CultureInfo.CurrentUICulture = new System.Globalization.CultureInfo(culture);
                var services = new ServiceCollection();
                services.AddSpoMiddleTierClient(ClientModel.Definition(), o => o.BaseAddress = new Uri("https://example.test/spo/"));
                var count = services.Count;
                var error = Assert.Throws<ArgumentException>(() =>
                    services.AddSpoMiddleTierClient(ClientModel.Definition(), o => o.BaseAddress = new Uri("https://other.test/spo/")));
                Assert.Equal("services", error.ParamName);
                Assert.Contains("AddSpoMiddleTierClient", error.Message, StringComparison.Ordinal);
                Assert.Equal(count, services.Count);
                messages.Add(error.Message);
            }
            Assert.Equal(4, messages.Count);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentUICulture = previous;
        }
    }

    [Fact]
    public void HttpBaseAddressIsAStartupErrorUnlessAllowed()
    {
        var error = Assert.Throws<SpoMiddleTierClientException>(() => Add(o => o.BaseAddress = new Uri("http://example.test/spo/")));
        Assert.Equal(SpoMiddleTierClientException.SetupInvalid, error.Code);
        Add(o => { o.BaseAddress = new Uri("http://localhost:5000/spo/"); o.AllowInsecureHttp = true; });
    }

    [Theory]
    [InlineData(null)]
    [InlineData("/relative/")]
    [InlineData("ftp://example.test/spo/")]
    public void MissingRelativeOrOtherSchemeBaseAddressIsRefused(string? address) =>
        Assert.Equal(SpoMiddleTierClientException.SetupInvalid,
            Assert.Throws<SpoMiddleTierClientException>(() => Add(o => o.BaseAddress = address is null ? null : new Uri(address, UriKind.RelativeOrAbsolute))).Code);

    [Fact]
    public void RedirectFollowingHandlersAreRefusedAlsoInsideADelegatingChain()
    {
        foreach (HttpMessageHandler redirecting in new HttpMessageHandler[]
        {
            new HttpClientHandler { AllowAutoRedirect = true },
            new SocketsHttpHandler(),
            new SyncHandler(new HttpClientHandler()),
        })
            Assert.Equal(SpoMiddleTierClientException.SetupInvalid,
                Assert.Throws<SpoMiddleTierClientException>(() => Add(o => { o.BaseAddress = new Uri("https://x.test/"); o.Handler = redirecting; })).Code);
        Add(o => { o.BaseAddress = new Uri("https://x.test/"); o.Handler = new HttpClientHandler { AllowAutoRedirect = false }; });
        Add(o => { o.BaseAddress = new Uri("https://x.test/"); o.Handler = new SyncHandler(new SocketsHttpHandler { AllowAutoRedirect = false }); });
    }

    [Fact]
    public void NonPositiveLimitsAreRefused()
    {
        Assert.Throws<SpoMiddleTierClientException>(() => Add(o => { o.BaseAddress = new Uri("https://x.test/"); o.MaxResponseBytes = 0; }));
        Assert.Throws<SpoMiddleTierClientException>(() => Add(o => { o.BaseAddress = new Uri("https://x.test/"); o.Timeout = TimeSpan.Zero; }));
    }
}

public sealed class ClientRoundTripTests
{
    [Fact]
    public async Task ParallelObjectSpacesCanCreateObjectsOnTheirFirstUseOfTheSharedModel()
    {
        await using var host = await ClientHost.StartAsync();
        await using var provider = ClientHost.Client(host.Server);
        var factory = provider.GetRequiredService<SpoMiddleTierObjectSpaceFactory>();
        var timeout = TimeSpan.FromSeconds(30);
        var spaces = await Task.WhenAll(Enumerable.Range(0, 8)
            .Select(_ => factory.CreateObjectSpaceAsync().AsTask())).WaitAsync(timeout);
        try
        {
            var model = Assert.IsType<SpoObjectSpace>(spaces[0]).Model;
            Assert.All(spaces, space => Assert.Same(model, Assert.IsType<SpoObjectSpace>(space).Model));
            var info = Assert.IsType<EntityInfo>(model.FindEntity(typeof(ClOrder)));
            // A lazy nullable bool can read its value before another thread writes it and HasValue after.
            // Require the answer before the first caller can use it, even when the threads happen not to race.
            var accessors = typeof(EntityInfo).GetField("hasAccessors", BindingFlags.Instance | BindingFlags.NonPublic);
            var initializedBeforeFirstUse = accessors?.GetValue(info) is true;

            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var creates = spaces.Select(async space =>
            {
                await start.Task.WaitAsync(timeout);
                return space.CreateObject<ClOrder>().Id;
            }).ToArray();
            start.SetResult();
            var keys = await Task.WhenAll(creates).WaitAsync(timeout);
            Assert.All(keys, key => Assert.NotEqual(Guid.Empty, key));
            Assert.Equal(spaces.Length, keys.Distinct().Count());
            Assert.True(initializedBeforeFirstUse, "The shared model must publish entity accessors before any ObjectSpace uses them.");
        }
        finally
        {
            foreach (var space in spaces)
                await space.DisposeAsync();
        }
    }

    [Fact]
    public async Task TheQuerySpaceIsDisposedBeforeResponseCompletionCallbacks()
    {
        var callbackStarted = new TaskCompletionSource<ISpoObjectSpace>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseCallback = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var timeout = TimeSpan.FromSeconds(30);
        var handles = new ConcurrentQueue<SQLitePCL.sqlite3>();
        await using var host = await ClientHost.StartAsync(
            services: services => services.AddSingleton<IStartupFilter>(new ObserveQueryCompletion(callbackStarted, releaseCallback.Task, timeout)),
            layer: options =>
            {
                options.Database = null;
                options.DataLayer.UseSqlite(options.ConnectionString!, sqlite =>
                    sqlite.OnConnectionOpened(connection => handles.Enqueue(connection.Handle!)));
            });
        await using var provider = ClientHost.Client(host.Server);
        var factory = provider.GetRequiredService<SpoMiddleTierObjectSpaceFactory>();
        await using var space = await factory.CreateObjectSpaceAsync();
        try
        {
            Assert.Equal(0, await space.Query<ClOrder>().CountAsync().WaitAsync(timeout));
            var serverSpace = await callbackStarted.Task.WaitAsync(timeout);
            Assert.NotEmpty(handles);
            Assert.All(handles, handle => Assert.True(handle.IsClosed, "The SQLite handle is still open while response completion is blocked."));
            Assert.True(serverSpace.IsDisposed);
        }
        finally
        {
            releaseCallback.TrySetResult();
        }
    }

    private sealed class ObserveQueryCompletion(TaskCompletionSource<ISpoObjectSpace> started, Task release, TimeSpan timeout) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (http, handle) =>
            {
                await handle(http);
                if (http.Request.Path.Value != "/spo/v1/" + SpoWireProtocol.ScalarRoute)
                    return;
                var space = http.RequestServices.GetRequiredService<ISpoObjectSpace>();
                http.Response.OnCompleted(() =>
                {
                    started.SetResult(space);
                    return release.WaitAsync(timeout);
                });
            });
            next(app);
        };
    }

    // Card P1.F26.18: a Select of member paths through the client API, answered as values and built into the client's own result objects.
    [Fact]
    public async Task SelectOfMemberPathsBuildsTheResultOnTheClient()
    {
        await using var host = await ClientHost.StartAsync();
        await using var provider = ClientHost.Client(host.Server);
        var factory = provider.GetRequiredService<SpoMiddleTierObjectSpaceFactory>();
        await using (var writer = await factory.CreateObjectSpaceAsync())
        {
            foreach (var name in new[] { "a", "b" })
                writer.CreateObject<ClOrder>().Name = name;
            await writer.CommitChangesAsync();
        }
        await using var space = await factory.CreateObjectSpaceAsync();
        var projected = await space.Query<ClOrder>().OrderBy(o => o.Name).Select(o => new { o.Name, Label = o.Name }).ToListAsync();
        Assert.Equal(["a", "b"], projected.Select(p => p.Name));
        Assert.Equal(["a", "b"], projected.Select(p => p.Label));
    }

    // Card P1.F26.18: every wire type comes back from a projection as the member's exact type, not as text or a double; a null stays null.
    [Fact]
    public async Task SelectReturnsTheExactTypedValueOfEveryColumnType()
    {
        await using var host = await ClientHost.StartAsync();
        await using var provider = ClientHost.Client(host.Server);
        var factory = provider.GetRequiredService<SpoMiddleTierObjectSpaceFactory>();
        var when = new DateTime(2026, 11, 24, 13, 45, 30, 123, DateTimeKind.Utc);
        var at = new DateTimeOffset(2026, 11, 24, 13, 45, 30, TimeSpan.FromHours(2));
        var token = Guid.CreateVersion7();
        const decimal price = 1234567890123456.789012m;
        await using (var writer = await factory.CreateObjectSpaceAsync())
        {
            var row = writer.CreateObject<ClTyped>();
            (row.Count, row.Big, row.Price, row.Flag, row.When, row.At, row.Token, row.Kind, row.Maybe, row.Note, row.Ratio) =
                (-42, 9_000_000_000_000L, price, true, when, at, token, ClKind.Big, null, null, 0.1);
            await writer.CommitChangesAsync();
        }
        await using var space = await factory.CreateObjectSpaceAsync();
        var cells = await space.Query<ClTyped>().Select(t => new { t.Count, t.Big, t.Price, t.Flag, t.When, t.At, t.Token, t.Kind, t.Maybe, t.Note, t.Ratio }).ToListAsync();
        var cell = Assert.Single(cells);
        Assert.Equal(-42, cell.Count);
        Assert.Equal(9_000_000_000_000L, cell.Big);
        Assert.Equal(price, cell.Price);
        Assert.True(cell.Flag);
        Assert.Equal(when, cell.When);
        Assert.Equal(DateTimeKind.Utc, cell.When.Kind);
        Assert.Equal(at.UtcDateTime, cell.At.UtcDateTime);
        Assert.Equal(token, cell.Token);
        Assert.Equal(ClKind.Big, cell.Kind);
        Assert.Null(cell.Maybe);
        Assert.Null(cell.Note);
        Assert.Equal(0.1, cell.Ratio);
        // The same values as a whole object reads them.
        var whole = await space.Query<ClTyped>().SingleAsync();
        Assert.Equal((cell.Count, cell.Big, cell.Price, cell.When, cell.Kind), (whole.Count, whole.Big, whole.Price, whole.When, whole.Kind));
    }

    // Card P1.F26.17: ToPageAfter and a sort through nothing but the client API, over three pages.
    [Fact]
    public async Task ToPageAfterPagesOverTheWire()
    {
        await using var host = await ClientHost.StartAsync();
        await using var provider = ClientHost.Client(host.Server);
        var factory = provider.GetRequiredService<SpoMiddleTierObjectSpaceFactory>();
        await using (var writer = await factory.CreateObjectSpaceAsync())
        {
            foreach (var name in new[] { "a", "b", "c" })
                writer.CreateObject<ClOrder>().Name = name;
            await writer.CommitChangesAsync();
        }
        await using var space = await factory.CreateObjectSpaceAsync();
        var names = new List<string>();
        string? cursor = null;
        var pages = 0;
        do
        {
            var page = await space.Query<ClOrder>().OrderBy(o => o.Name).ToPageAfterAsync(cursor, 1);
            names.AddRange(page.Items.Select(o => o.Name));
            cursor = page.NextCursor;
            pages++;
        }
        while (cursor is not null && pages < 10);
        Assert.Equal(["a", "b", "c"], names);
        Assert.Equal(3, pages);
    }

    [Fact]
    public async Task AsyncCommitSetsServerValuesAndAnotherSpaceReadsTheRow()
    {
        await using var host = await ClientHost.StartAsync();
        await using var provider = ClientHost.Client(host.Server);
        var factory = provider.GetRequiredService<SpoMiddleTierObjectSpaceFactory>();
        Guid key;
        await using (var space = await factory.CreateObjectSpaceAsync())
        {
            var order = space.CreateObject<ClOrder>();
            order.Name = "first";
            await space.CommitChangesAsync();
            key = order.Id;
            Assert.True(order.Number > 0); // set by the server, here when CommitChanges returns
        }
        await using var again = await factory.CreateObjectSpaceAsync();
        Assert.Equal("first", (await again.GetObjectByKeyAsync<ClOrder>(key))!.Name);
    }

    [Fact]
    public async Task SyncFormsWorkOnDesktopWithTheSyncToken()
    {
        await using var host = await ClientHost.StartAsync();
        await using var provider = ClientHost.Client(host.Server);
        using var space = provider.GetRequiredService<ISpoObjectSpaceFactory>().CreateObjectSpace();
        var invoice = space.CreateObject<ClInvoice>();
        invoice.Number = "A-1";
        space.CommitChanges();
        using var other = provider.GetRequiredService<ISpoObjectSpaceFactory>().CreateObjectSpace();
        Assert.Equal("A-1", other.GetObjectByKey<ClInvoice>(invoice.Id)!.Number);
    }

    [Fact]
    public async Task SyncCallWithoutSyncTokenIsATypedErrorAndNeverBlocks()
    {
        await using var host = await ClientHost.StartAsync();
        var handler = new ScriptedHandler(host.Server);
        await using var provider = ClientHost.Client(handler, o => o.AccessTokenSync = null);
        var error = Assert.Throws<SpoMiddleTierClientException>(() => provider.GetRequiredService<ISpoObjectSpaceFactory>().CreateObjectSpace());
        Assert.Equal(SpoMiddleTierClientException.SyncTokenMissing, error.Code);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task ClientRefusesWhatHasNoMeaningThere()
    {
        await using var host = await ClientHost.StartAsync();
        await using var provider = ClientHost.Client(host.Server);
        var factory = provider.GetRequiredService<ISpoObjectSpaceFactory>();
        Assert.Throws<SpoObjectSpaceException>(() => factory.Activate());
        Assert.Throws<SpoObjectSpaceException>(() => factory.Migrate());
        Assert.Throws<SpoObjectSpaceException>(() => factory.CreateSystemObjectSpace("x"));
        Assert.Throws<SpoObjectSpaceException>(() => factory.CreateObjectSpace("named"));
    }

    [Fact]
    public async Task ServerErrorsComeBackAsTheLocalExceptionTypes()
    {
        await using var host = await ClientHost.StartAsync();
        await using var provider = ClientHost.Client(host.Server);
        var factory = provider.GetRequiredService<SpoMiddleTierObjectSpaceFactory>();

        await using (var space = await factory.CreateObjectSpaceAsync())
        {
            space.CreateObject<ClOrder>().Name = "reject me";
            await Assert.ThrowsAsync<SpoCommitRejectedException>(() => space.CommitChangesAsync());
        }

        Guid key;
        await using (var space = await factory.CreateObjectSpaceAsync())
        {
            var order = space.CreateObject<ClOrder>();
            order.Name = "v1";
            await space.CommitChangesAsync();
            key = order.Id;
        }
        await using var first = await factory.CreateObjectSpaceAsync();
        await using var second = await factory.CreateObjectSpaceAsync();
        (await first.GetObjectByKeyAsync<ClOrder>(key))!.Name = "from first";
        (await second.GetObjectByKeyAsync<ClOrder>(key))!.Name = "from second";
        await first.CommitChangesAsync();
        await Assert.ThrowsAsync<SpoConcurrencyException>(() => second.CommitChangesAsync());

        await using var hidden = await factory.CreateObjectSpaceAsync();
        hidden.CreateObject<ClHidden>().Name = "x";
        var notExposed = await Assert.ThrowsAsync<SpoMiddleTierClientException>(() => hidden.CommitChangesAsync());
        Assert.Equal("SPO1215", notExposed.Code);
    }

    /// <summary>User ids past the 250 characters of a "by" column: a quote, a statement end and a long value, each with a marker no error may echo.</summary>
    public static TheoryData<string> HostileUserIds() =>
    [
        "O'Brien-ECHO1' OR '1'='1" + new string('a', 250),
        "x'); DROP TABLE \"ClOrder\"; -- ECHO2" + new string('b', 250),
        "ECHO3" + new string('c', 5000) + "'; --",
    ];

    // Card P1.F26.22: the server stamps CreatedBy with the user id and refuses it as too long (SPO1077): the client throws SpoValueException with
    // that code and its own table and column names, and nothing of the value comes back, neither in the answer nor in the message.
    [Theory]
    [MemberData(nameof(HostileUserIds))]
    public async Task AServerValueErrorIsSpoValueExceptionAndNeverEchoesTheValue(string userId)
    {
        await using var host = await ClientHost.StartAsync();
        var errors = new List<string>();
        await using var provider = ClientHost.Client(new Recording(host.Server, errors), o =>
        {
            o.AccessToken = (_, _) => ValueTask.FromResult<string?>(userId);
            o.AccessTokenSync = _ => userId;
        });
        await using var space = await provider.GetRequiredService<SpoMiddleTierObjectSpaceFactory>().CreateObjectSpaceAsync();
        space.CreateObject<ClOrder>().Name = "fine";

        var error = await Assert.ThrowsAsync<Frelis.SPO.Core.Data.SpoValueException>(() => space.CommitChangesAsync());

        Assert.Equal(("SPO1077", "ClOrder", "CreatedBy"), (error.Code, error.Table, error.Column));
        Assert.DoesNotContain("ECHO", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("DROP", error.Message, StringComparison.Ordinal);
        var answer = Assert.Single(errors);
        Assert.Contains("SPO1077", answer, StringComparison.Ordinal);
        Assert.DoesNotContain("ECHO", answer, StringComparison.Ordinal);
        Assert.DoesNotContain("ClOrder", answer, StringComparison.Ordinal);
        Assert.DoesNotContain("CreatedBy", answer, StringComparison.Ordinal);
    }

    // Card P1.F26.22: an integer Sum past its type answers SPO1226, and the client throws OverflowException as a local ObjectSpace does.
    [Fact]
    public async Task AnIntegerSumPastItsTypeIsOverflowException()
    {
        await using var host = await ClientHost.StartAsync();
        await using var provider = ClientHost.Client(host.Server);
        var factory = provider.GetRequiredService<SpoMiddleTierObjectSpaceFactory>();
        await using (var space = await factory.CreateObjectSpaceAsync())
        {
            foreach (var big in new[] { long.MaxValue, 1L })
            {
                var row = space.CreateObject<ClTyped>();
                (row.Big, row.When) = (big, DateTime.UtcNow);
            }
            await space.CommitChangesAsync();
        }
        await using var read = await factory.CreateObjectSpaceAsync();

        await Assert.ThrowsAsync<OverflowException>(() => read.Query<ClTyped>().SumAsync(x => x.Big));
        Assert.Throws<OverflowException>(() => read.Query<ClTyped>().Sum(x => x.Big));
    }

    // Keeps the body of every error answer the client reads, sync and async (a session answer holds the caller's own user id).
    private sealed class Recording(HttpMessageHandler inner, List<string> errors) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            await Keep(await base.SendAsync(request, cancellationToken));

        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Keep(base.Send(request, cancellationToken)).GetAwaiter().GetResult();

        private async Task<HttpResponseMessage> Keep(HttpResponseMessage response)
        {
            var bytes = await response.Content.ReadAsByteArrayAsync();
            if (!response.IsSuccessStatusCode)
                lock (errors)
                    errors.Add(Encoding.UTF8.GetString(bytes));
            var copy = new ByteArrayContent(bytes);
            foreach (var header in response.Content.Headers)
                copy.Headers.TryAddWithoutValidation(header.Key, header.Value);
            response.Content = copy;
            return response;
        }
    }
}

/// <summary>Card P1.F26.21: complex value type members travel by their packed field numbers through the path check, the change set, rows and errors.</summary>
public sealed class ClientValueTypeTests
{
    [Fact]
    public async Task AnEntityWithAValueTypeIsInsertedReadAndUpdatedByMember()
    {
        await using var host = await ClientHost.StartAsync();
        await using var provider = ClientHost.Client(host.Server);
        var factory = provider.GetRequiredService<SpoMiddleTierObjectSpaceFactory>();
        Guid key;
        await using (var space = await factory.CreateObjectSpaceAsync())
        {
            var shipment = space.CreateObject<ClShipment>();
            shipment.Name = "first";
            shipment.ShipTo = new ClAddress("1 Main St", "Zagreb", 10000);
            await space.CommitChangesAsync();
            key = shipment.Id;
        }
        await using (var space = await factory.CreateObjectSpaceAsync())
        {
            var read = (await space.GetObjectByKeyAsync<ClShipment>(key))!;
            Assert.Equal(new ClAddress("1 Main St", "Zagreb", 10000), read.ShipTo);
            Assert.Null(read.BillTo);
            read.ShipTo = read.ShipTo with { City = "Rijeka" };
            read.BillTo = new ClAddress("2 Side St", "Split", null);
            await space.CommitChangesAsync();
        }
        await using var again = await factory.CreateObjectSpaceAsync();
        var list = await again.Query<ClShipment>().Where(x => x.ShipTo.City == "Rijeka").ToListAsync();
        var updated = Assert.Single(list);
        Assert.Equal((new ClAddress("1 Main St", "Rijeka", 10000), new ClAddress("2 Side St", "Split", null)), (updated.ShipTo, updated.BillTo));
    }

    [Fact]
    public async Task ARejectionAtAValueTypePropertyNamesItOnTheClient()
    {
        await using var host = await ClientHost.StartAsync();
        await using var provider = ClientHost.Client(host.Server);
        await using var space = await provider.GetRequiredService<SpoMiddleTierObjectSpaceFactory>().CreateObjectSpaceAsync();
        var shipment = space.CreateObject<ClShipment>();
        shipment.ShipTo = new ClAddress("1 Main St", "reject", null);

        var rejected = await Assert.ThrowsAsync<SpoCommitRejectedException>(() => space.CommitChangesAsync());

        Assert.Equal(nameof(ClShipment.ShipTo), Assert.Single(rejected.Rejections).PropertyName);
    }
}

public sealed class ClientTransportTests
{
    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    [Fact]
    public async Task RedirectIsATypedErrorAndNeverFollowed()
    {
        await using var host = await ClientHost.StartAsync();
        var handler = new ScriptedHandler(host.Server) { Before = (_, _, _) => ValueTask.FromResult<HttpResponseMessage?>(new HttpResponseMessage(HttpStatusCode.Found)) };
        await using var provider = ClientHost.Client(handler);
        var error = await Assert.ThrowsAsync<SpoMiddleTierClientException>(async () => await provider.GetRequiredService<SpoMiddleTierObjectSpaceFactory>().CreateObjectSpaceAsync());
        Assert.Equal(SpoMiddleTierClientException.Redirected, error.Code);
        Assert.Single(handler.Requests);
        Assert.Throws<SpoMiddleTierClientException>(() => provider.GetRequiredService<ISpoObjectSpaceFactory>().CreateObjectSpace());
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, true)]
    [InlineData(HttpStatusCode.InternalServerError, true)]
    [InlineData(HttpStatusCode.OK, false)]
    [InlineData(HttpStatusCode.BadRequest, false)]
    public async Task AnswerPastTheBoundIsATypedErrorForSuccessAndErrorStatusesSyncAndAsync(HttpStatusCode status, bool async)
    {
        await using var host = await ClientHost.StartAsync();
        var handler = new ScriptedHandler(host.Server)
        {
            // No Content-Length is promised: the bound is on the bytes read.
            Before = (_, _, _) => ValueTask.FromResult<HttpResponseMessage?>(new HttpResponseMessage(status) { Content = new StreamContent(new MemoryStream(new byte[4096])) }),
        };
        await using var provider = ClientHost.Client(handler, o => o.MaxResponseBytes = 1024);
        var factory = provider.GetRequiredService<SpoMiddleTierObjectSpaceFactory>();
        var error = async
            ? await Assert.ThrowsAsync<SpoMiddleTierClientException>(async () => await factory.CreateObjectSpaceAsync())
            : Assert.Throws<SpoMiddleTierClientException>(() => factory.CreateObjectSpace(new SpoMiddleTierObjectSpaceOptions()));
        Assert.Equal(SpoMiddleTierClientException.ResponseTooLarge, error.Code);
    }

    [Fact]
    public async Task UnreachableServerOnARead()
    {
        await using var host = await ClientHost.StartAsync();
        var handler = new ScriptedHandler(host.Server) { Before = (_, _, _) => throw new HttpRequestException("down") };
        await using var provider = ClientHost.Client(handler);
        var error = await Assert.ThrowsAsync<SpoMiddleTierClientException>(async () => await provider.GetRequiredService<SpoMiddleTierObjectSpaceFactory>().CreateObjectSpaceAsync());
        Assert.Equal(SpoMiddleTierClientException.Unreachable, error.Code);
    }

    [Fact]
    public async Task AReadCancelledByTheCallerWhileItIsSentIsACancellationNotUnreachable()
    {
        await using var host = await ClientHost.StartAsync();
        var handler = new ScriptedHandler(host.Server);
        await using var provider = ClientHost.Client(handler);
        await using var space = await provider.GetRequiredService<SpoMiddleTierObjectSpaceFactory>().CreateObjectSpaceAsync();
        using var cancel = new CancellationTokenSource();
        // The caller cancels while the request is on its way and the stack reports it as a broken connection, not as a cancellation.
        handler.Before = (route, _, _) =>
        {
            if (route != "read")
                return ValueTask.FromResult<HttpResponseMessage?>(null);
            cancel.Cancel();
            throw new IOException("the request was aborted");
        };

        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => space.Query<ClOrder>().ToListAsync(cancel.Token));

        // The ObjectSpace hands the transport a token linked to the caller's, so the exception carries that one, cancelled.
        Assert.True(error.CancellationToken.IsCancellationRequested);
        handler.Before = null;
        space.CreateObject<ClOrder>().Name = "after read cancellation";
        await space.CommitChangesAsync();
        Assert.Equal("after read cancellation", Assert.Single(await space.Query<ClOrder>().ToListAsync()).Name);
    }

    [Fact]
    public async Task AReadThatFailsWithoutACancellationStaysUnreachable()
    {
        await using var host = await ClientHost.StartAsync();
        var handler = new ScriptedHandler(host.Server);
        await using var provider = ClientHost.Client(handler);
        await using var space = await provider.GetRequiredService<SpoMiddleTierObjectSpaceFactory>().CreateObjectSpaceAsync();
        using var neverCancelled = new CancellationTokenSource();
        handler.Before = (route, _, _) => route == "read"
            ? throw new IOException("the connection was reset")
            : ValueTask.FromResult<HttpResponseMessage?>(null);

        var error = await Assert.ThrowsAsync<SpoMiddleTierClientException>(() => space.Query<ClOrder>().ToListAsync(neverCancelled.Token));

        Assert.Equal(SpoMiddleTierClientException.Unreachable, error.Code);
    }

    [Fact]
    public async Task NonProtocolErrorBodyIsUnreachableNotAParsingCrash()
    {
        await using var host = await ClientHost.StartAsync();
        var handler = new ScriptedHandler(host.Server) { Before = (_, _, _) => ValueTask.FromResult<HttpResponseMessage?>(Json(HttpStatusCode.BadGateway, "<html>")) };
        await using var provider = ClientHost.Client(handler);
        var error = await Assert.ThrowsAsync<SpoMiddleTierClientException>(async () => await provider.GetRequiredService<SpoMiddleTierObjectSpaceFactory>().CreateObjectSpaceAsync());
        Assert.Equal((SpoMiddleTierClientException.Unreachable, 502), (error.Code, error.StatusCode));
    }
}

public sealed class ClientScopeAndSessionTests
{
    private sealed class Tokens(string token)
    {
        public string Token { get; set; } = token;

        public int Calls;
    }

    [Fact]
    public async Task TwoScopesWithTwoTokensNeverBleed()
    {
        await using var host = await ClientHost.StartAsync();
        await using var provider = ClientHost.Client(host.Server,
            o => o.AccessToken = (sp, _) => { var t = sp.GetRequiredService<Tokens>(); t.Calls++; return ValueTask.FromResult<string?>(t.Token); },
            services => services.AddScoped<Tokens>(_ => new Tokens("unused")));
        using var scopeA = provider.CreateScope();
        using var scopeB = provider.CreateScope();
        scopeA.ServiceProvider.GetRequiredService<Tokens>().Token = "ann";
        scopeB.ServiceProvider.GetRequiredService<Tokens>().Token = "bob";
        await using var a = await scopeA.ServiceProvider.GetRequiredService<SpoMiddleTierObjectSpaceFactory>().CreateObjectSpaceAsync();
        await using var b = await scopeB.ServiceProvider.GetRequiredService<SpoMiddleTierObjectSpaceFactory>().CreateObjectSpaceAsync();
        Assert.Equal("ann", ((SpoObjectSpace)a).RemoteSession!.UserId);
        Assert.Equal("bob", ((SpoObjectSpace)b).RemoteSession!.UserId);
        Assert.True(scopeA.ServiceProvider.GetRequiredService<Tokens>().Calls > 0);
    }

    [Fact]
    public async Task TokenCallbackRunsForEveryRequest()
    {
        await using var host = await ClientHost.StartAsync();
        var calls = 0;
        var handler = new ScriptedHandler(host.Server);
        await using var provider = ClientHost.Client(handler, o =>
        {
            o.SessionCacheDuration = TimeSpan.Zero;
            o.AccessToken = (_, _) => { calls++; return ValueTask.FromResult<string?>("alice"); };
        });
        await using var space = await provider.GetRequiredService<SpoMiddleTierObjectSpaceFactory>().CreateObjectSpaceAsync();
        space.CreateObject<ClInvoice>().Number = "1";
        await space.CommitChangesAsync();
        Assert.Equal(handler.Requests.Count, calls);
        Assert.All(handler.Requests, r => Assert.Equal("alice", r.Authorization));
    }

    [Fact]
    public async Task TwoObjectSpacesInARowMakeOneSessionCall()
    {
        await using var host = await ClientHost.StartAsync();
        var handler = new ScriptedHandler(host.Server);
        await using var provider = ClientHost.Client(handler);
        var factory = provider.GetRequiredService<SpoMiddleTierObjectSpaceFactory>();
        await using (await factory.CreateObjectSpaceAsync()) { }
        await using (await factory.CreateObjectSpaceAsync()) { }
        Assert.Equal(1, handler.Count("session"));
    }

    [Fact]
    public async Task ChangedTokenAndZeroDurationAndForbiddenAnswerDropTheCachedSession()
    {
        await using var host = await ClientHost.StartAsync();
        var handler = new ScriptedHandler(host.Server);
        var token = "alice";
        await using var provider = ClientHost.Client(handler, o => o.AccessToken = (_, _) => ValueTask.FromResult<string?>(token));
        var factory = provider.GetRequiredService<SpoMiddleTierObjectSpaceFactory>();
        await using (await factory.CreateObjectSpaceAsync()) { }
        token = "carol";
        await using (var space = await factory.CreateObjectSpaceAsync())
            Assert.Equal("carol", ((SpoObjectSpace)space).RemoteSession!.UserId);
        Assert.Equal(2, handler.Count("session"));

        handler.Before = (route, _, _) => ValueTask.FromResult<HttpResponseMessage?>(route == "read" ? new HttpResponseMessage(HttpStatusCode.Forbidden) : null);
        await using (var space = await factory.CreateObjectSpaceAsync())
            await Assert.ThrowsAnyAsync<Exception>(async () => await space.GetObjectByKeyAsync<ClInvoice>(Guid.CreateVersion7()));
        handler.Before = null;
        await using (await factory.CreateObjectSpaceAsync()) { }
        Assert.Equal(3, handler.Count("session")); // the 403 dropped the cache

        var uncached = new ScriptedHandler(host.Server);
        await using var provider2 = ClientHost.Client(uncached, o => o.SessionCacheDuration = TimeSpan.Zero);
        var factory2 = provider2.GetRequiredService<SpoMiddleTierObjectSpaceFactory>();
        await using (await factory2.CreateObjectSpaceAsync()) { }
        await using (await factory2.CreateObjectSpaceAsync()) { }
        Assert.Equal(2, uncached.Count("session"));
    }
}

public sealed class ClientCommitOutcomeTests
{
    private static async Task<(ClientHost Host, ScriptedHandler Handler, ServiceProvider Provider, SpoMiddleTierObjectSpaceFactory Factory)> StartAsync()
    {
        var host = await ClientHost.StartAsync();
        var handler = new ScriptedHandler(host.Server);
        var provider = ClientHost.Client(handler);
        return (host, handler, provider, provider.GetRequiredService<SpoMiddleTierObjectSpaceFactory>());
    }

    [Fact]
    public async Task LostCommitAnswerResolvesThroughOutcomeAsCommitted()
    {
        var (host, handler, provider, factory) = await StartAsync();
        await using var _ = host;
        await using var __ = provider;
        await using var space = await factory.CreateObjectSpaceAsync();
        var order = space.CreateObject<ClOrder>();
        order.Name = "lost";
        handler.After = (route, response) => route == "commit" ? throw new HttpRequestException("answer lost") : response;
        await space.CommitChangesAsync();
        Assert.Equal(1, handler.Count("outcome"));
        Assert.True(order.Number > 0);
        Assert.False(space.IsNewObject(order));
    }

    // The commit is durable when its answer is too long to read: reported as a plain failure, the application would send it a second time.
    [Fact]
    public async Task ACommitAnswerPastTheBoundResolvesThroughOutcome()
    {
        var (host, handler, provider, factory) = await StartAsync();
        await using var _ = host;
        await using var __ = provider;
        await using var space = await factory.CreateObjectSpaceAsync();
        var order = space.CreateObject<ClOrder>();
        order.Name = "long answer";
        handler.After = (route, response) => route == "commit"
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new MemoryStream(new byte[17 * 1024 * 1024])) }
            : response;
        await space.CommitChangesAsync();
        Assert.Equal(1, handler.Count("outcome"));
        Assert.True(order.Number > 0);
    }

    // Card P1.F26.36: the outcome answers per entry and is decoded as a commit answer, so an entry index out of range, a duplicate index, a row of another key or an unnamed created row is refused (SPO1200) before an object is touched.
    [Theory]
    [InlineData("out-of-range")]
    [InlineData("duplicate")]
    [InlineData("wrong-key")]
    [InlineData("unnamed-created")]
    public async Task AMalformedOutcomeIsRefusedBeforeTheObjectIsTouched(string fault)
    {
        var (host, handler, provider, factory) = await StartAsync();
        await using var _ = host;
        await using var __ = provider;
        await using var space = await factory.CreateObjectSpaceAsync();
        var order = space.CreateObject<ClOrder>();
        order.Name = "faulty outcome";
        handler.After = (route, response) =>
        {
            if (route == "commit")
                throw new HttpRequestException("answer lost");
            if (route != "outcome")
                return response;
            var outcome = Frelis.SPO.Core.Remote.SpoWireJson.Read(response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult(),
                Frelis.SPO.Core.Remote.SpoWireJsonContext.Default.SpoRemoteOutcome);
            var entry = Assert.Single(outcome.Entries!);
            outcome = fault switch
            {
                "out-of-range" => outcome with { Entries = [entry with { Index = 1 }] },
                "duplicate" => outcome with { Entries = [entry, entry] },
                "wrong-key" => outcome with { Entries = [entry with { Row = entry.Row! with { Key = Frelis.SPO.Core.Remote.SpoWireValue.From(Guid.CreateVersion7()) } }] },
                _ => outcome with { Created = [entry.Row! with { Entity = null }] },
            };
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(Frelis.SPO.Core.Remote.SpoWireJson.Write(outcome, Frelis.SPO.Core.Remote.SpoWireJsonContext.Default.SpoRemoteOutcome))
                {
                    Headers = { ContentType = new("application/json") },
                },
            };
        };

        var error = await Record.ExceptionAsync(() => space.CommitChangesAsync());

        // The malformed answer is a wire error (SPO1200), the typed exception of the protocol.
        var wire = Assert.IsType<Frelis.SPO.Core.Remote.SpoWireException>(error);
        Assert.Equal(Frelis.SPO.Core.Remote.SpoWireException.ErrorCode, wire.Code);
        Assert.True(space.IsNewObject(order));
        Assert.Equal(0, order.Number);
    }

    [Fact]
    public async Task CommitThatNeverArrivedIsVoidedAndDefinitelyNotCommitted()
    {
        var (host, handler, provider, factory) = await StartAsync();
        await using var _ = host;
        await using var __ = provider;
        await using var space = await factory.CreateObjectSpaceAsync();
        space.CreateObject<ClOrder>().Name = "never";
        handler.Before = (route, _, _) => route == "commit" ? throw new HttpRequestException("down") : ValueTask.FromResult<HttpResponseMessage?>(null);
        var error = await Assert.ThrowsAsync<SpoMiddleTierClientException>(() => space.CommitChangesAsync());
        Assert.Equal(SpoMiddleTierClientException.NotCommitted, error.Code);
    }

    [Fact]
    public async Task UnreachableServerMakesTheCommitUncertainWithTheRequestIdAndOutcomeCanBeAskedLater()
    {
        var (host, handler, provider, factory) = await StartAsync();
        await using var _ = host;
        await using var __ = provider;
        var space = await factory.CreateObjectSpaceAsync();
        space.CreateObject<ClOrder>().Name = "uncertain";
        handler.After = (route, response) => route == "commit" ? throw new HttpRequestException("answer lost") : response;
        handler.Before = (route, _, _) => route == "outcome" ? throw new HttpRequestException("down") : ValueTask.FromResult<HttpResponseMessage?>(null);
        var uncertain = await Assert.ThrowsAsync<SpoCommitUncertainException>(() => space.CommitChangesAsync());
        var requestId = Assert.IsType<Guid>(uncertain.RequestId);
        Assert.Equal(7, requestId.Version);
        await Assert.ThrowsAsync<SpoObjectSpaceException>(() => space.CommitChangesAsync()); // discarded
        await space.DisposeAsync();

        handler.Before = null;
        Assert.Equal(SpoCommitOutcome.Committed, await factory.GetCommitOutcomeAsync(requestId));
        Assert.Equal(SpoCommitOutcome.Voided, await factory.GetCommitOutcomeAsync(Guid.CreateVersion7()));
    }

    // Card P1.F26.36: the factory's outcome call reads the status alone, so the status-only answer the server gives it without a company is enough.
    [Fact]
    public async Task TheFactorysOutcomeCallAcceptsAStatusOnlyAnswer()
    {
        var (host, handler, provider, factory) = await StartAsync();
        await using var _ = host;
        await using var __ = provider;
        var statusOnly = Frelis.SPO.Core.Remote.SpoWireJson.Write(new Frelis.SPO.Core.Remote.SpoRemoteOutcome { Status = Frelis.SPO.Core.Remote.SpoRemoteOutcomeStatus.Committed },
            Frelis.SPO.Core.Remote.SpoWireJsonContext.Default.SpoRemoteOutcome);
        Assert.DoesNotContain("entries", System.Text.Encoding.UTF8.GetString(statusOnly), StringComparison.Ordinal);
        handler.Before = (route, _, _) => ValueTask.FromResult(route != "outcome" ? null : new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(statusOnly) { Headers = { ContentType = new("application/json") } },
        });

        Assert.Equal(SpoCommitOutcome.Committed, await factory.GetCommitOutcomeAsync(Guid.CreateVersion7()));
    }

    [Fact]
    public async Task AStatusOnlyReceiptForALostCommitAnswerIsAnUncertainCommitWithTheOriginalRequestId()
    {
        var (host, handler, provider, factory) = await StartAsync();
        await using var _ = host;
        await using var __ = provider;
        var space = await factory.CreateObjectSpaceAsync();
        space.CreateObject<ClOrder>().Name = "locked caller";
        var statusOnly = Frelis.SPO.Core.Remote.SpoWireJson.Write(new Frelis.SPO.Core.Remote.SpoRemoteOutcome { Status = Frelis.SPO.Core.Remote.SpoRemoteOutcomeStatus.Committed },
            Frelis.SPO.Core.Remote.SpoWireJsonContext.Default.SpoRemoteOutcome);
        handler.After = (route, response) => route == "commit" ? throw new HttpRequestException("answer lost") : response;
        handler.Before = (route, _, _) => ValueTask.FromResult(route != "outcome" ? null : new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(statusOnly) { Headers = { ContentType = new("application/json") } },
        });

        var uncertain = await Assert.ThrowsAsync<SpoCommitUncertainException>(() => space.CommitChangesAsync());

        var requestId = Assert.IsType<Guid>(uncertain.RequestId);
        Assert.Equal(7, requestId.Version);
        await Assert.ThrowsAsync<SpoObjectSpaceException>(() => space.CommitChangesAsync()); // discarded
        await space.DisposeAsync();
        handler.Before = null;
        Assert.Equal(SpoCommitOutcome.Committed, await factory.GetCommitOutcomeAsync(requestId));
    }

    // ---- card P1.F26.24: the request id of the next commit after one that did not happen, and after one whose outcome is unknown ----

    private static Guid RequestId(HttpRequestMessage request) =>
        Guid.Parse(request.Headers.GetValues(Frelis.SPO.Core.Remote.SpoWireProtocol.RequestHeader).Single());

    // Records the request id of every commit and lets the first one fail as `fail` decides; the later ones reach the server.
    private static List<Guid> FailFirstCommit(ScriptedHandler handler, Func<HttpRequestMessage, CancellationToken, ValueTask<HttpResponseMessage?>> fail)
    {
        var ids = new List<Guid>();
        handler.Before = (route, request, cancellationToken) =>
        {
            if (route != "commit")
                return ValueTask.FromResult<HttpResponseMessage?>(null);
            ids.Add(RequestId(request));
            return ids.Count == 1 ? fail(request, cancellationToken) : ValueTask.FromResult<HttpResponseMessage?>(null);
        };
        return ids;
    }

    private static async Task AssertTheNextCommitHasAFreshIdAndSaves(ISpoObjectSpace space, ClOrder order, List<Guid> ids)
    {
        await space.CommitChangesAsync();
        Assert.Equal(2, ids.Count);
        Assert.NotEqual(ids[0], ids[1]);
        Assert.Equal(7, ids[1].Version);
        Assert.False(space.IsNewObject(order));
        Assert.True(order.Number > 0);
    }

    [Fact]
    public async Task AfterACommitThatNeverArrivedTheNextCommitHasAFreshRequestIdAndSaves()
    {
        var (host, handler, provider, factory) = await StartAsync();
        await using var _ = host;
        await using var __ = provider;
        await using var space = await factory.CreateObjectSpaceAsync();
        var order = space.CreateObject<ClOrder>();
        order.Name = "voided";
        var ids = FailFirstCommit(handler, (_, _) => throw new HttpRequestException("down"));

        var error = await Assert.ThrowsAsync<SpoMiddleTierClientException>(() => space.CommitChangesAsync());

        Assert.Equal(SpoMiddleTierClientException.NotCommitted, error.Code);
        await AssertTheNextCommitHasAFreshIdAndSaves(space, order, ids);
    }

    [Fact]
    public async Task AfterACommitTheServerAnswersAsVoidedTheNextCommitHasAFreshRequestIdAndSaves()
    {
        var (host, handler, provider, factory) = await StartAsync();
        await using var _ = host;
        await using var __ = provider;
        await using var space = await factory.CreateObjectSpaceAsync();
        var order = space.CreateObject<ClOrder>();
        order.Name = "answered voided";
        var ids = FailFirstCommit(handler, (request, _) => ValueTask.FromResult<HttpResponseMessage?>(new HttpResponseMessage(HttpStatusCode.Conflict)
        {
            Content = new StringContent($$"""{"code":"SPO1223","requestId":"{{RequestId(request)}}"}""", Encoding.UTF8, "application/json"),
        }));

        var error = await Assert.ThrowsAsync<SpoMiddleTierClientException>(() => space.CommitChangesAsync());

        Assert.Equal(SpoMiddleTierClientException.NotCommitted, error.Code);
        await AssertTheNextCommitHasAFreshIdAndSaves(space, order, ids);
    }

    [Fact]
    public async Task AfterACancelledCommitTheNextCommitHasAFreshRequestIdAndSaves()
    {
        var (host, handler, provider, factory) = await StartAsync();
        await using var _ = host;
        await using var __ = provider;
        await using var space = await factory.CreateObjectSpaceAsync();
        var order = space.CreateObject<ClOrder>();
        order.Name = "cancelled";
        using var cancel = new CancellationTokenSource();
        // The caller cancels while the request is on its way: the outcome voids the id, so the commit is definitely not done.
        var ids = FailFirstCommit(handler, (_, _) =>
        {
            cancel.Cancel();
            throw new OperationCanceledException(cancel.Token);
        });

        // A cancelled commit the server then voids is a cancellation, as locally (card P1.F26.24b); SPO1223 is for an answer lost without a cancel.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => space.CommitChangesAsync(cancel.Token));

        Assert.Equal(1, handler.Count("outcome"));
        await AssertTheNextCommitHasAFreshIdAndSaves(space, order, ids);
    }

    [Fact]
    public async Task AfterACommitThatOutlivedTheTimeoutTheNextCommitHasAFreshRequestIdAndSaves()
    {
        var (host, handler, provider, factory) = await StartAsync();
        await using var _ = host;
        await using var __ = provider;
        var timeout = TimeSpan.FromSeconds(2);
        await using var space = await factory.CreateObjectSpaceAsync(new SpoMiddleTierObjectSpaceOptions { ObjectSpace = new SpoObjectSpaceOptions { Timeout = timeout } });
        var clock = new DeadlineClock();
        ((SpoObjectSpace)space).CallTimeoutClock = clock;
        var order = space.CreateObject<ClOrder>();
        order.Name = "timed out";
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ids = FailFirstCommit(handler, async (_, cancellationToken) =>
        {
            entered.TrySetResult();
            await release.Task.WaitAsync(cancellationToken);
            return null;
        });

        var commit = space.CommitChangesAsync();
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(15));
            clock.Advance(timeout);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => commit.WaitAsync(TimeSpan.FromSeconds(15)));
        }
        finally
        {
            release.TrySetResult();
        }
        await AssertTheNextCommitHasAFreshIdAndSaves(space, order, ids);
    }

    [Fact]
    public async Task AnUnknownOutcomeKeepsTheCommitsRequestIdForTheOutcomeQuestion()
    {
        var (host, handler, provider, factory) = await StartAsync();
        await using var _ = host;
        await using var __ = provider;
        var space = await factory.CreateObjectSpaceAsync();
        space.CreateObject<ClOrder>().Name = "unknown";
        var commits = new List<Guid>();
        var asked = new List<string>();
        handler.Before = async (route, request, _) =>
        {
            if (route == "commit")
                commits.Add(RequestId(request));
            if (route == "outcome")
            {
                asked.Add(await request.Content!.ReadAsStringAsync());
                throw new HttpRequestException("down");
            }
            return null;
        };
        handler.After = (route, response) => route == "commit" ? throw new HttpRequestException("answer lost") : response;

        var uncertain = await Assert.ThrowsAsync<SpoCommitUncertainException>(() => space.CommitChangesAsync());

        // The lost answer is asked about with the commit's own id, and the exception carries that id for a later outcome question.
        var id = Assert.Single(commits);
        Assert.Equal(id, uncertain.RequestId);
        Assert.Contains(id.ToString("D"), Assert.Single(asked), StringComparison.OrdinalIgnoreCase);
        await space.DisposeAsync();
        handler.Before = null;
        Assert.Equal(SpoCommitOutcome.Committed, await factory.GetCommitOutcomeAsync(id));
    }
}
