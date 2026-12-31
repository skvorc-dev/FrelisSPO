using System.Text;
using System.Text.Json;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Files;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Files;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Remote;
using Frelis.SPO.MiddleTier;
using Frelis.SPO.MiddleTier.Operations;
using Frelis.SPO.Security;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Frelis.SPO.Tests.MiddleTier;

/// <summary>What a remote caller may not read or delete stays closed on the file, load, include, commit and outcome routes.</summary>
public sealed class RemoteBoundaryTests
{
    private sealed class DenyField(Guid entityId, string fieldName) : ISpoFieldAccess
    {
        public SpoFieldGrant Grant(EntityMetadata entity, PropertyMetadata property, SpoOperation operation, ISpoExecutionContext context) =>
            context.UserId is not null && entity.Id.Value == entityId && property.ClrName == fieldName
                ? SpoFieldGrant.Denied
                : SpoFieldGrant.Granted;
    }

    private static JsonElement FilterJson(SpoFilter filter)
    {
        using var document = JsonDocument.Parse(filter.ToJson());
        return document.RootElement.Clone();
    }

    [Fact]
    public async Task AStoredFileIsDownloadableOnlyInItsOwnTenant()
    {
        var definition = new SpoModelBuilder().AddModule<FpCardModule>().UseTenantMode().UseMiddleTierRequestLog()
            .UseFileStorage<FpStores>(files => files.AddDatabase(FpStores.Main).Default(FpStores.Main)).Define();
        await using var host = await TestServerHost.StartAsync(options => options.Expose<FpCard>().Expose<SpoFile>(),
            definition: definition);
        var tenant = Guid.CreateVersion7();
        var otherTenant = Guid.CreateVersion7();
        const string payload = "private document";
        Guid fileId;
        await using (var scope = host.App.Services.CreateAsyncScope())
        {
            var factory = scope.ServiceProvider.GetRequiredService<ISpoObjectSpaceFactory>();
            await using var seed = factory.CreateObjectSpace(new SpoObjectSpaceOptions
            {
                Context = SpoExecutionContext.Create(context => { context.TenantId = tenant; context.UserId = "u1"; }),
            });
            var card = seed.CreateObject<FpCard>();
            card.Name = "alice";
            await using var content = new MemoryStream(Encoding.UTF8.GetBytes(payload));
            var file = await SpoFile.FromStreamAsync(seed, content, "document.txt");
            card.Scan = file;
            await seed.CommitChangesAsync();
            fileId = file.Id;
        }

        Task<(int Status, SpoWireError? Error, string Body)> DownloadAsync(Guid id, Guid scope)
        {
            var body = TestServerHost.Json(new SpoRemoteFileRequest { Entity = SpoFile.SpoMetadata.Id.Value, Id = id },
                SpoWireJsonContext.Default.SpoRemoteFileRequest);
            return host.SendAsync(host.Request(SpoWireProtocol.FileRoute, body, tenant: scope.ToString("D")));
        }

        var own = await DownloadAsync(fileId, tenant);
        Assert.Equal((200, payload), (own.Status, own.Body));
        var foreign = await DownloadAsync(fileId, otherTenant);
        var missing = await DownloadAsync(Guid.CreateVersion7(), otherTenant);
        Assert.Equal((404, SpoFileStoreException.ContentNotStored), (foreign.Status, foreign.Error?.Code));
        Assert.Equal((missing.Status, missing.Error?.Code), (foreign.Status, foreign.Error?.Code));
    }

    [Fact]
    public async Task AFileInADeniedFieldIsNotDownloaded()
    {
        var definition = new SpoModelBuilder()
            .AddModule<FpCardModule>()
            .UseMiddleTierRequestLog()
            .UseFileStorage<FpStores>(f => f.AddDatabase(FpStores.Main).Default(FpStores.Main))
            .Define();
        await using var host = await TestServerHost.StartAsync(
            o => o.Expose<FpCard>().Expose<SpoFile>(),
            definition: definition,
            layer: o => o.DataLayer.UseFieldAccess(new DenyField(FpCard.SpoMetadata.Id.Value, nameof(FpCard.Scan))));

        Guid cardId;
        Guid fileId;
        await using (var scope = host.App.Services.CreateAsyncScope())
        {
            var seed = scope.ServiceProvider.GetRequiredService<ISpoObjectSpace>();
            var card = seed.CreateObject<FpCard>();
            card.Name = "alice";
            await using var content = new MemoryStream(Encoding.UTF8.GetBytes("TOP-SECRET-SCAN"));
            var scan = await SpoFile.FromStreamAsync(seed, content, "passport.txt");
            card.Scan = scan;
            await seed.CommitChangesAsync();
            cardId = card.Id;
            fileId = scan.Id;
        }

        // A file field has no read guard, so it cannot be withheld alone: every read of the class is refused.
        var (getStatus, getError, _) = await host.SendAsync(host.Request(
            SpoWireProtocol.ReadRoute,
            TestServerHost.Json(new SpoRemoteGet { Entity = FpCard.SpoMetadata.Id.Value, Key = SpoWireValue.From(cardId) }, SpoWireJsonContext.Default.SpoRemoteRead)));
        Assert.Equal((403, "SPO1170"), (getStatus, getError?.Code));

        async Task<(int, string?)> DownloadAsync(Guid id)
        {
            var (status, error, _) = await host.SendAsync(host.Request(
                SpoWireProtocol.FileRoute,
                TestServerHost.Json(new SpoRemoteFileRequest { Entity = SpoFile.SpoMetadata.Id.Value, Id = id }, SpoWireJsonContext.Default.SpoRemoteFileRequest)));
            return (status, error?.Code);
        }
        Assert.NotEqual(200, (await DownloadAsync(fileId)).Item1);
    }

    [Fact]
    public async Task ACollectionByADeniedReferenceIsRefusedAsAFilterOnItIs()
    {
        await using var host = await TestServerHost.StartAsync(
            layer: o => o.DataLayer.UseFieldAccess(new DenyField(MtSaleLine.SpoMetadata.Id.Value, nameof(MtSaleLine.Sale))));

        Guid saleAId;
        await using (var scope = host.App.Services.CreateAsyncScope())
        {
            var seed = scope.ServiceProvider.GetRequiredService<ISpoObjectSpace>();
            var saleA = seed.CreateObject<MtSale>();
            saleA.Name = "A";
            var lineA = seed.CreateObject<MtSaleLine>();
            lineA.Product = "secret-for-A";
            lineA.Sale = saleA;

            var saleB = seed.CreateObject<MtSale>();
            saleB.Name = "B";
            var lineB = seed.CreateObject<MtSaleLine>();
            lineB.Product = "other-for-B";
            lineB.Sale = saleB;

            await seed.CommitChangesAsync();
            saleAId = saleA.Id;
        }

        // A reference has no read guard: denying it closes every read of the class, the ones that go through the parent too.
        var (directStatus, directError, _) = await host.SendAsync(host.Request(
            SpoWireProtocol.ReadRoute,
            TestServerHost.Json(new SpoRemoteQueryRead
            {
                Query = new SpoRemoteQuery
                {
                    Entity = MiddleTierModel.SaleLineId,
                    Filter = FilterJson(SpoFilter.FromLambda<MtSaleLine>(l => l.Sale!.Id == saleAId)),
                },
            }, SpoWireJsonContext.Default.SpoRemoteRead)));
        Assert.Equal((403, "SPO1170"), (directStatus, directError?.Code));

        var (loadStatus, loadError, _) = await host.SendAsync(host.Request(
            SpoWireProtocol.ReadRoute,
            TestServerHost.Json(new SpoRemoteLoad
            {
                Entity = MiddleTierModel.SaleId,
                Association = "Lines",
                OwnerKeys = [SpoWireValue.From(saleAId)],
            }, SpoWireJsonContext.Default.SpoRemoteRead)));
        Assert.Equal((403, "SPO1170"), (loadStatus, loadError?.Code));

        var (incStatus, incError, _) = await host.SendAsync(host.Request(
            SpoWireProtocol.ReadRoute,
            TestServerHost.Json(new SpoRemoteQueryRead
            {
                Query = new SpoRemoteQuery
                {
                    Entity = MiddleTierModel.SaleId,
                    Filter = FilterJson(SpoFilter.FromLambda<MtSale>(s => s.Name == "A")),
                    Include = [["Lines"]],
                },
            }, SpoWireJsonContext.Default.SpoRemoteRead)));
        Assert.Equal((403, "SPO1170"), (incStatus, incError?.Code));
    }

    [Fact]
    public async Task ClearingAFileFieldNeedsDeleteOnTheFileClass()
    {
        var definition = new SpoModelBuilder()
            .AddModule<FpCardModule>()
            .UseMiddleTierRequestLog()
            .UseFileStorage<FpStores>(f => f.AddDatabase(FpStores.Main).Default(FpStores.Main))
            .Define();
        await using var host = await TestServerHost.StartAsync(
            o => o.Expose<FpCard>(SpoRemoteAccess.Read | SpoRemoteAccess.Update)
                  .Expose<SpoFile>(SpoRemoteAccess.Read),
            definition: definition);

        Guid cardId;
        Guid fileId;
        await using (var scope = host.App.Services.CreateAsyncScope())
        {
            var seed = scope.ServiceProvider.GetRequiredService<ISpoObjectSpace>();
            var card = seed.CreateObject<FpCard>();
            card.Name = "protected-card";
            await using var content = new MemoryStream(Encoding.UTF8.GetBytes("important-doc"));
            var scan = await SpoFile.FromStreamAsync(seed, content, "doc.txt");
            card.Scan = scan;
            await seed.CommitChangesAsync();
            cardId = card.Id;
            fileId = scan.Id;
        }

        // Direct delete of SpoFile is refused with 403 SPO1215 (NotExposed).
        var directDelete = new SpoChangeSet
        {
            RequestId = Guid.CreateVersion7(),
            Entries = [new SpoChangeDelete { Entity = SpoFile.SpoMetadata.Id.Value, Key = SpoWireValue.From(fileId), Version = 1 }],
        };
        var (delStatus, delError, _) = await host.SendAsync(host.Request(
            SpoWireProtocol.CommitRoute,
            TestServerHost.Json(directDelete, SpoWireJsonContext.Default.SpoChangeSet)));
        Assert.Equal((403, "SPO1215"), (delStatus, delError?.Code));

        // Clearing the field deletes the file, so it is refused in the same way.
        var clearRef = new SpoChangeSet
        {
            RequestId = Guid.CreateVersion7(),
            Entries =
            [
                new SpoChangeUpdate
                {
                    Entity = FpCard.SpoMetadata.Id.Value,
                    Key = SpoWireValue.From(cardId),
                    Version = 1,
                    Fields = [new SpoWireField(2, SpoWireValue.Null)],
                },
            ],
        };
        var (updStatus, updError, _) = await host.SendAsync(host.Request(
            SpoWireProtocol.CommitRoute,
            TestServerHost.Json(clearRef, SpoWireJsonContext.Default.SpoChangeSet)));
        Assert.Equal((403, "SPO1215"), (updStatus, updError?.Code));

        await using (var verify = host.App.Services.CreateAsyncScope())
        {
            var check = verify.ServiceProvider.GetRequiredService<ISpoObjectSpace>();
            Assert.NotNull(await check.GetObjectByKeyAsync<SpoFile>(fileId));
        }
    }

    [Fact]
    public async Task AnOutcomeWhoseMarkerMayBeGoneIsRefusedInsteadOfVoided()
    {
        var start = DateTimeOffset.UtcNow;
        await using var host = await TestServerHost.StartAsync();

        async Task<(int, string?)> OutcomeAsync(Guid id)
        {
            var (status, error, _) = await host.SendAsync(host.Request(
                SpoWireProtocol.OutcomeRoute,
                TestServerHost.Json(new SpoRemoteOutcomeRequest { RequestId = id }, SpoWireJsonContext.Default.SpoRemoteOutcomeRequest)));
            return (status, error?.Code);
        }

        // Older than the retention: a commit with this id may have been made, and its marker purged.
        Assert.Equal((400, "SPO1239"), await OutcomeAsync(Guid.CreateVersion7(start.AddHours(-25))));
        // Younger: no marker means it was not made, and the void marker keeps it so.
        Assert.Equal((200, null), await OutcomeAsync(Guid.CreateVersion7(start.AddHours(-23))));
    }

    [Fact]
    public async Task ARepeatedCommitOfACallerWhoMayNotReadTheClassIsAnsweredAsHidden()
    {
        var definition = new SpoModelBuilder()
            .AddModule<MiddleTierModule>()
            .UseMiddleTierRequestLog()
            .UseSecurity(o => o
                .ExternalIdentity()
                .Roles(r => r.Add("CreatorOnly").Allow<MtOrder>(SpoOperations.Create)))
            .Define();

        await using var host = await TestServerHost.StartAsync(
            configure: o =>
            {
                o.MapIdentity(p => new SpoRemoteIdentity
                {
                    UserId = p.Identity?.Name ?? "alice",
                    Roles = ["CreatorOnly"],
                });
                o.Expose<MtOrder>(SpoRemoteAccess.Create);
            },
            definition: definition,
            layer: o => o.AllowSystemObjectSpace = true,
            services: s => s.AddSpoSecurity());

        await host.App.Services.GetRequiredService<ISpoSecurity>().SeedRolesAsync(null);

        var requestId = Guid.CreateVersion7();
        var commit = new SpoChangeSet
        {
            RequestId = requestId,
            Entries =
            [
                new SpoChangeInsert
                {
                    Entity = MiddleTierModel.OrderId,
                    Key = SpoWireValue.From(Guid.CreateVersion7()),
                    Fields = [new SpoWireField(1, SpoWireValue.From("created-blind"))],
                },
            ],
        };
        var body = TestServerHost.Json(commit, SpoWireJsonContext.Default.SpoChangeSet);

        var (firstStatus, _, firstBody) = await host.SendAsync(host.Request(SpoWireProtocol.CommitRoute, body));
        Assert.Equal(200, firstStatus);
        var firstAnswer = SpoWireJson.Read(Encoding.UTF8.GetBytes(firstBody), SpoWireJsonContext.Default.SpoRemoteCommitAnswer);
        Assert.Equal(SpoRemoteEntryStatus.SavedHidden, Assert.Single(firstAnswer.Entries).Status);

        // The repeat gets the same answer, and so does the question for the outcome.
        var (retryStatus, _, retryBody) = await host.SendAsync(host.Request(SpoWireProtocol.CommitRoute, body));
        Assert.Equal(200, retryStatus);
        Assert.Equal(SpoRemoteEntryStatus.SavedHidden, Assert.Single(SpoWireJson.Read(Encoding.UTF8.GetBytes(retryBody), SpoWireJsonContext.Default.SpoRemoteCommitAnswer).Entries).Status);

        var (outcomeStatus, _, outcomeBody) = await host.SendAsync(host.Request(
            SpoWireProtocol.OutcomeRoute,
            TestServerHost.Json(new SpoRemoteOutcomeRequest { RequestId = requestId }, SpoWireJsonContext.Default.SpoRemoteOutcomeRequest)));
        Assert.Equal(200, outcomeStatus);
        var outcome = SpoWireJson.Read(Encoding.UTF8.GetBytes(outcomeBody), SpoWireJsonContext.Default.SpoRemoteOutcome);
        Assert.Equal(SpoRemoteOutcomeStatus.Committed, outcome.Status);
        Assert.Equal(SpoRemoteEntryStatus.SavedHidden, Assert.Single(outcome.Entries!).Status);
    }
}
