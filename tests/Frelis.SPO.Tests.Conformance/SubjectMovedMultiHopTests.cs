using System.Text;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// Multi-hop <c>SubjectMoved</c> re-sealing when a middle reference changes (D-93, card P1.F16.8).
/// </summary>
public abstract class SubjectMovedMultiHopTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly byte[] RootKey = [.. Enumerable.Range(41, 32).Select(i => (byte)i)];

    private sealed class FixedRoot : ISpoTenantKeyProvider
    {
        public byte[]? GetRootKey(Guid tenantId) => (byte[])RootKey.Clone();

        public ValueTask<byte[]?> GetRootKeyAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<byte[]?>((byte[])RootKey.Clone());
    }

    private ISpoObjectSpaceFactory BuildFactory(bool subjectRequired = true)
    {
        var builder = new SpoModelBuilder()
            .AddModule<MhModule>()
            .UsePersonalData(o => o.SubjectRequired(subjectRequired));
        var definition = builder.Define();

        var provider = NewProvider();
        var cs = provider.HasConnectionSource ? null : Db.ConnectionString;
        return SpoDataLayers.Create(layers => layers.Default(definition, provider, cs, o =>
        {
            o.AllowSystemObjectSpace = true;
            o.UseTenantKeys(new FixedRoot(), TimeSpan.FromMinutes(5), TimeSpan.FromSeconds(10));
        }));
    }

    private static async Task<string> ExportJsonAsync(SpoSubjectExport export)
    {
        using var ms = new MemoryStream();
        await export.WriteJsonAsync(ms);
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    [ConformanceFact]
    public async Task TwoHopMiddleReferenceMoveResealsDownstreamAndExportIncludesIt()
    {
        using var factory = BuildFactory();
        Guid aliceId, bobId, orderId, shipmentId;
        long versionBefore;

        await using (var space = factory.CreateSystemObjectSpace("seed"))
        {
            var alice = space.CreateObject<MhCustomer>();
            alice.Name = "Alice";
            alice.Email = "alice@example.test";

            var bob = space.CreateObject<MhCustomer>();
            bob.Name = "Bob";
            bob.Email = "bob@example.test";

            var order = space.CreateObject<MhOrder>();
            order.Customer = alice;
            order.OrderNote = "Order-1";

            var shipment = space.CreateObject<MhShipment>();
            shipment.Order = order;
            shipment.DeliveryAddress = "2-HOP-ADDR-SECRET";
            shipment.RetainedRef = "RETAINED-REF-1";
            shipment.HiddenSecret = "EXPORT-EXCLUDED-SECRET";

            await space.CommitChangesAsync();
            aliceId = alice.Id;
            bobId = bob.Id;
            orderId = order.Id;
            shipmentId = shipment.Id;
            versionBefore = shipment.Version;
        }

        // Move the middle hop (Order.Customer: Alice -> Bob) without touching Shipment.
        await using (var moveSpace = factory.CreateSystemObjectSpace("move-2hop"))
        {
            var order = await moveSpace.GetObjectByKeyAsync<MhOrder>(orderId);
            var bob = await moveSpace.GetObjectByKeyAsync<MhCustomer>(bobId);
            order!.Customer = bob;
            await moveSpace.CommitChangesAsync();
        }

        // Verify Shipment's version did not bump.
        await using (var checkVersion = factory.CreateSystemObjectSpace("check-ver"))
        {
            var shipment = await checkVersion.GetObjectByKeyAsync<MhShipment>(shipmentId);
            Assert.Equal(versionBefore, shipment!.Version);
            Assert.Equal("2-HOP-ADDR-SECRET", shipment.DeliveryAddress);
            Assert.Equal("EXPORT-EXCLUDED-SECRET", shipment.HiddenSecret);
            Assert.Equal("RETAINED-REF-1", shipment.RetainedRef);
        }

        // Destroy Alice's key: moved 2-hop values (including ExportExclude) must still be readable under Bob's key.
        await using (var destroyAlice = factory.CreateSystemObjectSpace("destroy-alice"))
        {
            var alice = await destroyAlice.GetObjectByKeyAsync<MhCustomer>(aliceId);
            await destroyAlice.PersonalData.DestroySubjectKeyAsync(alice!, "erase-alice");
        }

        await using (var readAfterAliceDestroyed = factory.CreateSystemObjectSpace("read-after-alice"))
        {
            var shipment = await readAfterAliceDestroyed.GetObjectByKeyAsync<MhShipment>(shipmentId);
            Assert.False(readAfterAliceDestroyed.IsErased(shipment!, nameof(MhShipment.DeliveryAddress)));
            Assert.False(readAfterAliceDestroyed.IsErased(shipment!, nameof(MhShipment.HiddenSecret)));
            Assert.Equal("2-HOP-ADDR-SECRET", shipment!.DeliveryAddress);
            Assert.Equal("EXPORT-EXCLUDED-SECRET", shipment.HiddenSecret);
            Assert.Equal("RETAINED-REF-1", shipment.RetainedRef);
        }

        // Export Bob: includes DeliveryAddress (and omits HiddenSecret because ExportExclude = true).
        await using (var exportSpace = factory.CreateSystemObjectSpace("export-bob"))
        {
            var export = await exportSpace.PersonalData.ExportSubjectAsync<MhCustomer>(new SpoKeyValue(bobId));
            var json = await ExportJsonAsync(export);
            Assert.Contains("2-HOP-ADDR-SECRET", json, StringComparison.Ordinal);
            Assert.DoesNotContain("EXPORT-EXCLUDED-SECRET", json, StringComparison.Ordinal);
        }

        // Destroy Bob's key: moved 2-hop non-retained values must now be erased (no readable values left); retained stays readable.
        await using (var destroyBob = factory.CreateSystemObjectSpace("destroy-bob"))
        {
            var bob = await destroyBob.GetObjectByKeyAsync<MhCustomer>(bobId);
            await destroyBob.PersonalData.DestroySubjectKeyAsync(bob!, "erase-bob");
        }

        await using (var readAfterBobDestroyed = factory.CreateSystemObjectSpace("read-after-bob"))
        {
            var shipment = await readAfterBobDestroyed.GetObjectByKeyAsync<MhShipment>(shipmentId);
            Assert.True(readAfterBobDestroyed.IsErased(shipment!, nameof(MhShipment.DeliveryAddress)));
            Assert.True(readAfterBobDestroyed.IsErased(shipment!, nameof(MhShipment.HiddenSecret)));
            Assert.False(readAfterBobDestroyed.IsErased(shipment!, nameof(MhShipment.RetainedRef)));
            Assert.Equal("RETAINED-REF-1", shipment!.RetainedRef);
        }
    }

    [ConformanceFact]
    public async Task ThreeHopMiddleReferenceMoveAtBothHopsResealsLeafInSameCommit()
    {
        using var factory = BuildFactory();
        Guid aliceId, bobId, charlieId, orderAId, orderCId, shipmentId, packageId;

        await using (var space = factory.CreateSystemObjectSpace("seed"))
        {
            var alice = space.CreateObject<MhCustomer>();
            alice.Name = "Alice";
            alice.Email = "alice@example.test";

            var bob = space.CreateObject<MhCustomer>();
            bob.Name = "Bob";
            bob.Email = "bob@example.test";

            var charlie = space.CreateObject<MhCustomer>();
            charlie.Name = "Charlie";
            charlie.Email = "charlie@example.test";

            var orderA = space.CreateObject<MhOrder>();
            orderA.Customer = alice;

            var orderC = space.CreateObject<MhOrder>();
            orderC.Customer = charlie;

            var shipment = space.CreateObject<MhShipment>();
            shipment.Order = orderA;
            shipment.DeliveryAddress = "SHIP-ADDR";

            var pkg = space.CreateObject<MhPackage>();
            pkg.Shipment = shipment;
            pkg.RecipientLabel = "3-HOP-LABEL-SECRET";

            await space.CommitChangesAsync();
            aliceId = alice.Id;
            bobId = bob.Id;
            charlieId = charlie.Id;
            orderAId = orderA.Id;
            orderCId = orderC.Id;
            shipmentId = shipment.Id;
            packageId = pkg.Id;
        }

        // Hop 2 change (async): OrderA.Customer = Bob -> re-seals Shipment (2 hops) and Package (3 hops).
        await using (var moveHop2 = factory.CreateSystemObjectSpace("move-hop2"))
        {
            var orderA = await moveHop2.GetObjectByKeyAsync<MhOrder>(orderAId);
            var bob = await moveHop2.GetObjectByKeyAsync<MhCustomer>(bobId);
            orderA!.Customer = bob;
            await moveHop2.CommitChangesAsync();
        }

        // Destroy Alice's key: 3-hop Package.RecipientLabel must remain readable.
        await using (var destroyAlice = factory.CreateSystemObjectSpace("destroy-alice"))
        {
            var alice = await destroyAlice.GetObjectByKeyAsync<MhCustomer>(aliceId);
            await destroyAlice.PersonalData.DestroySubjectKeyAsync(alice!, "erase-alice");
        }

        await using (var exportBob = factory.CreateSystemObjectSpace("export-bob"))
        {
            var export = await exportBob.PersonalData.ExportSubjectAsync<MhCustomer>(new SpoKeyValue(bobId));
            var json = await ExportJsonAsync(export);
            Assert.Contains("3-HOP-LABEL-SECRET", json, StringComparison.Ordinal);
        }

        // Hop 1 change (sync CommitChanges): Shipment.Order = OrderC (Charlie) -> re-seals Package (3 hops) under Charlie's key.
        using (var moveHop1 = factory.CreateSystemObjectSpace("move-hop1-sync"))
        {
            var shipment = moveHop1.GetObjectByKey<MhShipment>(shipmentId);
            var orderC = moveHop1.GetObjectByKey<MhOrder>(orderCId);
            shipment!.Order = orderC;
            moveHop1.CommitChanges();
        }

        // Destroy Bob's key: Package.RecipientLabel must still be readable under Charlie's key.
        await using (var destroyBob = factory.CreateSystemObjectSpace("destroy-bob"))
        {
            var bob = await destroyBob.GetObjectByKeyAsync<MhCustomer>(bobId);
            await destroyBob.PersonalData.DestroySubjectKeyAsync(bob!, "erase-bob");
        }

        await using (var readPkg = factory.CreateSystemObjectSpace("read-pkg"))
        {
            var pkg = await readPkg.GetObjectByKeyAsync<MhPackage>(packageId);
            Assert.False(readPkg.IsErased(pkg!, nameof(MhPackage.RecipientLabel)));
            Assert.Equal("3-HOP-LABEL-SECRET", pkg!.RecipientLabel);
        }

        await using (var exportCharlie = factory.CreateSystemObjectSpace("export-charlie"))
        {
            var export = await exportCharlie.PersonalData.ExportSubjectAsync<MhCustomer>(new SpoKeyValue(charlieId));
            var json = await ExportJsonAsync(export);
            Assert.Contains("3-HOP-LABEL-SECRET", json, StringComparison.Ordinal);
        }

        // Destroy Charlie's key: Package.RecipientLabel must now be erased.
        await using (var destroyCharlie = factory.CreateSystemObjectSpace("destroy-charlie"))
        {
            var charlie = await destroyCharlie.GetObjectByKeyAsync<MhCustomer>(charlieId);
            await destroyCharlie.PersonalData.DestroySubjectKeyAsync(charlie!, "erase-charlie");
        }

        await using (var verifyErased = factory.CreateSystemObjectSpace("verify-erased"))
        {
            var pkg = await verifyErased.GetObjectByKeyAsync<MhPackage>(packageId);
            Assert.True(verifyErased.IsErased(pkg!, nameof(MhPackage.RecipientLabel)));
        }
    }

    [ConformanceFact]
    public async Task CycleGuardHandlesCyclicReferenceGraphWithoutLooping()
    {
        using var factory = BuildFactory();
        Guid aliceId, bobId, cycleAId, cycleBId;

        await using (var space = factory.CreateSystemObjectSpace("seed-cycle"))
        {
            var alice = space.CreateObject<MhCustomer>();
            alice.Name = "Alice";
            alice.Email = "alice@example.test";

            var bob = space.CreateObject<MhCustomer>();
            bob.Name = "Bob";
            bob.Email = "bob@example.test";

            var a = space.CreateObject<MhCycleA>();
            var b = space.CreateObject<MhCycleB>();

            b.Customer = alice;
            a.Next = b;
            b.Back = a;
            a.Secret = "CYCLE-AB-SECRET";

            await space.CommitChangesAsync();
            aliceId = alice.Id;
            bobId = bob.Id;
            cycleAId = a.Id;
            cycleBId = b.Id;
        }

        // Move Customer on the cyclic B node without touching A; cycle guard must terminate and re-seal A.Secret under Bob.
        await using (var moveSpace = factory.CreateSystemObjectSpace("move-cycle"))
        {
            var bob = await moveSpace.GetObjectByKeyAsync<MhCustomer>(bobId);
            var b = await moveSpace.GetObjectByKeyAsync<MhCycleB>(cycleBId);
            b!.Customer = bob;
            await moveSpace.CommitChangesAsync();
        }

        // Destroy Alice's key: A.Secret must remain readable under Bob's key.
        await using (var destroyAlice = factory.CreateSystemObjectSpace("destroy-alice"))
        {
            var alice = await destroyAlice.GetObjectByKeyAsync<MhCustomer>(aliceId);
            await destroyAlice.PersonalData.DestroySubjectKeyAsync(alice!, "erase-alice");
        }

        await using (var readSpace = factory.CreateSystemObjectSpace("read-cycle"))
        {
            var a = await readSpace.GetObjectByKeyAsync<MhCycleA>(cycleAId);
            Assert.False(readSpace.IsErased(a!, nameof(MhCycleA.Secret)));
            Assert.Equal("CYCLE-AB-SECRET", a!.Secret);
        }

        await using (var exportBob = factory.CreateSystemObjectSpace("export-bob"))
        {
            var export = await exportBob.PersonalData.ExportSubjectAsync<MhCustomer>(new SpoKeyValue(bobId));
            var json = await ExportJsonAsync(export);
            Assert.Contains("CYCLE-AB-SECRET", json, StringComparison.Ordinal);
        }
    }

    [ConformanceFact]
    public async Task ClearingMiddleReferenceWithSubjectRequiredFailsClosedAndRollsBack()
    {
        using var factory = BuildFactory(subjectRequired: true);
        Guid aliceId, orderId, shipmentId;

        await using (var space = factory.CreateSystemObjectSpace("seed"))
        {
            var alice = space.CreateObject<MhCustomer>();
            alice.Name = "Alice";
            alice.Email = "alice@example.test";

            var order = space.CreateObject<MhOrder>();
            order.Customer = alice;

            var shipment = space.CreateObject<MhShipment>();
            shipment.Order = order;
            shipment.DeliveryAddress = "REQUIRES-SUBJECT";

            await space.CommitChangesAsync();
            aliceId = alice.Id;
            orderId = order.Id;
            shipmentId = shipment.Id;
        }

        await using (var clearSpace = factory.CreateSystemObjectSpace("clear-middle"))
        {
            var order = await clearSpace.GetObjectByKeyAsync<MhOrder>(orderId);
            order!.Customer = null;
            var ex = await Assert.ThrowsAsync<SpoObjectSpaceException>(() => clearSpace.CommitChangesAsync());
            Assert.Equal(SpoObjectSpaceException.SubjectMissing, ex.Code);
        }

        // Verify rollback: Order.Customer is still Alice and Shipment is untouched.
        await using (var checkSpace = factory.CreateSystemObjectSpace("check-rollback"))
        {
            var order = await checkSpace.GetObjectByKeyAsync<MhOrder>(orderId);
            Assert.Equal(aliceId, order!.Customer?.Id);
            var shipment = await checkSpace.GetObjectByKeyAsync<MhShipment>(shipmentId);
            Assert.Equal("REQUIRES-SUBJECT", shipment!.DeliveryAddress);
        }
    }

    [ConformanceFact]
    public async Task AlreadyErasedDownstreamValueIsNotOverwrittenOnMiddleMove()
    {
        using var factory = BuildFactory();
        Guid aliceId, bobId, orderId, shipmentId;

        await using (var space = factory.CreateSystemObjectSpace("seed"))
        {
            var alice = space.CreateObject<MhCustomer>();
            alice.Name = "Alice";
            alice.Email = "alice@example.test";

            var bob = space.CreateObject<MhCustomer>();
            bob.Name = "Bob";
            bob.Email = "bob@example.test";

            var order = space.CreateObject<MhOrder>();
            order.Customer = alice;

            var shipment = space.CreateObject<MhShipment>();
            shipment.Order = order;
            shipment.DeliveryAddress = "TO-BE-ERASED";

            await space.CommitChangesAsync();
            aliceId = alice.Id;
            bobId = bob.Id;
            orderId = order.Id;
            shipmentId = shipment.Id;
        }

        await using (var destroyAlice = factory.CreateSystemObjectSpace("destroy-alice"))
        {
            var alice = await destroyAlice.GetObjectByKeyAsync<MhCustomer>(aliceId);
            await destroyAlice.PersonalData.DestroySubjectKeyAsync(alice!, "erase-alice");
        }

        // Move Order.Customer = Bob after Alice's key is already destroyed.
        await using (var moveSpace = factory.CreateSystemObjectSpace("move-after-erase"))
        {
            var order = await moveSpace.GetObjectByKeyAsync<MhOrder>(orderId);
            var bob = await moveSpace.GetObjectByKeyAsync<MhCustomer>(bobId);
            order!.Customer = bob;
            await moveSpace.CommitChangesAsync();
        }

        await using (var verifySpace = factory.CreateSystemObjectSpace("verify-still-erased"))
        {
            var shipment = await verifySpace.GetObjectByKeyAsync<MhShipment>(shipmentId);
            Assert.True(verifySpace.IsErased(shipment!, nameof(MhShipment.DeliveryAddress)));
        }
    }

    [ConformanceFact]
    public async Task BatchedMultiHopResealHandlesMoreThanOneBatch()
    {
        const int count = 210;
        using var factory = BuildFactory();
        Guid aliceId, bobId, orderId;
        var shipmentIds = new List<Guid>(count);

        await using (var space = factory.CreateSystemObjectSpace("seed-batch"))
        {
            var alice = space.CreateObject<MhCustomer>();
            alice.Name = "Alice";
            alice.Email = "alice@example.test";

            var bob = space.CreateObject<MhCustomer>();
            bob.Name = "Bob";
            bob.Email = "bob@example.test";

            var order = space.CreateObject<MhOrder>();
            order.Customer = alice;

            for (var i = 0; i < count; i++)
            {
                var shipment = space.CreateObject<MhShipment>();
                shipment.Order = order;
                shipment.DeliveryAddress = $"BATCH-ADDR-{i}";
                shipmentIds.Add(shipment.Id);
            }

            await space.CommitChangesAsync();
            aliceId = alice.Id;
            bobId = bob.Id;
            orderId = order.Id;
        }

        await using (var moveSpace = factory.CreateSystemObjectSpace("move-batch"))
        {
            var order = await moveSpace.GetObjectByKeyAsync<MhOrder>(orderId);
            var bob = await moveSpace.GetObjectByKeyAsync<MhCustomer>(bobId);
            order!.Customer = bob;
            await moveSpace.CommitChangesAsync();
        }

        await using (var destroyAlice = factory.CreateSystemObjectSpace("destroy-alice"))
        {
            var alice = await destroyAlice.GetObjectByKeyAsync<MhCustomer>(aliceId);
            await destroyAlice.PersonalData.DestroySubjectKeyAsync(alice!, "erase-alice");
        }

        await using (var verifySpace = factory.CreateSystemObjectSpace("verify-batch"))
        {
            var all = verifySpace.Query<MhShipment>().ToList();
            Assert.Equal(count, all.Count);
            foreach (var s in all)
            {
                Assert.False(verifySpace.IsErased(s, nameof(MhShipment.DeliveryAddress)));
                Assert.StartsWith("BATCH-ADDR-", s.DeliveryAddress, StringComparison.Ordinal);
            }
        }
    }
}
