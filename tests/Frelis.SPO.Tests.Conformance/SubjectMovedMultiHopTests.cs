using System.Text;
using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Files;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Sql;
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

    private ISpoObjectSpaceFactory BuildFactory(bool subjectRequired = true, ISpoProvider? provider = null, ISpoQueryFilter? filter = null,
        ISpoTrace? trace = null, bool audit = false)
    {
        var builder = new SpoModelBuilder()
            .AddModule<MhModule>()
            .UsePersonalData(o => o.SubjectRequired(subjectRequired))
            .UseFileStorage<MhFileStore>(files => files.AddDatabase(MhFileStore.Database).Default(MhFileStore.Database));
        if (audit)
            builder.UseAudit(SpoAuditLevel.Values);
        if (filter is not null)
            builder.UseQueryFilter(filter);
        if (trace is not null)
            builder.UseTrace(trace);
        var definition = builder.Define();

        provider ??= NewProvider();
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
        var trace = new RecordingTrace();
        using var factory = BuildFactory(trace: trace);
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
            trace.Clear();
            await moveSpace.CommitChangesAsync();
            Assert.DoesNotContain(trace.Entries, entry => entry.Command is { Entity: { } entity, Sql: { } sql }
                && entity == typeof(MhOrder).FullName && sql.StartsWith("SELECT ", StringComparison.OrdinalIgnoreCase));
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

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MovingAShipmentToAStaleOrderResealsDownstreamValuesForItsStoredCustomer(bool editPackage)
    {
        using var writerFactory = BuildFactory(audit: true);
        using var moverFactory = BuildFactory(audit: true);
        Guid formerId, currentId, orderId, shipmentId, packageId;
        const string document = "Package contents";
        await using (var seed = writerFactory.CreateSystemObjectSpace("seed downstream move"))
        {
            var old = seed.CreateObject<MhCustomer>();
            var former = seed.CreateObject<MhCustomer>();
            former.Email = "former@example.test";
            var current = seed.CreateObject<MhCustomer>();
            var previousOrder = seed.CreateObject<MhOrder>();
            previousOrder.Customer = old;
            var destinationOrder = seed.CreateObject<MhOrder>();
            destinationOrder.Customer = former;
            var shipment = seed.CreateObject<MhShipment>();
            shipment.Order = previousOrder;
            var package = seed.CreateObject<MhPackage>();
            package.Shipment = shipment;
            package.RecipientLabel = "Original label";
            await using var bytes = new MemoryStream(Encoding.UTF8.GetBytes(document));
            package.Document = await SpoFile.FromStreamAsync(seed, bytes, "package.txt");
            await seed.CommitChangesAsync();
            (formerId, currentId, orderId, shipmentId, packageId) = (former.Id, current.Id, destinationOrder.Id, shipment.Id, package.Id);
        }

        await using var writer = writerFactory.CreateSystemObjectSpace("move shipment to loaded order");
        var staleOrder = Assert.IsType<MhOrder>(await writer.GetObjectByKeyAsync<MhOrder>(orderId));
        Assert.Equal(formerId, staleOrder.Customer?.Id);
        var shipmentToMove = Assert.IsType<MhShipment>(await writer.GetObjectByKeyAsync<MhShipment>(shipmentId));
        await using (var mover = moverFactory.CreateSystemObjectSpace("move destination order"))
        {
            var destination = Assert.IsType<MhOrder>(await mover.GetObjectByKeyAsync<MhOrder>(orderId));
            destination.Customer = Assert.IsType<MhCustomer>(await mover.GetObjectByKeyAsync<MhCustomer>(currentId));
            await mover.CommitChangesAsync();
        }

        shipmentToMove.Order = staleOrder;
        if (editPackage)
        {
            var package = Assert.IsType<MhPackage>(await writer.GetObjectByKeyAsync<MhPackage>(packageId));
            package.RecipientLabel = "Edited label";
        }
        await writer.CommitChangesAsync();

        await using (var erase = moverFactory.CreateSystemObjectSpace("erase former destination subject"))
        {
            var former = Assert.IsType<MhCustomer>(await erase.GetObjectByKeyAsync<MhCustomer>(formerId));
            await erase.PersonalData.DestroySubjectKeyAsync(former, "fixture erasure");
        }
        await using var verify = moverFactory.CreateSystemObjectSpace("verify downstream attribution");
        if (editPackage)
        {
            var entries = await verify.Audit.Query().ByEntity<MhPackage>().ByEntityKey(packageId.ToString("D")).ByKind(SpoAuditKind.Update).ToListAsync();
            var entry = Assert.Single(entries, item => item.Values.Any(value => value.FieldName == nameof(MhPackage.RecipientLabel)));
            var audit = Assert.Single(await verify.Audit.DecryptAsync([entry]));
            var value = Assert.Single(audit.Values, item => item.FieldName == nameof(MhPackage.RecipientLabel));
            Assert.Equal("Edited label", value.NewValue);
            Assert.False(value.IsErased);
        }
        var saved = Assert.IsType<MhPackage>(await verify.GetObjectByKeyAsync<MhPackage>(packageId));
        Assert.Equal(currentId, saved.Shipment?.Order?.Customer?.Id);
        Assert.Equal(editPackage ? "Edited label" : "Original label", saved.RecipientLabel);
        var file = Assert.IsType<SpoFile>(saved.Document);
        Assert.Equal("package.txt", file.FileName);
        await using var content = await file.OpenReadAsync();
        using var reader = new StreamReader(content);
        Assert.Equal(document, await reader.ReadToEndAsync());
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
    public async Task MovingADownstreamValueToAnErasedSubjectRollsBackWithoutCreatingAKey()
    {
        using var factory = BuildFactory();
        Guid sourceId, erasedId, orderId, shipmentId;
        await using (var seed = factory.CreateSystemObjectSpace("seed"))
        {
            var source = seed.CreateObject<MhCustomer>();
            source.Name = "Original subject";
            var erased = seed.CreateObject<MhCustomer>();
            erased.Name = "Erased subject";
            var order = seed.CreateObject<MhOrder>();
            order.Customer = source;
            var shipment = seed.CreateObject<MhShipment>();
            shipment.Order = order;
            shipment.DeliveryAddress = "Original address";
            await seed.CommitChangesAsync();
            (sourceId, erasedId, orderId, shipmentId) = (source.Id, erased.Id, order.Id, shipment.Id);
        }

        await using (var erase = factory.CreateSystemObjectSpace("erase"))
            await erase.PersonalData.EraseSubjectAsync<MhCustomer>(new SpoKeyValue(erasedId), "erasure request");
        var keyCount = Db.Rows("SELECT key_id FROM \"spo_keys\"").Count;

        await using (var move = factory.CreateSystemObjectSpace("move"))
        {
            var order = Assert.IsType<MhOrder>(await move.GetObjectByKeyAsync<MhOrder>(orderId));
            order.Customer = Assert.IsType<MhCustomer>(await move.GetObjectByKeyAsync<MhCustomer>(erasedId));
            await Assert.ThrowsAsync<SpoSubjectErasedException>(() => move.CommitChangesAsync());
        }

        Assert.Equal(keyCount, Db.Rows("SELECT key_id FROM \"spo_keys\"").Count);
        await using var verify = factory.CreateSystemObjectSpace("verify");
        var savedOrder = Assert.IsType<MhOrder>(await verify.GetObjectByKeyAsync<MhOrder>(orderId));
        var savedShipment = Assert.IsType<MhShipment>(await verify.GetObjectByKeyAsync<MhShipment>(shipmentId));
        Assert.Equal(sourceId, savedOrder.Customer?.Id);
        Assert.Equal("Original address", savedShipment.DeliveryAddress);
    }

    [ConformanceFact]
    public async Task DownstreamReassignmentConflictsWhenAHolderValueChangesAfterItWasRead()
    {
        var native = NewProvider();
        var provider = new CommitRetryTests.MicrosecondWriteFaultProvider(native, static () => { });
        using var factory = BuildFactory(provider: provider);
        Guid sourceId, destinationId, orderId, shipmentId;
        await using (var seed = factory.CreateSystemObjectSpace("seed"))
        {
            var source = seed.CreateObject<MhCustomer>();
            source.Email = "source@example.test";
            var destination = seed.CreateObject<MhCustomer>();
            destination.Email = "destination@example.test";
            var order = seed.CreateObject<MhOrder>();
            order.Customer = source;
            var shipment = seed.CreateObject<MhShipment>();
            shipment.Order = order;
            shipment.DeliveryAddress = "Original address";
            await seed.CommitChangesAsync();
            (sourceId, destinationId, orderId, shipmentId) = (source.Id, destination.Id, order.Id, shipment.Id);
        }

        var serializesWriters = native.Name == "SQLite";
        var intervened = false;
        await using var edit = factory.CreateSystemObjectSpace("holder edit");
        var editedShipment = Assert.IsType<MhShipment>(await edit.GetObjectByKeyAsync<MhShipment>(shipmentId));
        Assert.IsType<MhOrder>(await edit.GetObjectByKeyAsync<MhOrder>(orderId));
        provider.BeforeBulkAsync = async (bulk, transaction, command, ct) =>
        {
            if (intervened || command.Sets is not { Count: 1 } sets || sets[0].Column != nameof(MhShipment.DeliveryAddress))
                return;
            intervened = true;
            if (serializesWriters)
            {
                // SQLite admits only one writer. Change the value within the running transaction to exercise its stale-write predicate.
                var change = command with { Sets = [new(sets[0].Column, new BulkConstant(null))] };
                Assert.Equal(1, await bulk.ExecuteBulkAsync(transaction, change, ct));
            }
            else
            {
                // Clearing the address changes its stored bytes without sealing another personal value.
                editedShipment.DeliveryAddress = null;
                await edit.CommitChangesAsync(ct);
            }
        };

        await using (var move = factory.CreateSystemObjectSpace("reassign"))
        {
            var order = Assert.IsType<MhOrder>(await move.GetObjectByKeyAsync<MhOrder>(orderId));
            order.Customer = Assert.IsType<MhCustomer>(await move.GetObjectByKeyAsync<MhCustomer>(destinationId));
            var conflict = await Assert.ThrowsAsync<SpoConcurrencyException>(() => move.CommitChangesAsync());
            Assert.Equal(new SpoKeyValue(shipmentId), conflict.Key);
        }

        Assert.True(intervened);
        await using var verify = factory.CreateSystemObjectSpace("verify");
        var savedOrder = Assert.IsType<MhOrder>(await verify.GetObjectByKeyAsync<MhOrder>(orderId));
        var savedShipment = Assert.IsType<MhShipment>(await verify.GetObjectByKeyAsync<MhShipment>(shipmentId));
        Assert.Equal(sourceId, savedOrder.Customer?.Id);
        Assert.Equal(serializesWriters ? "Original address" : null, savedShipment.DeliveryAddress);
    }

    private sealed class AfterMiddleKeyRead(Action<bool> moved) : ISpoTrace
    {
        public bool IsActive { get; set; }
        internal bool Ran { get; private set; }
        internal Exception? Failure { get; private set; }

        public void CommandFinish(SpoTraceCommand command)
        {
            if (!IsActive || Ran || command.Entity != typeof(MhOrder).FullName)
                return;
            var from = command.Sql.IndexOf(" FROM ", StringComparison.OrdinalIgnoreCase);
            if (from < 0)
                return;
            var projection = command.Sql.AsSpan(0, from);
            if (!projection.Contains(nameof(MhOrder.Customer), StringComparison.OrdinalIgnoreCase))
                return;
            Ran = true;
            try
            {
                var holdsLock = command.Sql.Contains("FOR SHARE", StringComparison.OrdinalIgnoreCase)
                    || command.Sql.Contains("REPEATABLEREAD", StringComparison.OrdinalIgnoreCase);
                moved(holdsLock);
            }
            catch (Exception failure)
            {
                Failure = failure;
            }
        }

        public void CommandStart(SpoTraceCommand command) { }
        public void FirstRow(SpoTraceCommand command) { }
        public void Error(SpoTraceEvent id, SpoTraceCommand? command, Type exception) { }
        public void Message(SpoTraceEvent id, string message) { }
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task APreviouslyLoadedMiddleRowCannotAttributeANewValueToItsFormerSubject(bool insert)
    {
        using var holderFactory = BuildFactory();
        using var moveFactory = BuildFactory();
        var (source, destination, order, existing) = await SeedEmptyHolderAsync(holderFactory);
        await using var writer = holderFactory.CreateSystemObjectSpace("holder write");
        var oldMiddle = Assert.IsType<MhOrder>(await writer.GetObjectByKeyAsync<MhOrder>(order));
        Assert.Equal(source, oldMiddle.Customer?.Id);
        var holder = insert
            ? writer.CreateObject<MhShipment>()
            : Assert.IsType<MhShipment>(await writer.GetObjectByKeyAsync<MhShipment>(existing));
        holder.Order = oldMiddle;
        holder.DeliveryAddress = "New address";

        await using (var mover = moveFactory.CreateSystemObjectSpace("move subject"))
        {
            var middle = Assert.IsType<MhOrder>(await mover.GetObjectByKeyAsync<MhOrder>(order));
            middle.Customer = Assert.IsType<MhCustomer>(await mover.GetObjectByKeyAsync<MhCustomer>(destination));
            await mover.CommitChangesAsync();
        }

        await writer.CommitChangesAsync();
        await AssertHolderUsesDestinationAsync(moveFactory, source, destination, order, holder.Id);
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AConcurrentMiddleCommitCannotLeaveANewValueWithTheFormerSubject(bool insert)
    {
        var provider = NewProvider();
        var sqlite = provider.Name == "SQLite";
        using var starting = new ManualResetEventSlim();
        ISpoProvider moveProvider = provider is IMicrosecondTimestamps
            ? new CommitRetryTests.MicrosecondWriteFaultProvider(provider, starting.Set)
            : new CommitRetryTests.WriteFaultProvider(provider, starting.Set);
        using var moveFactory = BuildFactory(provider: moveProvider);
        var (source, destination, order, existing) = await SeedEmptyHolderAsync(moveFactory);
        await using var mover = moveFactory.CreateSystemObjectSpace("move subject");
        var middle = Assert.IsType<MhOrder>(await mover.GetObjectByKeyAsync<MhOrder>(order));
        middle.Customer = Assert.IsType<MhCustomer>(await mover.GetObjectByKeyAsync<MhCustomer>(destination));
        starting.Reset();
        Task? moved = null;
        var trace = new AfterMiddleKeyRead(holdsLock =>
        {
            if (sqlite || holdsLock)
            {
                moved = Task.Run(() => mover.CommitChanges());
                if (!starting.Wait(TimeSpan.FromSeconds(30)))
                    throw new TimeoutException("The moving connection did not reach its transaction.");
            }
            else
            {
                mover.CommitChanges();
                moved = Task.CompletedTask;
            }
        });
        using var holderFactory = BuildFactory(trace: trace);
        await using var writer = holderFactory.CreateSystemObjectSpace("holder write");
        var holder = insert
            ? writer.CreateObject<MhShipment>()
            : Assert.IsType<MhShipment>(await writer.GetObjectByKeyAsync<MhShipment>(existing));
        if (insert)
            writer.SetReference(holder, shipment => shipment.Order, order);
        holder.DeliveryAddress = "New address";
        trace.IsActive = true;

        try
        {
            await writer.CommitChangesAsync();
        }
        finally
        {
            if (moved is not null)
                await moved.WaitAsync(TimeSpan.FromSeconds(30));
        }

        Assert.True(trace.Ran);
        Assert.Null(trace.Failure);
        Assert.NotNull(moved);
        await AssertHolderUsesDestinationAsync(moveFactory, source, destination, order, holder.Id);
    }

    [ConformanceFact]
    public async Task PersistsAFileForTheCurrentSubjectThroughAnAlreadyLoadedMiddleRow()
    {
        using var holderFactory = BuildFactory();
        using var moveFactory = BuildFactory();
        var (source, destination, order, existing) = await SeedEmptyHolderAsync(holderFactory);
        await using var writer = holderFactory.CreateSystemObjectSpace("attach label");
        var holder = Assert.IsType<MhShipment>(await writer.GetObjectByKeyAsync<MhShipment>(existing));
        Assert.Equal(source, holder.Order?.Customer?.Id);

        await using (var mover = moveFactory.CreateSystemObjectSpace("move subject"))
        {
            var middle = Assert.IsType<MhOrder>(await mover.GetObjectByKeyAsync<MhOrder>(order));
            middle.Customer = Assert.IsType<MhCustomer>(await mover.GetObjectByKeyAsync<MhCustomer>(destination));
            await mover.CommitChangesAsync();
        }

        using var bytes = new MemoryStream(Encoding.UTF8.GetBytes("New label"));
        holder.Label = await SpoFile.FromStreamAsync(writer, bytes, "label.txt");
        await writer.CommitChangesAsync();
        await using (var erase = moveFactory.CreateSystemObjectSpace("erase former subject"))
        {
            var former = Assert.IsType<MhCustomer>(await erase.GetObjectByKeyAsync<MhCustomer>(source));
            await erase.PersonalData.DestroySubjectKeyAsync(former, "fixture erasure");
        }
        await using var verify = moveFactory.CreateSystemObjectSpace("read label");
        var saved = Assert.IsType<MhShipment>(await verify.GetObjectByKeyAsync<MhShipment>(existing));
        var file = Assert.IsType<SpoFile>(saved.Label);
        Assert.Equal("label.txt", file.FileName);
        await using var content = await file.OpenReadAsync();
        using var reader = new StreamReader(content);
        Assert.Equal("New label", await reader.ReadToEndAsync());
    }

    [ConformanceTheory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task ANewOrMovedShipmentChecksTheCurrentSubjectOfItsDestination(bool insert, bool erased)
    {
        using var holderFactory = BuildFactory();
        using var moveFactory = BuildFactory();
        var (source, destination, originalOrder, existing) = await SeedEmptyHolderAsync(moveFactory);
        Guid destinationOrder;
        await using (var seed = moveFactory.CreateSystemObjectSpace("seed proposed destination"))
        {
            var order = seed.CreateObject<MhOrder>();
            order.Customer = Assert.IsType<MhCustomer>(await seed.GetObjectByKeyAsync<MhCustomer>(source));
            await seed.CommitChangesAsync();
            destinationOrder = order.Id;
        }

        await using var writer = holderFactory.CreateSystemObjectSpace("write proposed shipment");
        var loadedOrder = Assert.IsType<MhOrder>(await writer.GetObjectByKeyAsync<MhOrder>(destinationOrder));
        Assert.Equal(source, loadedOrder.Customer?.Id);
        var holder = insert ? writer.CreateObject<MhShipment>(Guid.CreateVersion7())
            : Assert.IsType<MhShipment>(await writer.GetObjectByKeyAsync<MhShipment>(existing));

        await using (var mover = moveFactory.CreateSystemObjectSpace("change destination subject state"))
        {
            var order = Assert.IsType<MhOrder>(await mover.GetObjectByKeyAsync<MhOrder>(destinationOrder));
            var subject = Assert.IsType<MhCustomer>(await mover.GetObjectByKeyAsync<MhCustomer>(destination));
            order.Customer = subject;
            await mover.CommitChangesAsync();
            if (erased)
                await mover.PersonalData.EraseSubjectAsync<MhCustomer>(new SpoKeyValue(destination), "fixture erasure");
            else
                Assert.True(await mover.PersonalData.RestrictSubjectAsync<MhCustomer>(new SpoKeyValue(destination), "fixture restriction"));
        }

        holder.Order = loadedOrder;
        holder.TrackingNote = "Carrier booked";
        if (erased)
        {
            holder.DeliveryAddress = "Fixture address";
            await Assert.ThrowsAsync<SpoSubjectErasedException>(() => writer.CommitChangesAsync());
        }
        else
        {
            await Assert.ThrowsAsync<SpoSubjectRestrictedException>(() => writer.CommitChangesAsync());
        }

        await using var verify = moveFactory.CreateSystemObjectSpace("verify proposed shipment was refused");
        var saved = await verify.GetObjectByKeyAsync<MhShipment>(holder.Id);
        if (insert)
            Assert.Null(saved);
        else
        {
            Assert.NotNull(saved);
            Assert.Equal(originalOrder, saved.Order?.Id);
            Assert.Null(saved.TrackingNote);
        }
    }

    [ConformanceFact]
    public async Task OnlySealingValuesReadsTheSharedMiddleRowOnce()
    {
        var trace = new RecordingTrace();
        using var factory = BuildFactory(trace: trace);
        var (_, _, order, existing) = await SeedEmptyHolderAsync(factory);
        await using var writer = factory.CreateSystemObjectSpace("write two shipments");
        var holder = Assert.IsType<MhShipment>(await writer.GetObjectByKeyAsync<MhShipment>(existing));
        var middle = Assert.IsType<MhOrder>(await writer.GetObjectByKeyAsync<MhOrder>(order));
        holder.TrackingNote = "Carrier booked";
        trace.Clear();

        await writer.CommitChangesAsync();

        Assert.Empty(MiddleReads());
        var another = writer.CreateObject<MhShipment>();
        another.Order = middle;
        another.DeliveryAddress = "Other address";
        holder.DeliveryAddress = "Current address";
        trace.Clear();

        await writer.CommitChangesAsync();

        Assert.Single(MiddleReads());

        IEnumerable<TraceEntry> MiddleReads() => trace.Entries.Where(entry => entry.Id == SpoTraceEvent.CommandFinish
            && entry.Command is { Entity: { } entity, Sql: { } sql } && entity == typeof(MhOrder).FullName
            && sql.StartsWith("SELECT ", StringComparison.OrdinalIgnoreCase)
            && sql.Contains(nameof(MhOrder.Customer), StringComparison.OrdinalIgnoreCase));
    }

    [ConformanceFact]
    public async Task ConcurrentMovesWithNewHoldersReportTheNormalOrderVersionConflict()
    {
        using var firstFactory = BuildFactory();
        using var secondFactory = BuildFactory();
        var (_, destination, order, _) = await SeedEmptyHolderAsync(firstFactory);
        await using var first = firstFactory.CreateSystemObjectSpace("first move and shipment");
        await using var second = secondFactory.CreateSystemObjectSpace("second move and shipment");
        var firstOrder = Assert.IsType<MhOrder>(await first.GetObjectByKeyAsync<MhOrder>(order));
        var secondOrder = Assert.IsType<MhOrder>(await second.GetObjectByKeyAsync<MhOrder>(order));
        firstOrder.Customer = Assert.IsType<MhCustomer>(await first.GetObjectByKeyAsync<MhCustomer>(destination));
        secondOrder.Customer = Assert.IsType<MhCustomer>(await second.GetObjectByKeyAsync<MhCustomer>(destination));
        var firstShipment = first.CreateObject<MhShipment>();
        firstShipment.Order = firstOrder;
        firstShipment.DeliveryAddress = "First address";
        var secondShipment = second.CreateObject<MhShipment>();
        secondShipment.Order = secondOrder;
        secondShipment.DeliveryAddress = "Second address";
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstSave = Save(first);
        var secondSave = Save(second);

        ready.SetResult();
        var results = await Task.WhenAll(firstSave, secondSave).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Single(results, failure => failure is null);
        var conflict = Assert.IsType<SpoConcurrencyException>(Assert.Single(results, failure => failure is not null));
        Assert.Equal(new SpoKeyValue(order), conflict.Key);
        await using var read = firstFactory.CreateSystemObjectSpace("verify winning commit");
        var saved = (await read.Query<MhShipment>().ToListAsync()).Where(item => item.DeliveryAddress is not null);
        Assert.Equal(results[0] is null ? firstShipment.Id : secondShipment.Id, Assert.Single(saved).Id);

        async Task<Exception?> Save(ISpoObjectSpace space)
        {
            await ready.Task;
            return await Record.ExceptionAsync(() => space.CommitChangesAsync());
        }
    }

    [ConformanceTheory]
    [InlineData("clear")]
    [InlineData("soft delete")]
    [InlineData("purge")]
    [InlineData("purge after another space moved the order")]
    public async Task AuditedClearsAndDeletesKeepTheOldValueWithItsStoredSubject(string operation)
    {
        using var holderFactory = BuildFactory(audit: true);
        using var moveFactory = BuildFactory(audit: true);
        var (source, destination, order, existing) = await SeedEmptyHolderAsync(holderFactory);
        await using (var seed = holderFactory.CreateSystemObjectSpace("set address"))
        {
            var shipment = Assert.IsType<MhShipment>(await seed.GetObjectByKeyAsync<MhShipment>(existing));
            shipment.DeliveryAddress = "Old address";
            await seed.CommitChangesAsync();
        }
        await using var writer = holderFactory.CreateSystemObjectSpace("save address history");
        var holder = Assert.IsType<MhShipment>(await writer.GetObjectByKeyAsync<MhShipment>(existing));
        Assert.Equal(source, holder.Order?.Customer?.Id);
        var movedElsewhere = operation == "purge after another space moved the order";
        if (movedElsewhere)
        {
            await using var mover = moveFactory.CreateSystemObjectSpace("move the order");
            var middle = Assert.IsType<MhOrder>(await mover.GetObjectByKeyAsync<MhOrder>(order));
            middle.Customer = Assert.IsType<MhCustomer>(await mover.GetObjectByKeyAsync<MhCustomer>(destination));
            await mover.CommitChangesAsync();
        }

        SpoAuditKind kind;
        if (operation is "clear" or "soft delete")
        {
            holder.DeliveryAddress = null;
            if (operation == "soft delete")
                writer.Delete(holder);
            kind = operation == "clear" ? SpoAuditKind.Update : SpoAuditKind.Delete;
            writer.AuditReason = "clear historic address";
        }
        else
        {
            writer.Delete(holder);
            writer.Purge(holder);
            kind = SpoAuditKind.Purge;
        }
        await writer.CommitChangesAsync();
        if (movedElsewhere)
        {
            await using var erase = moveFactory.CreateSystemObjectSpace("erase former subject");
            var former = Assert.IsType<MhCustomer>(await erase.GetObjectByKeyAsync<MhCustomer>(source));
            await erase.PersonalData.DestroySubjectKeyAsync(former, "fixture erasure");
        }

        await using var audit = moveFactory.CreateSystemObjectSpace("read address history");
        var entries = await audit.Audit.Query().ByEntity<MhShipment>().ByEntityKey(existing.ToString("D")).ByKind(kind).ToListAsync();
        var entry = Assert.Single(entries, item => item.Values.Any(value => value.FieldName == nameof(MhShipment.DeliveryAddress)
            && value.OldValue is not null));
        var history = Assert.Single(await audit.Audit.DecryptAsync([entry]));
        var value = Assert.Single(history.Values, item => item.FieldName == nameof(MhShipment.DeliveryAddress));
        Assert.Equal("Old address", value.OldValue);
        Assert.Null(value.NewValue);
        Assert.False(value.IsErased);
    }

    private static async Task<(Guid Source, Guid Destination, Guid Order, Guid Holder)> SeedEmptyHolderAsync(ISpoObjectSpaceFactory factory)
    {
        await using var seed = factory.CreateSystemObjectSpace("seed");
        var source = seed.CreateObject<MhCustomer>();
        source.Email = "original@example.test";
        var destination = seed.CreateObject<MhCustomer>();
        destination.Email = "new@example.test";
        var order = seed.CreateObject<MhOrder>();
        order.Customer = source;
        var empty = seed.CreateObject<MhShipment>();
        empty.Order = order;
        await seed.CommitChangesAsync();
        return (source.Id, destination.Id, order.Id, empty.Id);
    }

    private static async Task AssertHolderUsesDestinationAsync(ISpoObjectSpaceFactory factory, Guid source, Guid destination, Guid order, Guid holder)
    {
        await using (var erase = factory.CreateSystemObjectSpace("erase former subject"))
        {
            var moved = Assert.IsType<MhOrder>(await erase.GetObjectByKeyAsync<MhOrder>(order));
            Assert.Equal(destination, moved.Customer?.Id);
            var original = Assert.IsType<MhCustomer>(await erase.GetObjectByKeyAsync<MhCustomer>(source));
            await erase.PersonalData.DestroySubjectKeyAsync(original, "fixture erasure");
        }
        await using var verify = factory.CreateSystemObjectSpace("verify holder");
        var found = Assert.IsType<MhShipment>(await verify.GetObjectByKeyAsync<MhShipment>(holder));
        Assert.Equal("New address", found.DeliveryAddress);
        Assert.False(verify.IsErased(found, nameof(MhShipment.DeliveryAddress)));
    }

    [ConformanceTheory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task AnUnversionedHolderCannotSealAgainstAnObsoleteFirstReference(bool direct, bool loaded)
    {
        var trace = new RecordingTrace();
        using var holderFactory = BuildFactory(trace: trace);
        using var moveFactory = BuildFactory();
        var firstId = Guid.CreateVersion7();
        var secondId = Guid.CreateVersion7();
        var firstOrderId = Guid.CreateVersion7();
        var secondOrderId = Guid.CreateVersion7();
        var holderId = Guid.CreateVersion7();
        await using (var seed = holderFactory.CreateSystemObjectSpace("seed unversioned holder"))
        {
            var first = seed.CreateObject<MhCustomer>(firstId);
            first.Email = "first@example.test";
            var second = seed.CreateObject<MhCustomer>(secondId);
            second.Email = "second@example.test";
            var firstOrder = seed.CreateObject<MhOrder>(firstOrderId);
            firstOrder.Customer = first;
            var secondOrder = seed.CreateObject<MhOrder>(secondOrderId);
            secondOrder.Customer = second;
            var holder = seed.CreateObject<MhLiteShipment>(holderId);
            (holder.Person, holder.Order) = (first, firstOrder);
            await seed.CommitChangesAsync();
        }
        await using var old = holderFactory.CreateObjectSpace();
        var stale = Assert.IsType<MhLiteShipment>(await old.GetObjectByKeyAsync<MhLiteShipment>(holderId));
        if (loaded)
            Assert.Equal(firstId, direct ? stale.Person?.Id : stale.Order?.Customer?.Id);
        else
        {
            // Generated reference getters cannot be withheld by field access. Model an unread key with the same tracked-row flag.
            var name = direct ? nameof(MhLiteShipment.Person) : nameof(MhLiteShipment.Order);
            var slot = stale.SpoSlotOf(name);
            Assert.InRange(slot, 0, 63);
            stale.SpoSetNotGranted([1UL << slot]);
            Assert.Throws<SpoFieldNotGrantedException>(() => old.GetOriginalValue(stale, name));
        }
        await using (var mover = moveFactory.CreateSystemObjectSpace("change the first reference"))
        {
            var saved = Assert.IsType<MhLiteShipment>(await mover.GetObjectByKeyAsync<MhLiteShipment>(holderId));
            if (direct)
                saved.Person = await mover.GetObjectByKeyAsync<MhCustomer>(secondId);
            else
                saved.Order = await mover.GetObjectByKeyAsync<MhOrder>(secondOrderId);
            await mover.CommitChangesAsync();
        }
        SetNote(stale);
        trace.Clear();

        if (loaded)
        {
            var conflict = await Assert.ThrowsAsync<SpoConcurrencyException>(() => old.CommitChangesAsync());
            Assert.Equal(new SpoKeyValue(holderId), conflict.Key);
            Assert.DoesNotContain(trace.Entries, entry => entry.Command is { Entity: { } entity, Sql: { } sql }
                && entity == typeof(MhLiteShipment).FullName && sql.StartsWith("SELECT ", StringComparison.OrdinalIgnoreCase));
            await using var retry = moveFactory.CreateSystemObjectSpace("write through the current reference");
            var saved = Assert.IsType<MhLiteShipment>(await retry.GetObjectByKeyAsync<MhLiteShipment>(holderId));
            Assert.Equal(secondId, direct ? saved.Person?.Id : saved.Order?.Customer?.Id);
            Assert.Null(direct ? saved.DirectNote : saved.IndirectNote);
            SetNote(saved);
            await retry.CommitChangesAsync();
        }
        else
        {
            await old.CommitChangesAsync();
            Assert.Single(trace.Entries, entry => entry.Id == SpoTraceEvent.CommandFinish
                && entry.Command is { Operation: SpoTraceOperation.Get, Entity: { } entity } && entity == typeof(MhLiteShipment).FullName);
        }
        await using (var erase = moveFactory.CreateSystemObjectSpace("erase former subject"))
        {
            var first = Assert.IsType<MhCustomer>(await erase.GetObjectByKeyAsync<MhCustomer>(firstId));
            await erase.PersonalData.DestroySubjectKeyAsync(first, "fixture erasure");
        }
        await using var verify = moveFactory.CreateSystemObjectSpace("read the note after erasure");
        var reloaded = Assert.IsType<MhLiteShipment>(await verify.GetObjectByKeyAsync<MhLiteShipment>(holderId));
        Assert.Equal("New note", direct ? reloaded.DirectNote : reloaded.IndirectNote);

        void SetNote(MhLiteShipment holder)
        {
            if (direct)
                holder.DirectNote = "New note";
            else
                holder.IndirectNote = "New note";
        }
    }

    private sealed class HidesOrders : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) =>
            operation == SpoOperation.Read && type.Id == MhOrder.SpoMetadata.Id
                ? SpoFilter.FromLambda<MhOrder>(order => order.Id == Guid.Empty)
                : null;
    }

    [ConformanceFact]
    public async Task AnExistingHiddenMiddleRowPreservesTheSubjectOfAChangedValue()
    {
        using var factory = BuildFactory(subjectRequired: false, filter: new HidesOrders());
        Guid subjectId, orderId, shipmentId, unassignedId;
        await using (var seed = factory.CreateSystemObjectSpace("seed"))
        {
            var subject = seed.CreateObject<MhCustomer>();
            subject.Email = "subject@example.test";
            var order = seed.CreateObject<MhOrder>();
            order.Customer = subject;
            var shipment = seed.CreateObject<MhShipment>();
            shipment.Order = order;
            var unassigned = seed.CreateObject<MhShipment>();
            unassigned.Order = seed.CreateObject<MhOrder>();
            await seed.CommitChangesAsync();
            (subjectId, orderId, shipmentId, unassignedId) = (subject.Id, order.Id, shipment.Id, unassigned.Id);
        }

        await using (var edit = factory.CreateObjectSpace())
        {
            Assert.Null(await edit.GetObjectByKeyAsync<MhOrder>(orderId));
            var shipment = Assert.IsType<MhShipment>(await edit.GetObjectByKeyAsync<MhShipment>(shipmentId));
            var unassigned = Assert.IsType<MhShipment>(await edit.GetObjectByKeyAsync<MhShipment>(unassignedId));
            shipment.DeliveryAddress = "Address for this subject";
            unassigned.DeliveryAddress = "Address without a subject";
            await edit.CommitChangesAsync();
            Assert.Null(await edit.GetObjectByKeyAsync<MhOrder>(orderId));
        }

        await using var verify = factory.CreateSystemObjectSpace("verify");
        var export = await verify.PersonalData.ExportSubjectAsync<MhCustomer>(new SpoKeyValue(subjectId));
        var json = await ExportJsonAsync(export);
        Assert.Contains("Address for this subject", json, StringComparison.Ordinal);
        Assert.DoesNotContain("Address without a subject", json, StringComparison.Ordinal);
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AlreadyErasedDownstreamValueIsNotOverwrittenOnMiddleMove(bool erasedDestination)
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

        if (erasedDestination)
        {
            await using var erase = factory.CreateSystemObjectSpace("erase destination");
            await erase.PersonalData.EraseSubjectAsync<MhCustomer>(new SpoKeyValue(bobId), "erasure request");
        }
        var keyCount = Db.Rows("SELECT key_id FROM \"spo_keys\"").Count;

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
            var order = Assert.IsType<MhOrder>(await verifySpace.GetObjectByKeyAsync<MhOrder>(orderId));
            Assert.Equal(bobId, order.Customer?.Id);
        }
        Assert.Equal(keyCount, Db.Rows("SELECT key_id FROM \"spo_keys\"").Count);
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
