using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Remote;
using Frelis.SPO.MiddleTier;
using Frelis.SPO.MiddleTier.Pipeline;
using Xunit;

namespace Frelis.SPO.Tests.MiddleTier;

/// <summary>Card P1.F26.7: every request runs the pipeline's checks in order, and each refusal is the typed envelope before any ObjectSpace.</summary>
public sealed class MiddleTierPipelineTests
{
    private static readonly Guid TenantA = Guid.Parse("01a9b6c0-0000-7000-8000-00000000000a");
    private static readonly Guid CompanyA = Guid.Parse("01a9b6c0-0000-7000-8000-0000000000c1");
    private static readonly Guid CompanyB = Guid.Parse("01a9b6c0-0000-7000-8000-0000000000c2");
    private static readonly Guid CompanyX = Guid.Parse("01a9b6c0-0000-7000-8000-0000000000c9");

    [Fact]
    public async Task SessionAnswersTheContextFromTheIdentity()
    {
        await using var host = await TestServerHost.StartAsync();
        var request = host.Request(SpoWireProtocol.SessionRoute, companies: $"{CompanyB},{CompanyA}");
        request.Headers.Add("Test-Tenant", TenantA.ToString());
        request.Headers.Add("Test-Role", ["Sales", "Accounting"]);
        request.Headers.Add("Test-Company", [CompanyA.ToString(), CompanyB.ToString()]);

        var (status, _, body) = await host.SendAsync(request);

        Assert.Equal(200, status);
        var session = SpoWireJson.Read(Encoding.UTF8.GetBytes(body), SpoWireJsonContext.Default.SpoRemoteSession);
        Assert.Equal("u1", session.UserId);
        Assert.Equal(["Accounting", "Sales"], session.Roles);
        Assert.Equal(TenantA, session.TenantId);
        Assert.Equal([CompanyA, CompanyB], session.AllowedCompanyIds);
        Assert.Equal([CompanyB, CompanyA], session.CompanyIds);
        Assert.Equal((1000, 512, 1024, 30), (session.Limits.MaxPageSize, session.Limits.MaxChangeSetFields, session.Limits.MaxFilterLiteralLength, session.Limits.TimeoutSeconds));
        // Card P1.F26.19: there is no default page size, on the wire either.
        Assert.DoesNotContain("defaultPageSize", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task UnauthenticatedIs401AndNoOperationRuns()
    {
        await using var host = await TestServerHost.StartAsync(o => o.UseRequestAuthenticator((_, _, _) => throw new InvalidOperationException("must not run")));
        var ran = Track(host, RemoteRoute.Session);

        var (status, error, _) = await host.SendAsync(host.Request(SpoWireProtocol.SessionRoute, user: null));

        Assert.Equal(401, status);
        Assert.Equal("SPO1206", error?.Code);
        Assert.False(ran());
    }

    [Fact]
    public async Task AnonymousInDevelopmentStillNeedsAnIdentity()
    {
        await using var host = await TestServerHost.StartAsync(
            o => o.AllowAnonymousInDevelopment().MapIdentity(_ => new SpoRemoteIdentity { UserId = "dev" }),
            environment: "Development", authentication: false);

        var (status, _, body) = await host.SendAsync(host.Request(SpoWireProtocol.SessionRoute, user: null));

        Assert.Equal(200, status);
        Assert.Contains("\"userId\":\"dev\"", body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("null-identity")]
    [InlineData("no-user-id")]
    [InlineData("blank-user-id")]
    [InlineData("empty-tenant")]
    [InlineData("blank-role")]
    [InlineData("empty-company")]
    public async Task AnIdentityThatIsNotCompleteIsRefused(string kind)
    {
        await using var host = await TestServerHost.StartAsync(o => o.MapIdentity(_ => kind switch
        {
            "null-identity" => null,
            "no-user-id" => new SpoRemoteIdentity(),
            "blank-user-id" => new SpoRemoteIdentity { UserId = " " },
            "empty-tenant" => new SpoRemoteIdentity { UserId = "u", TenantId = Guid.Empty },
            "blank-role" => new SpoRemoteIdentity { UserId = "u", Roles = [""] },
            _ => new SpoRemoteIdentity { UserId = "u", AllowedCompanyIds = [Guid.Empty] },
        }));
        var ran = Track(host, RemoteRoute.Session);

        var (status, error, _) = await host.SendAsync(host.Request(SpoWireProtocol.SessionRoute));

        Assert.Equal(403, status);
        Assert.Equal("SPO1207", error?.Code);
        Assert.False(ran());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("0000000000000000000000000000000000000000000000000000000000000000")]
    public async Task AWrongModelFingerprintIsRefusedBeforeAnyWork(string? fingerprint)
    {
        var identityCalls = 0;
        await using var host = await TestServerHost.StartAsync(o => o.MapIdentity(user => { identityCalls++; return TestServerHost.Identity(user); }));
        var ran = Track(host, RemoteRoute.Session);
        var request = host.Request(SpoWireProtocol.SessionRoute);
        request.Headers.Remove(SpoWireProtocol.ModelHeader);
        if (fingerprint is not null)
            request.Headers.Add(SpoWireProtocol.ModelHeader, fingerprint);

        var (status, error, _) = await host.SendAsync(request);

        Assert.Equal(409, status);
        Assert.Equal("SPO1209", error?.Code);
        Assert.False(ran());
        Assert.Equal(0, identityCalls);
    }

    [Theory]
    [InlineData("POST", "/spo/v2/session")]
    [InlineData("POST", "/spo/v0/read")]
    [InlineData("POST", "/spo/v1/purge")]
    [InlineData("GET", "/spo/v1/session")]
    [InlineData("PUT", "/spo/v1/commit")]
    public async Task AnUnknownVersionRouteOrMethodIsTyped(string method, string path)
    {
        await using var host = await TestServerHost.StartAsync();
        var request = host.Request(SpoWireProtocol.SessionRoute);
        request.Method = new HttpMethod(method);
        request.RequestUri = new Uri(path, UriKind.Relative);

        var (status, error, _) = await host.SendAsync(request);

        Assert.Equal(404, status);
        Assert.Equal("SPO1208", error?.Code);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not-a-guid")]
    [InlineData("8c5a2b1e-0b4f-4d0a-9c38-6a3c0f1e2d4b")]
    public async Task ARequestIdThatIsNotAUuidV7IsRefused(string? requestId)
    {
        await using var host = await TestServerHost.StartAsync();
        var request = host.Request(SpoWireProtocol.SessionRoute);
        request.Headers.Remove(SpoWireProtocol.RequestHeader);
        if (requestId is not null)
            request.Headers.Add(SpoWireProtocol.RequestHeader, requestId);

        var (status, error, _) = await host.SendAsync(request);

        Assert.Equal(400, status);
        Assert.Equal("SPO1200", error?.Code);
    }

    [Fact]
    public async Task AnotherMediaTypeIsRefused()
    {
        await using var host = await TestServerHost.StartAsync();
        var request = host.Request(SpoWireProtocol.SessionRoute);
        request.Content = new StringContent("{}", Encoding.UTF8, "text/plain");

        var (status, error, _) = await host.SendAsync(request);

        Assert.Equal(415, status);
        Assert.Equal("SPO1200", error?.Code);
    }

    [Fact]
    public async Task ACompanyOutsideTheIdentityIsRefused()
    {
        await using var host = await TestServerHost.StartAsync();
        var ran = Track(host, RemoteRoute.Session);

        var request = host.Request(SpoWireProtocol.SessionRoute, companies: $"{CompanyA},{CompanyX}");
        request.Headers.Add("Test-Company", CompanyA.ToString());
        var (status, error, _) = await host.SendAsync(request);

        Assert.Equal(403, status);
        Assert.Equal("SPO1211", error?.Code);
        Assert.False(ran());
    }

    [Theory]
    [InlineData("x")]
    [InlineData("01a9b6c0-0000-7000-8000-0000000000c1,01a9b6c0-0000-7000-8000-0000000000c1")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public async Task AMalformedCompanySelectionIsRefused(string companies)
    {
        await using var host = await TestServerHost.StartAsync();
        var request = host.Request(SpoWireProtocol.SessionRoute, companies: companies);
        request.Headers.Add("Test-Company", CompanyA.ToString());

        var (status, error, _) = await host.SendAsync(request);

        Assert.Equal(400, status);
        Assert.Equal("SPO1200", error?.Code);
    }

    [Theory]
    [InlineData("""{"tenantId":"01a9b6c0-0000-7000-8000-00000000000b"}""")]
    [InlineData("""{"companyIds":["01a9b6c0-0000-7000-8000-0000000000c9"]}""")]
    [InlineData("""{"userId":"admin"}""")]
    public async Task ARequestNamingATenantOrCompanyOrUserInItsBodyIsRefused(string body)
    {
        await using var host = await TestServerHost.StartAsync();

        var (status, error, _) = await host.SendAsync(host.Request(SpoWireProtocol.SessionRoute, body));

        Assert.Equal(400, status);
        Assert.Equal("SPO1200", error?.Code);
    }

    [Fact]
    public async Task TheRequestAuthenticatorSeesTheIdentityAndMayRefuse()
    {
        string? seen = null;
        await using var host = await TestServerHost.StartAsync(o => o.UseRequestAuthenticator((http, identity, _) =>
        {
            seen = identity.UserId;
            return ValueTask.FromResult(http.Request.Headers["Device"] == "trusted");
        }));
        var ran = Track(host, RemoteRoute.Session);

        var (refused, error, _) = await host.SendAsync(host.Request(SpoWireProtocol.SessionRoute));
        Assert.Equal((403, "SPO1212"), (refused, error?.Code));
        Assert.Equal("u1", seen);
        Assert.False(ran());

        var trusted = host.Request(SpoWireProtocol.SessionRoute);
        trusted.Headers.Add("Device", "trusted");
        Assert.Equal(200, (await host.SendAsync(trusted)).Status);
    }

    [Fact]
    public async Task AnActionTheServerDoesNotMapAnswersLikeADeniedOne()
    {
        await using var host = await TestServerHost.StartAsync();

        // Card P1.F26.11: no action is mapped here; an unknown name is the security error, never a "not found" a caller could probe with.
        var (status, error, _) = await host.SendAsync(host.Request(SpoWireProtocol.ActionRoutePrefix + "CloseMonth", "{}"));
        Assert.Equal((403, "SPO1168"), (status, error?.Code));
    }

    [Fact]
    public async Task AnEntityThatIsNotExposedForTheOperationIsRefused()
    {
        await using var host = await TestServerHost.StartAsync();

        foreach (var body in new[]
        {
            Read(new SpoRemoteGet { Entity = MiddleTierModel.StrangerId, Key = SpoWireValue.From(Guid.CreateVersion7()) }),
            Read(new SpoRemoteGet { Entity = Guid.CreateVersion7(), Key = SpoWireValue.From(1) }),
            Commit(new SpoChangeInsert { Entity = MiddleTierModel.CountryId, Key = SpoWireValue.From(Guid.CreateVersion7()), Fields = [] }),
            Commit(new SpoChangeDelete { Entity = MiddleTierModel.CountryId, Key = SpoWireValue.From(Guid.CreateVersion7()) }),
            Commit(new SpoChangeRestore { Entity = MiddleTierModel.CountryId, Key = SpoWireValue.From(Guid.CreateVersion7()) }),
        })
        {
            var route = body.Contains("\"requestId\"", StringComparison.Ordinal) ? SpoWireProtocol.CommitRoute : SpoWireProtocol.ReadRoute;
            var (status, error, _) = await host.SendAsync(host.Request(route, body));
            Assert.Equal((403, "SPO1215"), (status, error?.Code));
        }
        var (readOnly, _, _) = await host.SendAsync(host.Request(SpoWireProtocol.ReadRoute,
            Read(new SpoRemoteGet { Entity = MiddleTierModel.CountryId, Key = SpoWireValue.From(Guid.CreateVersion7()) })));
        Assert.Equal(200, readOnly); // a read-only class is readable
    }

    [Fact]
    public async Task BodySizeLimitAtItsEdgeAndPastIt()
    {
        await using var host = await TestServerHost.StartAsync(o => o.MaxBodyBytes = 2);

        Assert.Equal(200, (await host.SendAsync(host.Request(SpoWireProtocol.SessionRoute, "{}"))).Status);
        var (status, error, _) = await host.SendAsync(host.Request(SpoWireProtocol.SessionRoute, "{ }"));
        Assert.Equal((413, "SPO1210", "MaxBodyBytes"), (status, error?.Code, error?.Limit));

        // Without a Content-Length (chunked), the bound holds while the body is read.
        var chunked = host.Request(SpoWireProtocol.SessionRoute);
        chunked.Content = new StreamContent(new MemoryStream("{  }"u8.ToArray()));
        chunked.Content.Headers.ContentType = new("application/json");
        chunked.Content.Headers.ContentLength = null;
        Assert.Equal((413, "MaxBodyBytes"), await Limit(host, chunked));
    }

    [Fact]
    public async Task QueryLimitsAtTheirEdgeAndPastThem()
    {
        await using var host = await TestServerHost.StartAsync(o =>
        {
            o.MaxPageSize = 50;
            o.MaxIncludeDepth = 2;
            o.MaxFilterDepth = 3;
            o.MaxFilterNodes = 4;
            o.MaxInItems = 3;
        });

        // The look-ahead row of ToPage: MaxPageSize + 1 passes, one more is refused (card P1.F26.19).
        await AssertEdge(host, Query() with { Take = 51 }, Query() with { Take = 52 }, "MaxPageSize");
        await AssertEdge(host, Query() with { Include = [["A", "B"]] }, Query() with { Include = [["A"], ["A", "B", "C"]] }, "MaxIncludeDepth");
        await AssertEdge(host, Query() with { Filter = Filter("""{"a":{"b":{"c":1}}}""") }, Query() with { Filter = Filter("""{"a":{"b":{"c":{}}}}""") },
            "MaxFilterDepth");
        await AssertEdge(host, Query() with { Filter = Filter("""{"a":{},"b":{},"c":{}}""") }, Query() with { Filter = Filter("""{"a":{},"b":{},"c":{},"d":{}}""") },
            "MaxFilterNodes");
        await AssertEdge(host, Query() with { Filter = Filter("""{"in":[1,2,3]}""") }, Query() with { Filter = Filter("""{"in":[1,2,3,4]}""") }, "MaxInItems");

        var keys = new[] { SpoWireValue.From(1), SpoWireValue.From(2), SpoWireValue.From(3) };
        await Passes(host, host.Request(SpoWireProtocol.ReadRoute, Read(new SpoRemoteRefresh { Entity = MiddleTierModel.InvoiceId, Keys = keys })));
        Assert.Equal((400, "MaxInItems"), await Limit(host, host.Request(SpoWireProtocol.ReadRoute,
            Read(new SpoRemoteRefresh { Entity = MiddleTierModel.InvoiceId, Keys = [.. keys, SpoWireValue.From(4)] }))));
        Assert.Equal((400, "MaxInItems"), await Limit(host, host.Request(SpoWireProtocol.ReadRoute,
            Read(new SpoRemoteLoad { Entity = MiddleTierModel.InvoiceId, Association = "Lines", OwnerKeys = [.. keys, SpoWireValue.From(4)] }))));
    }

    // Card P1.F26.27: a refresh answers a row per key, so its keys are held to the smaller of MaxInItems and MaxPageSize.
    [Fact]
    public async Task RefreshKeysAreBoundedByMaxPageSizeToo()
    {
        await using var host = await TestServerHost.StartAsync(o =>
        {
            o.MaxPageSize = 50;
            o.MaxInItems = 1000;
        });

        SpoWireValue[] Keys(int count) => [.. Enumerable.Range(1, count).Select(i => SpoWireValue.From(i))];
        await Passes(host, host.Request(SpoWireProtocol.ReadRoute, Read(new SpoRemoteRefresh { Entity = MiddleTierModel.InvoiceId, Keys = Keys(50) })));
        Assert.Equal((400, "MaxPageSize"), await Limit(host, host.Request(SpoWireProtocol.ReadRoute,
            Read(new SpoRemoteRefresh { Entity = MiddleTierModel.InvoiceId, Keys = Keys(51) }))));
    }

    [Fact]
    public async Task IncludeSortAndSelectCountsAreBounded()
    {
        // Card P1.F26.37: each list has its own fixed bound (16, 8, 64), whatever MaxInItems says.
        await using var host = await TestServerHost.StartAsync(o => o.MaxInItems = 2);

        var sort = new SpoRemoteSort { Path = [1] };
        await AssertEdge(host, Query() with { Include = [.. Enumerable.Repeat<IReadOnlyList<string>>(["A"], 16)] },
            Query() with { Include = [.. Enumerable.Repeat<IReadOnlyList<string>>(["A"], 17)] }, "MaxIncludePaths");
        await AssertEdge(host, Query() with { Sort = [.. Enumerable.Repeat(sort, 8)] }, Query() with { Sort = [.. Enumerable.Repeat(sort, 9)] }, "MaxSortKeys");
        await AssertEdge(host, Query() with { Select = [.. Enumerable.Repeat<IReadOnlyList<int>>([1], 64)] },
            Query() with { Select = [.. Enumerable.Repeat<IReadOnlyList<int>>([1], 65)] }, "MaxSelectPaths");
    }

    [Fact]
    public async Task ARejectedCallerWithAMalformedBodyGets403NotTheParseError()
    {
        await using var host = await TestServerHost.StartAsync(o => o.UseRequestAuthenticator((_, _, _) => ValueTask.FromResult(false)));
        var ran = Track(host, RemoteRoute.Read);

        var (status, error, _) = await host.SendAsync(host.Request(SpoWireProtocol.ReadRoute, "{ not json"));

        Assert.Equal((403, "SPO1212"), (status, error?.Code));
        Assert.False(ran());
    }

    [Fact]
    public async Task AnIdentityTheMapRefusesWithAMalformedBodyGets403NotTheParseError()
    {
        await using var host = await TestServerHost.StartAsync(o => o.MapIdentity(_ => null));

        var (status, error, _) = await host.SendAsync(host.Request(SpoWireProtocol.ReadRoute, "{ not json"));

        Assert.Equal(403, status);
        Assert.NotEqual("SPO1200", error?.Code);
    }

    [Fact]
    public async Task ARequestBodyThatDecompressesPastMaxBodyBytesIsRefused()
    {
        await using var host = await TestServerHost.StartAsync(o => o.MaxBodyBytes = 1024);

        static HttpRequestMessage Gzipped(TestServerHost host, string json)
        {
            var request = host.Request(SpoWireProtocol.SessionRoute);
            using var packed = new MemoryStream();
            using (var zip = new System.IO.Compression.GZipStream(packed, System.IO.Compression.CompressionLevel.SmallestSize, leaveOpen: true))
                zip.Write(Encoding.UTF8.GetBytes(json));
            request.Content = new ByteArrayContent(packed.ToArray());
            request.Content.Headers.ContentType = new("application/json");
            request.Content.Headers.ContentEncoding.Add("gzip");
            return request;
        }

        // 100 000 spaces pack to a few hundred bytes, far under the Content-Length bound, but are 100 000 bytes once read.
        var bomb = Gzipped(host, "{" + new string(' ', 100_000) + "}");
        Assert.True(bomb.Content!.Headers.ContentLength < 1024);
        Assert.Equal((413, "MaxBodyBytes"), await Limit(host, bomb));
        Assert.Equal(200, (await host.SendAsync(Gzipped(host, "{}"))).Status);
    }

    [Fact]
    public async Task ANegativePageIsMalformed()
    {
        await using var host = await TestServerHost.StartAsync();

        var (status, error, _) = await host.SendAsync(host.Request(SpoWireProtocol.ReadRoute, Read(new SpoRemoteQueryRead { Query = Query() with { Skip = -1 } })));

        Assert.Equal((400, "SPO1200"), (status, error?.Code));
    }

    [Fact]
    public async Task ChangeSetAndCompanyLimitsAtTheirEdgeAndPastThem()
    {
        await using var host = await TestServerHost.StartAsync(o =>
        {
            o.MaxChangeSetEntries = 2;
            o.MaxCompanies = 2;
        });
        SpoRemoteChange Entry() => new SpoChangeDelete { Entity = MiddleTierModel.InvoiceId, Key = SpoWireValue.From(Guid.CreateVersion7()) };

        // At the edge the change set reaches the commit, which finds no row to delete.
        var (atEdge, edgeError, _) = await host.SendAsync(host.Request(SpoWireProtocol.CommitRoute, Commit(Entry(), Entry())));
        Assert.Equal((409, "SPO1021"), (atEdge, edgeError?.Code));
        Assert.Equal((400, "MaxChangeSetEntries"), await Limit(host, host.Request(SpoWireProtocol.CommitRoute, Commit(Entry(), Entry(), Entry()))));

        HttpRequestMessage Selecting(params Guid[] companies)
        {
            var request = host.Request(SpoWireProtocol.SessionRoute, companies: string.Join(',', companies));
            request.Headers.Add("Test-Company", [CompanyA.ToString(), CompanyB.ToString(), CompanyX.ToString()]);
            return request;
        }
        Assert.Equal(200, (await host.SendAsync(Selecting(CompanyA, CompanyB))).Status);
        Assert.Equal((400, "MaxCompanies"), await Limit(host, Selecting(CompanyA, CompanyB, CompanyX)));
    }

    [Fact]
    public async Task ARequestPastTheTimeoutIsCancelledAndTyped()
    {
        await using var host = await TestServerHost.StartAsync(o => o.Timeout = TimeSpan.FromMilliseconds(200));
        host.Operations.Set(RemoteRoute.Read, async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return [];
        });

        var (status, error, _) = await host.SendAsync(host.Request(SpoWireProtocol.ReadRoute, Read(new SpoRemoteQueryRead { Query = Query() })));

        Assert.Equal((504, "SPO1214"), (status, error?.Code));
    }

    [Fact]
    public async Task ATimeoutWhileReadingTheBodyLeavesTheNextQueryUsable()
    {
        const string pauseBody = "Test-Pause-Body";
        using var waitingBody = new WaitingRequestBody();
        await using var host = await TestServerHost.StartAsync(o => o.Timeout = TimeSpan.FromSeconds(2),
            pipeline: app => app.Use(next => http =>
            {
                if (http.Request.Headers.ContainsKey(pauseBody))
                    http.Request.Body = waitingBody;
                return next(http);
            }));

        Guid invoiceId;
        await using (var scope = host.App.Services.CreateAsyncScope())
        {
            var space = scope.ServiceProvider.GetRequiredService<ISpoObjectSpace>();
            var invoice = space.CreateObject<MtInvoice>();
            invoice.Number = "sample invoice";
            await space.CommitChangesAsync();
            invoiceId = invoice.Id;
        }

        var operationRan = Track(host, RemoteRoute.Read);
        var query = Read(new SpoRemoteQueryRead { Query = Query() });
        using var slowRequest = host.Request(SpoWireProtocol.ReadRoute, query);
        slowRequest.Headers.Add(pauseBody, "1");

        var (status, error, _) = await host.SendAsync(slowRequest);

        Assert.Equal((504, "SPO1214"), (status, error?.Code));
        Assert.True(waitingBody.ReadStarted);
        Assert.False(operationRan());

        using var nextRequest = host.Request(SpoWireProtocol.ReadRoute, query);
        var (nextStatus, nextError, answer) = await host.SendAsync(nextRequest);
        Assert.Equal(200, nextStatus);
        Assert.Null(nextError);
        var rows = SpoWireJson.Read(Encoding.UTF8.GetBytes(answer), SpoWireJsonContext.Default.SpoRemoteRows);
        Assert.Equal(invoiceId, (Guid)Assert.Single(rows.Rows).Key.ToClr(SpoWireType.Of(typeof(Guid)))!);
    }

    private sealed class WaitingRequestBody : MemoryStream
    {
        public bool ReadStarted { get; private set; }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            ReadStarted = true;
            // Keep the fixture bounded even if the request forgets to pass its cancellation token.
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).WaitAsync(TimeSpan.FromSeconds(10));
            return 0;
        }
    }

    [Fact]
    public async Task TheRequestObjectSpaceRunsUnderTheMappedIdentityNotTheLayersOwnContext()
    {
        await using var host = await TestServerHost.StartAsync(
            layer: o => o.UseScopeContext(_ => SpoExecutionContext.Create(b => b.UserId = "application")));
        ISpoExecutionContext? seen = null;
        host.Operations.Set(RemoteRoute.Read, (request, _) =>
        {
            seen = request.Http.RequestServices.GetRequiredService<ISpoObjectSpace>().Context;
            return ValueTask.FromResult("{\"rows\":[]}"u8.ToArray());
        });
        var request = host.Request(SpoWireProtocol.ReadRoute, Read(new SpoRemoteQueryRead { Query = Query() }), companies: $"{CompanyB},{CompanyA}");
        request.Headers.Add("Test-Tenant", TenantA.ToString());
        request.Headers.Add("Test-Role", "Sales");
        request.Headers.Add("Test-Company", [CompanyA.ToString(), CompanyB.ToString()]);

        var (status, _, body) = await host.SendAsync(request);

        Assert.Equal(200, status);
        Assert.Equal("{\"rows\":[]}", body);
        Assert.NotNull(seen);
        Assert.Equal(("u1", TenantA, CompanyB), (seen.UserId, seen.TenantId, seen.CurrentCompanyId));
        Assert.Equal(new HashSet<Guid> { CompanyA, CompanyB }, seen.ActiveCompanyIds);
        Assert.Equal(new HashSet<string> { "Sales" }, seen.Roles);
        Assert.False(seen.IsSystem);

        // Outside a middle-tier request the layer's own scope context applies, as before.
        await using var scope = host.App.Services.CreateAsyncScope();
        Assert.Equal("application", scope.ServiceProvider.GetRequiredService<ISpoObjectSpace>().Context.UserId);
    }

    [Fact]
    public async Task AClientDisconnectCancelsTheDatabaseCommand()
    {
        await using var host = await TestServerHost.StartAsync();
        var started = new TaskCompletionSource();
        var outcome = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
        host.Operations.Set(RemoteRoute.Read, async (request, ct) =>
        {
            var space = request.Http.RequestServices.GetRequiredService<ISpoObjectSpace>();
            started.SetResult();
            try
            {
                await Task.Delay(Timeout.Infinite, ct);
            }
            catch (OperationCanceledException)
            {
            }
            try
            {
                // The token is cancelled now: the scope's ObjectSpace refuses to run the database command.
                await Core.Query.SpoQueryableExtensions.ToListAsync(space.Query<MtInvoice>());
                outcome.SetResult(null);
            }
            catch (Exception e)
            {
                outcome.SetResult(e);
            }
            return [];
        });
        using var cancel = new CancellationTokenSource();

        var send = host.Client.SendAsync(host.Request(SpoWireProtocol.ReadRoute, Read(new SpoRemoteQueryRead { Query = Query() })), cancel.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => send);

        var error = await outcome.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.IsAssignableFrom<OperationCanceledException>(error);
    }

    private static Func<bool> Track(TestServerHost host, RemoteRoute route)
    {
        var ran = false;
        var inner = host.Operations.Find(route);
        host.Operations.Set(route, (request, ct) =>
        {
            ran = true;
            return inner is null ? ValueTask.FromResult(Array.Empty<byte>()) : inner(request, ct);
        });
        return () => ran;
    }

    private static SpoRemoteQuery Query() => new() { Entity = MiddleTierModel.InvoiceId };

    private static JsonElement Filter(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static string Read(SpoRemoteRead read) => TestServerHost.Json(read, SpoWireJsonContext.Default.SpoRemoteRead);

    private static string Commit(params SpoRemoteChange[] entries) =>
        TestServerHost.Json(new SpoChangeSet { RequestId = Guid.CreateVersion7(), Entries = entries }, SpoWireJsonContext.Default.SpoChangeSet);

    private static async Task AssertEdge(TestServerHost host, SpoRemoteQuery atEdge, SpoRemoteQuery past, string limit)
    {
        await Passes(host, host.Request(SpoWireProtocol.ReadRoute, Read(new SpoRemoteQueryRead { Query = atEdge })));
        Assert.Equal((400, limit), await Limit(host, host.Request(SpoWireProtocol.ReadRoute, Read(new SpoRemoteQueryRead { Query = past }))));
        await Passes(host, host.Request(SpoWireProtocol.ScalarRoute,
            TestServerHost.Json(new SpoRemoteScalar { Query = atEdge with { Terminal = SpoRemoteTerminal.Count } }, SpoWireJsonContext.Default.SpoRemoteScalar)));
        Assert.Equal((400, limit), await Limit(host, host.Request(SpoWireProtocol.ScalarRoute,
            TestServerHost.Json(new SpoRemoteScalar { Query = past with { Terminal = SpoRemoteTerminal.Count } }, SpoWireJsonContext.Default.SpoRemoteScalar))));
    }

    // At its edge a request is past the limit stage: whatever the later stages say (the edge queries are shapes, not always valid reads), it is not a limit error.
    private static async Task Passes(TestServerHost host, HttpRequestMessage request)
    {
        var (_, error, _) = await host.SendAsync(request);
        Assert.NotEqual("SPO1210", error?.Code);
    }

    private static async Task<(int, string?)> Limit(TestServerHost host, HttpRequestMessage request)
    {
        var (status, error, _) = await host.SendAsync(request);
        Assert.Equal("SPO1210", error?.Code);
        return (status, error?.Limit);
    }
}
