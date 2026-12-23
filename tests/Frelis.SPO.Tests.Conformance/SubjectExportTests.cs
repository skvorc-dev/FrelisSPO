using System.Text;
using System.Text.Json;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.PersonalData;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// Public subject export API, JSON v1 form, seams, and adversarial isolation tests (D-94, card P1.F17.3b).
/// </summary>
public abstract class SubjectExportTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly byte[] RootKey = [.. Enumerable.Range(31, 32).Select(i => (byte)i)];

    private sealed class FixedRoot : ISpoTenantKeyProvider
    {
        public byte[]? GetRootKey(Guid tenantId) => (byte[])RootKey.Clone();

        public ValueTask<byte[]?> GetRootKeyAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<byte[]?>((byte[])RootKey.Clone());
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class SpyAuditSink : IExportAuditSink
    {
        public int Calls { get; private set; }
        public string? Reason { get; private set; }
        public bool HadTransaction { get; private set; }
        public int RowCount { get; private set; }
        public int LinkCount { get; private set; }
        public int ReferenceCount { get; private set; }

        public ValueTask RecordExportAsync(
            bool async,
            ISpoConnection connection,
            ISpoTransaction transaction,
            EntityInfo subject,
            SpoKeyValue key,
            string? reason,
            int rowCount,
            int linkCount,
            int referenceCount,
            CancellationToken cancellationToken)
        {
            Calls++;
            Reason = reason;
            HadTransaction = transaction is not null;
            RowCount = rowCount;
            LinkCount = linkCount;
            ReferenceCount = referenceCount;
            return ValueTask.CompletedTask;
        }
    }

    private ISpoObjectSpaceFactory BuildFactory<TModule>(
        bool tenantMode = false,
        bool subjectRequired = true,
        TimeProvider? clock = null,
        bool refuseOverlappingReads = false)
        where TModule : ISpoModule, new()
    {
        var defBuilder = new SpoModelBuilder().AddModule<TModule>();
        if (tenantMode)
            defBuilder.UseTenantMode();
        if (!subjectRequired)
            defBuilder.UsePersonalData(o => o.SubjectRequired(false));
        if (clock is not null)
            defBuilder.UseTimeProvider(clock);
        var definition = defBuilder.Define();

        var provider = NewProvider();
        var cs = provider.HasConnectionSource ? null : Db.ConnectionString;
        if (refuseOverlappingReads)
        {
            var wrapped = CommitFaultProvider.Wrap(provider);
            wrapped.RefuseOverlappingReads = true;
            provider = wrapped;
        }
        return SpoDataLayers.Create(layers =>
        {
            layers.Default(definition, provider, cs, o =>
            {
                o.AllowSystemObjectSpace = true;
                o.UseTenantKeys(new FixedRoot(), TimeSpan.FromMinutes(5), TimeSpan.FromSeconds(10));
            });
        });
    }

    private const string GoldenName = "subject-export-v1.json";

    private static string ReadGolden()
    {
        using var stream = typeof(SubjectExportTests).Assembly.GetManifestResourceStream(GoldenName);
        Assert.True(stream is not null, $"The golden file {GoldenName} is not in the assembly.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd().Replace("\r\n", "\n");
    }

    // Only for SPO_UPDATE_GOLDEN=1, in a checkout: the source folder above the test output.
    private static string GoldenSourcePath()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
            if (Path.Combine(folder.FullName, "tests", "Frelis.SPO.Tests.Conformance", "Golden", GoldenName) is var path && File.Exists(path))
                return path;
        throw new InvalidOperationException($"The golden file {GoldenName} can be updated only in a checkout of the repository.");
    }

    private static async Task<string> ExportJsonAsync(SpoSubjectExport export)
    {
        using var ms = new MemoryStream();
        await export.WriteJsonAsync(ms);
        var bytes = ms.ToArray();
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
        return Encoding.UTF8.GetString(bytes);
    }

    [ConformanceFact]
    public async Task PreparedSubjectMatchesCommittedGoldenJson()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.Zero));
        await using var factory = BuildFactory<SeModule>(clock: clock);

        var addrId = new Guid("019ab5e2-7c00-7d1e-9f00-00000000a001");
        var custId = new Guid("019ab5e2-7c00-7d1e-9f00-00000000a002");
        var invId = new Guid("019ab5e2-7c00-7d1e-9f00-00000000a003");
        var lineId = new Guid("019ab5e2-7c00-7d1e-9f00-00000000a004");
        var tagId = new Guid("019ab5e2-7c00-7d1e-9f00-00000000a005");
        var appId = new Guid("019ab5e2-7c00-7d1e-9f00-00000000a006");

        await using (var space = factory.CreateSystemObjectSpace("seed"))
        {
            var addr = space.CreateObject<SeAddress>(new SpoKeyValue(addrId));
            addr.Street = "10 Downing St";
            addr.City = "London";

            var cust = space.CreateObject<SeCustomer>(new SpoKeyValue(custId));
            cust.Name = "Ada Lovelace";
            cust.Email = "ada@example.test";
            cust.InternalRisk = "CONFIDENTIAL-HIGH";
            cust.ExcludedPersonal = "EXCLUDED-GDPR";
            cust.ExcludedPlain = "EXCLUDED-PLAIN";
            cust.TaxId = "GB-123456";
            cust.Address = addr;

            var tag = space.CreateObject<SeTag>(new SpoKeyValue(tagId));
            tag.Label = "VIP";
            cust.Tags.Add(tag);

            var inv = space.CreateObject<SeInvoice>(new SpoKeyValue(invId));
            inv.Customer = cust;
            inv.CustomerName = "Ada Lovelace";
            inv.DeliveryNote = "Ring bell";
            inv.InvoiceNumber = "INV-2026-001";

            var line = space.CreateObject<SeInvoiceLine>(new SpoKeyValue(lineId));
            line.Invoice = inv;
            line.RecipientNote = "Handle with care";
            line.Amount = 42.50m;

            var app = space.CreateObject<SeApproval>(new SpoKeyValue(appId));
            app.Approver = cust;
            app.Summary = "Budget sign-off";

            await space.CommitChangesAsync();
        }

        await using var exportSpace = factory.CreateSystemObjectSpace("gdpr-export");
        var export = await exportSpace.PersonalData.ExportSubjectAsync<SeCustomer>(new SpoKeyValue(custId));
        var json = await ExportJsonAsync(export);

        // Sync form produces identical bytes
        var syncExport = exportSpace.PersonalData.ExportSubject<SeCustomer>(new SpoKeyValue(custId));
        using var syncMs = new MemoryStream();
        syncExport.WriteJson(syncMs);
        Assert.Equal(json, Encoding.UTF8.GetString(syncMs.ToArray()));

        Assert.Equal(typeof(SeCustomer).FullName, export.EntityName);
        Assert.False(export.IsErased);
        Assert.Equal(3, export.RowCount);
        Assert.Equal(1, export.LinkCount);
        Assert.Equal(1, export.ReferenceCount);

        if (Environment.GetEnvironmentVariable("SPO_UPDATE_GOLDEN") == "1")
            await File.WriteAllTextAsync(GoldenSourcePath(), json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        else
            Assert.Equal(ReadGolden(), json.Replace("\r\n", "\n"));

        // Confidential and excluded fields must not appear anywhere in the JSON
        Assert.DoesNotContain("CONFIDENTIAL-HIGH", json, StringComparison.Ordinal);
        Assert.DoesNotContain("EXCLUDED-GDPR", json, StringComparison.Ordinal);
        Assert.DoesNotContain("EXCLUDED-PLAIN", json, StringComparison.Ordinal);
        Assert.DoesNotContain("InternalRisk", json, StringComparison.Ordinal);
        Assert.DoesNotContain("ExcludedPersonal", json, StringComparison.Ordinal);
        Assert.DoesNotContain("ExcludedPlain", json, StringComparison.Ordinal);
    }

    [ConformanceFact]
    public async Task ErasedSubjectExportsStateRetainedFieldsKeysAndReferencesOnly()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.Zero));
        await using var factory = BuildFactory<SeModule>(clock: clock);
        Guid custId, appId;

        await using (var space = factory.CreateSystemObjectSpace("seed"))
        {
            var cust = space.CreateObject<SeCustomer>();
            cust.Name = "Erased Person";
            cust.Email = "erased@example.test";
            cust.TaxId = "TAX-RETAINED";

            var inv = space.CreateObject<SeInvoice>();
            inv.Customer = cust;
            inv.CustomerName = "Erased Retained Corp";
            inv.DeliveryNote = "Must disappear";

            var app = space.CreateObject<SeApproval>();
            app.Approver = cust;
            app.Summary = "Ref only";

            await space.CommitChangesAsync();
            custId = cust.Id;
            appId = app.Id;

            await space.PersonalData.DestroySubjectKeyAsync(cust, "right-to-erasure");
        }

        await using var exportSpace = factory.CreateSystemObjectSpace("export-erased");
        var export = await exportSpace.PersonalData.ExportSubjectAsync<SeCustomer>(new SpoKeyValue(custId));
        var json = await ExportJsonAsync(export);

        Assert.True(export.IsErased);
        using var doc = JsonDocument.Parse(json);
        Assert.Equal("erased", doc.RootElement.GetProperty("state").GetProperty("value").GetString());
        Assert.NotEqual(JsonValueKind.Null, doc.RootElement.GetProperty("state").GetProperty("at").ValueKind);

        Assert.Contains("TAX-RETAINED", json, StringComparison.Ordinal);
        Assert.Contains("Erased Retained Corp", json, StringComparison.Ordinal);
        Assert.DoesNotContain("erased@example.test", json, StringComparison.Ordinal);
        Assert.DoesNotContain("Must disappear", json, StringComparison.Ordinal);
        Assert.DoesNotContain("Erased Person", json, StringComparison.Ordinal);

        var refs = doc.RootElement.GetProperty("references");
        Assert.Equal(1, refs.GetArrayLength());
        Assert.Equal(appId.ToString("D"), refs[0].GetProperty("key").GetString());
    }

    [ConformanceFact]
    public async Task RefusedOutsideSystemSpace()
    {
        await using var factory = BuildFactory<SeModule>();
        await using var userSpace = factory.CreateObjectSpace();

        var exAsync = await Assert.ThrowsAsync<SpoObjectSpaceException>(() =>
            userSpace.PersonalData.ExportSubjectAsync<SeCustomer>(new SpoKeyValue(Guid.CreateVersion7())));
        Assert.Equal(SpoObjectSpaceException.PersonalDataNeedsSystemSpace, exAsync.Code);

        var exSync = Assert.Throws<SpoObjectSpaceException>(() =>
            userSpace.PersonalData.ExportSubject<SeCustomer>(new SpoKeyValue(Guid.CreateVersion7())));
        Assert.Equal(SpoObjectSpaceException.PersonalDataNeedsSystemSpace, exSync.Code);
    }

    [ConformanceFact]
    public async Task AuditSeamIsCalledOnceInsideSnapshotTransactionWithSystemReason()
    {
        await using var factory = BuildFactory<SeModule>();
        Guid custId;
        await using (var space = factory.CreateSystemObjectSpace("seed"))
        {
            var cust = space.CreateObject<SeCustomer>();
            cust.Name = "Audited";
            cust.Email = "audited@example.test";
            await space.CommitChangesAsync();
            custId = cust.Id;
        }

        await using var exportSpace = factory.CreateSystemObjectSpace("privacy-request-42");
        var spy = new SpyAuditSink();
        ((SpoObjectSpace)exportSpace).ExportAuditSink = spy;

        var export = await exportSpace.PersonalData.ExportSubjectAsync<SeCustomer>(new SpoKeyValue(custId));

        Assert.Equal(1, spy.Calls);
        Assert.Equal("privacy-request-42", spy.Reason);
        Assert.True(spy.HadTransaction);
        Assert.Equal(export.RowCount, spy.RowCount);
        Assert.Equal(export.LinkCount, spy.LinkCount);
        Assert.Equal(export.ReferenceCount, spy.ReferenceCount);
    }

    // Adversarial (1): Shared address of another person is referenced as { type, key }, never expanded to the other person's data.
    [ConformanceFact]
    public async Task SharedAddressOfAnotherPersonIsNotExpanded()
    {
        await using var factory = BuildFactory<SeModule>();
        Guid aId;
        await using (var space = factory.CreateSystemObjectSpace("seed"))
        {
            var shared = space.CreateObject<SeAddress>();
            shared.Street = "Shared St 1";
            shared.City = "SharedCity";

            var a = space.CreateObject<SeCustomer>();
            a.Name = "Person A";
            a.Email = "a@example.test";
            a.Address = shared;

            var b = space.CreateObject<SeCustomer>();
            b.Name = "Person B Secret";
            b.Email = "b-secret@example.test";
            b.Address = shared;

            await space.CommitChangesAsync();
            aId = a.Id;
        }

        await using var exportSpace = factory.CreateSystemObjectSpace("export-a");
        var export = await exportSpace.PersonalData.ExportSubjectAsync<SeCustomer>(new SpoKeyValue(aId));
        var json = await ExportJsonAsync(export);

        Assert.Equal(1, export.RowCount);
        Assert.DoesNotContain("Person B Secret", json, StringComparison.Ordinal);
        Assert.DoesNotContain("b-secret@example.test", json, StringComparison.Ordinal);
        Assert.DoesNotContain("Shared St 1", json, StringComparison.Ordinal);
    }

    // Adversarial (2): Line of another customer's invoice is not exported (+ positive control after moving the Line).
    [ConformanceFact]
    public async Task LineOfAnotherCustomersInvoiceIsNotExportedAndAppearsAfterMoving()
    {
        await using var factory = BuildFactory<SeModule>();
        Guid aId, invAId, lineBId;
        await using (var space = factory.CreateSystemObjectSpace("seed"))
        {
            var a = space.CreateObject<SeCustomer>();
            a.Name = "Customer A";
            a.Email = "a@example.test";

            var b = space.CreateObject<SeCustomer>();
            b.Name = "Customer B";
            b.Email = "b@example.test";

            var invA = space.CreateObject<SeInvoice>();
            invA.Customer = a;
            invA.CustomerName = "A";

            var invB = space.CreateObject<SeInvoice>();
            invB.Customer = b;
            invB.CustomerName = "B";

            var lineB = space.CreateObject<SeInvoiceLine>();
            lineB.Invoice = invB;
            lineB.RecipientNote = "B-LINE-NOTE";
            lineB.Amount = 10m;

            await space.CommitChangesAsync();
            aId = a.Id;
            invAId = invA.Id;
            lineBId = lineB.Id;
        }

        await using (var exportSpace = factory.CreateSystemObjectSpace("export-a-before"))
        {
            var export = await exportSpace.PersonalData.ExportSubjectAsync<SeCustomer>(new SpoKeyValue(aId));
            var json = await ExportJsonAsync(export);
            Assert.DoesNotContain("B-LINE-NOTE", json, StringComparison.Ordinal);
        }

        // Positive control: move lineB to invA (first hop changes -> F16 SubjectMoved re-seals under A's key).
        await using (var moveSpace = factory.CreateSystemObjectSpace("move-line"))
        {
            var invA = await moveSpace.GetObjectByKeyAsync<SeInvoice>(invAId);
            var line = await moveSpace.GetObjectByKeyAsync<SeInvoiceLine>(lineBId);
            line!.Invoice = invA;
            await moveSpace.CommitChangesAsync();
        }

        await using (var exportSpace = factory.CreateSystemObjectSpace("export-a-after"))
        {
            var export = await exportSpace.PersonalData.ExportSubjectAsync<SeCustomer>(new SpoKeyValue(aId));
            var json = await ExportJsonAsync(export);
            Assert.Contains("B-LINE-NOTE", json, StringComparison.Ordinal);
        }
    }

    // P1.F16.8: Middle-hop reassignment re-seals 2-hop leaf value under B's key in the same commit,
    // so exporting B includes it and exporting A omits it.
    [ConformanceFact]
    public async Task ReassignedMiddleHopValueIsResealedAndIncludedInNewSubjectExport()
    {
        await using var factory = BuildFactory<SeModule>();
        Guid aId, bId, invId;
        await using (var space = factory.CreateSystemObjectSpace("seed"))
        {
            var a = space.CreateObject<SeCustomer>();
            a.Name = "Customer A";
            a.Email = "a@example.test";

            var b = space.CreateObject<SeCustomer>();
            b.Name = "Customer B";
            b.Email = "b@example.test";

            var inv = space.CreateObject<SeInvoice>();
            inv.Customer = a;
            inv.CustomerName = "A Corp";

            var line = space.CreateObject<SeInvoiceLine>();
            line.Invoice = inv;
            line.RecipientNote = "MOVED-WITH-INVOICE";
            line.Amount = 5m;

            await space.CommitChangesAsync();
            aId = a.Id;
            bId = b.Id;
            invId = inv.Id;
        }

        // Reassign middle hop (Invoice.Customer = B) without touching Line -> P1.F16.8 re-seals Line.RecipientNote under B's key.
        await using (var moveSpace = factory.CreateSystemObjectSpace("reassign-invoice"))
        {
            var inv = await moveSpace.GetObjectByKeyAsync<SeInvoice>(invId);
            var b = await moveSpace.GetObjectByKeyAsync<SeCustomer>(bId);
            inv!.Customer = b;
            await moveSpace.CommitChangesAsync();
        }

        await using (var exportSpace = factory.CreateSystemObjectSpace("export-b"))
        {
            var export = await exportSpace.PersonalData.ExportSubjectAsync<SeCustomer>(new SpoKeyValue(bId));
            var json = await ExportJsonAsync(export);
            Assert.Contains("MOVED-WITH-INVOICE", json, StringComparison.Ordinal);
        }

        await using (var exportSpace = factory.CreateSystemObjectSpace("export-a"))
        {
            var export = await exportSpace.PersonalData.ExportSubjectAsync<SeCustomer>(new SpoKeyValue(aId));
            var json = await ExportJsonAsync(export);
            Assert.DoesNotContain("MOVED-WITH-INVOICE", json, StringComparison.Ordinal);
        }
    }

    // Adversarial (3): Out-of-band FK reassignment (bypassing ORM commit) leaves a 2-hop leaf value under A's key;
    // exporting B must omit A's foreign-key value rather than leaking it or failing.
    [ConformanceFact]
    public async Task OutOfBandForeignKeyValueIsOmittedFromExport()
    {
        await using var factory = BuildFactory<SeModule>();
        Guid bId, invId;
        await using (var space = factory.CreateSystemObjectSpace("seed"))
        {
            var a = space.CreateObject<SeCustomer>();
            a.Name = "Customer A";
            a.Email = "a@example.test";

            var b = space.CreateObject<SeCustomer>();
            b.Name = "Customer B";
            b.Email = "b@example.test";

            var inv = space.CreateObject<SeInvoice>();
            inv.Customer = a;
            inv.CustomerName = "A Corp";

            var line = space.CreateObject<SeInvoiceLine>();
            line.Invoice = inv;
            line.RecipientNote = "SEALED-UNDER-A-KEY";
            line.Amount = 5m;

            await space.CommitChangesAsync();
            bId = b.Id;
            invId = inv.Id;
        }

        // Bypass ORM re-seal via bulk update so Line.RecipientNote remains sealed under A's key while Invoice points to B.
        await using (var bulkSpace = factory.CreateSystemObjectSpace("oob-move"))
        {
            var b = await bulkSpace.GetObjectByKeyAsync<SeCustomer>(bId);
            await bulkSpace.Query<SeInvoice>().Where(i => i.Id == invId).ExecuteUpdateAsync(s => s.Set(i => i.Customer, b));
        }

        await using var exportSpace = factory.CreateSystemObjectSpace("export-b");
        var export = await exportSpace.PersonalData.ExportSubjectAsync<SeCustomer>(new SpoKeyValue(bId));
        var json = await ExportJsonAsync(export);

        Assert.DoesNotContain("SEALED-UNDER-A-KEY", json, StringComparison.Ordinal);
    }

    // P1.F16.8: PostgreSQL and SQL Server allow one open reader per connection, so the walk must read each statement fully before the
    // next one. A value sealed under another person's key makes the walk look that key up while the related-row statement is being read;
    // the wrapper refuses a statement while a row stream of the connection is open, which SQLite itself would allow.
    [ConformanceFact]
    public async Task ExportReadsEachStatementFullyBeforeTheNextOne()
    {
        Guid aId, bId, invId;
        await using var factory = BuildFactory<SeModule>();
        await using (var space = factory.CreateSystemObjectSpace("seed"))
        {
            var a = space.CreateObject<SeCustomer>();
            a.Name = "Customer A";
            a.Email = "a@example.test";
            var b = space.CreateObject<SeCustomer>();
            b.Name = "Customer B";
            b.Email = "b@example.test";
            var inv = space.CreateObject<SeInvoice>();
            inv.Customer = a;
            inv.CustomerName = "A Corp";
            var line = space.CreateObject<SeInvoiceLine>();
            line.Invoice = inv;
            line.RecipientNote = "SEALED-UNDER-A-KEY";
            line.Amount = 5m;
            var app = space.CreateObject<SeApproval>();
            app.Approver = b;
            app.Summary = "S";
            await space.CommitChangesAsync();
            aId = a.Id;
            bId = b.Id;
            invId = inv.Id;
        }

        // Out-of-band move: the line stays sealed under A's key while the invoice points to B, so exporting B looks up A's key.
        await using (var bulkSpace = factory.CreateSystemObjectSpace("oob-move"))
        {
            var b = await bulkSpace.GetObjectByKeyAsync<SeCustomer>(bId);
            await bulkSpace.Query<SeInvoice>().Where(i => i.Id == invId).ExecuteUpdateAsync(s => s.Set(i => i.Customer, b));
        }

        await using var exportFactory = BuildFactory<SeModule>(refuseOverlappingReads: true);
        await using var exportSpace = exportFactory.CreateSystemObjectSpace("export-b");
        var export = await exportSpace.PersonalData.ExportSubjectAsync<SeCustomer>(new SpoKeyValue(bId));
        var json = await ExportJsonAsync(export);

        Assert.DoesNotContain("SEALED-UNDER-A-KEY", json, StringComparison.Ordinal);
        Assert.NotEqual(aId, bId);
    }

    // Adversarial (4): Non-subject path reference (Approver) lists only type, key, and via — never its own fields.
    [ConformanceFact]
    public async Task NonSubjectPathReferenceListsOnlyTypeAndKey()
    {
        await using var factory = BuildFactory<SeModule>();
        Guid cId, appId;
        await using (var space = factory.CreateSystemObjectSpace("seed"))
        {
            var c = space.CreateObject<SeCustomer>();
            c.Name = "Approver";
            c.Email = "approver@example.test";

            var app = space.CreateObject<SeApproval>();
            app.Approver = c;
            app.Summary = "INTERNAL-APPROVAL-SUMMARY-SECRET";

            await space.CommitChangesAsync();
            cId = c.Id;
            appId = app.Id;
        }

        await using var exportSpace = factory.CreateSystemObjectSpace("export");
        var export = await exportSpace.PersonalData.ExportSubjectAsync<SeCustomer>(new SpoKeyValue(cId));
        var json = await ExportJsonAsync(export);

        Assert.DoesNotContain("INTERNAL-APPROVAL-SUMMARY-SECRET", json, StringComparison.Ordinal);
        using var doc = JsonDocument.Parse(json);
        var refs = doc.RootElement.GetProperty("references");
        Assert.Equal(1, refs.GetArrayLength());
        Assert.Equal(typeof(SeApproval).FullName, refs[0].GetProperty("type").GetString());
        Assert.Equal(appId.ToString("D"), refs[0].GetProperty("key").GetString());
        Assert.Equal(nameof(SeApproval.Approver), refs[0].GetProperty("via").GetString());
    }

    // Adversarial (5): Same key in another tenant is never exported, and tenant ids never appear in JSON.
    [ConformanceFact]
    public async Task SameKeyInOtherTenantIsNotExported()
    {
        await using var factory = BuildFactory<SsStringKeyModule>(tenantMode: true);
        var tenantA = Guid.CreateVersion7();
        var tenantB = Guid.CreateVersion7();

        await using (var spaceA = factory.CreateSystemObjectSpace("seed-a", SpoTenantScope.ForTenant(tenantA)))
        {
            var s = spaceA.CreateObject<SsCodeSubject>(new SpoKeyValue("SHARED-KEY"));
            s.Name = "Tenant A Only";
            s.Email = "a@tenant-a.test";
            await spaceA.CommitChangesAsync();
        }
        await using (var spaceB = factory.CreateSystemObjectSpace("seed-b", SpoTenantScope.ForTenant(tenantB)))
        {
            var s = spaceB.CreateObject<SsCodeSubject>(new SpoKeyValue("SHARED-KEY"));
            s.Name = "Tenant B Secret";
            s.Email = "b@tenant-b.test";
            await spaceB.CommitChangesAsync();
        }

        await using var exportA = factory.CreateSystemObjectSpace("export-a", SpoTenantScope.ForTenant(tenantA));
        var export = await exportA.PersonalData.ExportSubjectAsync<SsCodeSubject>(new SpoKeyValue("SHARED-KEY"));
        var json = await ExportJsonAsync(export);

        Assert.Contains("Tenant A Only", json, StringComparison.Ordinal);
        Assert.DoesNotContain("Tenant B Secret", json, StringComparison.Ordinal);
        Assert.DoesNotContain("b@tenant-b.test", json, StringComparison.Ordinal);
        Assert.DoesNotContain(tenantA.ToString("D"), json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(tenantB.ToString("D"), json, StringComparison.OrdinalIgnoreCase);
    }

    // Adversarial (6): Unattributed value under null path is never exported.
    [ConformanceFact]
    public async Task UnattributedValueUnderNullPathIsNotExported()
    {
        await using var factory = BuildFactory<SeModule>(subjectRequired: false);
        Guid cId;
        await using (var space = factory.CreateSystemObjectSpace("seed"))
        {
            var c = space.CreateObject<SeCustomer>();
            c.Name = "Customer";
            c.Email = "cust@example.test";

            var orphan = space.CreateObject<SeInvoice>();
            orphan.Customer = null;
            orphan.DeliveryNote = "UNATTRIBUTED-SECRET";

            await space.CommitChangesAsync();
            cId = c.Id;
        }

        await using var exportSpace = factory.CreateSystemObjectSpace("export");
        var export = await exportSpace.PersonalData.ExportSubjectAsync<SeCustomer>(new SpoKeyValue(cId));
        var json = await ExportJsonAsync(export);

        Assert.DoesNotContain("UNATTRIBUTED-SECRET", json, StringComparison.Ordinal);
    }
}
