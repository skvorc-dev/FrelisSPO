using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Frelis.SPO.Core.Remote;
using Frelis.SPO.MiddleTier;
using Frelis.SPO.MiddleTier.Client;
using Xunit;

namespace Frelis.SPO.Tests.MiddleTier.Client;

/// <summary>Client permission snapshot caching, version-header invalidation, and allowlist-only server behavior (card P1.F14.16).</summary>
public sealed class PermissionSnapshotTests
{
    [Fact]
    public async Task AllowlistOnlyServerAnswersExposedOperationsAndHidesUnexposedClasses()
    {
        await using var host = await ClientHost.StartAsync(o =>
        {
            o.Expose<ClInvoice>(SpoRemoteAccess.Read | SpoRemoteAccess.Search);
            o.Expose<ClOrder>(SpoRemoteAccess.Read | SpoRemoteAccess.Create | SpoRemoteAccess.Update);
        });
        await using var client = ClientHost.Client(host.Server);
        using var scope = client.CreateScope();
        var factory = scope.ServiceProvider.GetRequiredService<SpoMiddleTierObjectSpaceFactory>();

        var snapshot = await factory.GetPermissionsAsync();
        Assert.Equal(0, snapshot.SecurityVersion);
        Assert.Empty(snapshot.NamedOperations);

        var invoice = snapshot.For<ClInvoice>();
        Assert.NotNull(invoice);
        Assert.Equal(SpoPermissionGrant.AllRows, invoice.Read);
        Assert.Equal(SpoPermissionGrant.AllRows, invoice.Search);
        Assert.Equal(SpoPermissionGrant.Denied, invoice.Create);
        Assert.Equal(SpoPermissionGrant.Denied, invoice.Update);
        Assert.Equal(SpoPermissionGrant.Denied, invoice.Delete);

        var order = snapshot.For<ClOrder>();
        Assert.NotNull(order);
        Assert.Equal(SpoPermissionGrant.AllRows, order.Read);
        Assert.Equal(SpoPermissionGrant.AllRows, order.Create);
        Assert.Equal(SpoPermissionGrant.AllRows, order.Update);
        Assert.Equal(SpoPermissionGrant.Denied, order.Delete);
        Assert.Equal(SpoPermissionGrant.Denied, order.Search);

        // Unexposed class never appears.
        Assert.Null(snapshot.For<ClHidden>());
    }

    // A locked caller's status read of its own marker is answered with a status-only receipt that has no security version; the client treats it as
    // "no session" and drops the permission snapshot and the session items, as it does on a 403.
    [Fact]
    public async Task AStatusOnlyReceiptDropsTheCachedPermissionSnapshotAndSessionItems()
    {
        await using var host = await ClientHost.StartAsync(o => o.Expose<ClInvoice>(SpoRemoteAccess.Read));
        var handler = new ScriptedHandler(host.Server);
        await using var client = ClientHost.Client(handler);
        using var scope = client.CreateScope();
        var factory = scope.ServiceProvider.GetRequiredService<SpoMiddleTierObjectSpaceFactory>();
        var statusOnly = SpoWireJson.Write(new SpoRemoteOutcome { Status = SpoRemoteOutcomeStatus.Committed }, SpoWireJsonContext.Default.SpoRemoteOutcome);

        await factory.GetPermissionsAsync();
        await using (await factory.CreateObjectSpaceAsync()) { }
        await factory.GetPermissionsAsync();
        await using (await factory.CreateObjectSpaceAsync()) { }
        Assert.Equal(1, handler.Count("permissions"));
        Assert.Equal(1, handler.Count("session")); // both are served from the caches

        handler.Before = (route, _, _) => ValueTask.FromResult(route != "outcome" ? null : new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(statusOnly) { Headers = { ContentType = new("application/json") } },
        });
        Assert.Equal(SpoCommitOutcome.Committed, await factory.GetCommitOutcomeAsync(Guid.CreateVersion7()));
        handler.Before = null;

        await factory.GetPermissionsAsync();
        await using (await factory.CreateObjectSpaceAsync()) { }
        Assert.Equal(2, handler.Count("permissions"));
        Assert.Equal(2, handler.Count("session"));
    }

    [Fact]
    public async Task ClientCachesSnapshotAndRefreshesOnNewerVersionHeaderCompanyOrTokenChange()
    {
        var companyA = Guid.CreateVersion7();
        var companyB = Guid.CreateVersion7();
        var currentToken = "alice";
        var permissionCalls = 0;
        var serverVersion = 1L;
        var deleteGrant = "denied";
        var admin = false;
        var invoiceId = ClInvoice.SpoMetadata.Id.Value;
        var numberField = ClInvoice.SpoMetadata.Properties.Single(p => p.ClrName == nameof(ClInvoice.Number)).Number;

        using var handler = new StubHandler(req =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (path.EndsWith("/v1/permissions", StringComparison.Ordinal))
            {
                permissionCalls++;
                var json = JsonSerializer.Serialize(new
                {
                    securityVersion = serverVersion,
                    administrative = admin,
                    entities = new[]
                    {
                        new
                        {
                            entity = invoiceId,
                            read = "someRows",
                            create = "allRows",
                            update = "someRows",
                            delete = deleteGrant,
                            search = "denied",
                            protectedFields = new[]
                            {
                                new { field = numberField, readDenied = false, writeDenied = true },
                            },
                        },
                    },
                    operations = new[] { "invoices.post" },
                });
                return JsonResponse(json, serverVersion);
            }
            if (path.EndsWith("/v1/session", StringComparison.Ordinal))
            {
                var companies = req.Headers.TryGetValues(SpoWireProtocol.CompaniesHeader, out var vals)
                    ? SpoWireProtocol.ParseCompanies(vals.FirstOrDefault(), 16)
                    : [];
                var sessionJson = JsonSerializer.Serialize(new
                {
                    userId = currentToken,
                    roles = Array.Empty<string>(),
                    tenantId = (Guid?)null,
                    allowedCompanyIds = new[] { companyA, companyB },
                    companyIds = companies,
                    limits = new
                    {
                        maxBodyBytes = 1_048_576L,
                        maxChangeSetEntries = 100,
                        maxFilterDepth = 16,
                        maxFilterNodes = 128,
                        maxInItems = 100,
                        maxChangeSetFields = 64,
                        maxFilterLiteralLength = 4096,
                        maxPageSize = 500,
                        maxIncludeDepth = 4,
                        timeoutSeconds = 30,
                    },
                });
                return JsonResponse(sessionJson, serverVersion);
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        await using var client = ClientHost.Client(handler, o =>
        {
            o.AccessToken = (_, _) => ValueTask.FromResult<string?>(currentToken);
            o.AccessTokenSync = _ => currentToken;
        });
        using var scope = client.CreateScope();
        var factory = scope.ServiceProvider.GetRequiredService<SpoMiddleTierObjectSpaceFactory>();

        var first = await factory.GetPermissionsAsync([companyA]);
        Assert.Equal(1, permissionCalls);
        Assert.Equal(1, first.SecurityVersion);
        Assert.Equal([companyA], first.CompanyIds);
        var inv = first.For<ClInvoice>();
        Assert.NotNull(inv);
        Assert.Equal(SpoPermissionGrant.SomeRows, inv.Read);
        Assert.Equal(SpoPermissionGrant.AllRows, inv.Create);
        Assert.Equal(SpoPermissionGrant.SomeRows, inv.Update);
        Assert.Equal(SpoPermissionGrant.Denied, inv.Delete);
        Assert.Equal(SpoPermissionGrant.Denied, inv.Search);
        Assert.True(inv.CanReadField(nameof(ClInvoice.Number)));
        Assert.False(inv.CanWriteField(nameof(ClInvoice.Number)));
        Assert.True(first.HasOperation("invoices.post"));
        Assert.False(first.HasOperation("invoices.void"));
        Assert.Null(first.For<ClOrder>());

        // Repeated call for same token and company is served from cache.
        var cached = await factory.GetPermissionsAsync([companyA]);
        Assert.Equal(1, permissionCalls);
        Assert.Same(first, cached);

        // Server bumps security version; another route carries Spo-Security-Version: 2 -> cache is dropped.
        serverVersion = 2;
        deleteGrant = "allRows";
        await using (await factory.CreateObjectSpaceAsync())
        {
        }

        var refreshed = await factory.GetPermissionsAsync([companyA]);
        Assert.Equal(2, permissionCalls);
        Assert.Equal(2, refreshed.SecurityVersion);
        Assert.Equal(SpoPermissionGrant.AllRows, refreshed.For<ClInvoice>()!.Delete);

        // Switching company drops cache.
        var otherCompany = await factory.GetPermissionsAsync([companyB]);
        Assert.Equal(3, permissionCalls);
        Assert.Equal([companyB], otherCompany.CompanyIds);

        // Switching token drops cache; administrative user holds every valid operation name, never invalid ones.
        currentToken = "admin";
        admin = true;
        var adminSnap = await factory.GetPermissionsAsync([companyB]);
        Assert.Equal(4, permissionCalls);
        Assert.True(adminSnap.HasOperation("anything.valid"));
        Assert.False(adminSnap.HasOperation("INVALID SPACE!"));
        Assert.False(adminSnap.HasOperation(""));
    }

    private static HttpResponseMessage JsonResponse(string json, long securityVersion)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, SpoWireProtocol.MediaType),
        };
        response.Headers.Add(SpoWireProtocol.SecurityVersionHeader, securityVersion.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return response;
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}
