using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.PersonalData;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// Internal subject-set discovery and snapshot-consistent read (D-94, card P1.F17.3a): own row, 1..3-hop paths, hierarchies,
/// many-to-many links, incoming non-subject references, unattributed values, soft-deleted rows, tenant and company isolation,
/// field access, index plans, and concurrent erasure snapshot isolation.
/// </summary>
public abstract class SubjectSetTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly byte[] RootKey = [.. Enumerable.Range(21, 32).Select(i => (byte)i)];

    private sealed class FixedRoot : ISpoTenantKeyProvider
    {
        public byte[]? GetRootKey(Guid tenantId) => (byte[])RootKey.Clone();

        public ValueTask<byte[]?> GetRootKeyAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<byte[]?>((byte[])RootKey.Clone());
    }

    private sealed class DenyDeniedField : ISpoFieldAccess
    {
        public SpoFieldGrant Grant(EntityMetadata type, PropertyMetadata field, SpoOperation operation, ISpoExecutionContext context) =>
            operation == SpoOperation.Read && field.ClrName == nameof(SsCustomer.DeniedField) ? SpoFieldGrant.Denied : SpoFieldGrant.Granted;
    }

    private sealed class SqlRecorder : ISpoTrace
    {
        public List<SpoTraceCommand> Commands { get; } = [];

        public bool IsActive => true;

        public void CommandStart(SpoTraceCommand command) => Commands.Add(command);

        public void FirstRow(SpoTraceCommand command) { }

        public void CommandFinish(SpoTraceCommand command) { }

        public void Error(SpoTraceEvent id, SpoTraceCommand? command, Type exception) { }

        public void Message(SpoTraceEvent id, string message) { }
    }

    private sealed class PauseOnTableTrace(string tableName, Action onHit) : ISpoTrace
    {
        public static readonly AsyncLocal<bool> Armed = new();
        private int hits;

        public bool IsActive => true;

        public void CommandStart(SpoTraceCommand command)
        {
            if (Armed.Value && command.Sql.Contains(tableName, StringComparison.OrdinalIgnoreCase) && Interlocked.Increment(ref hits) == 1)
                onHit();
        }

        public void FirstRow(SpoTraceCommand command) { }

        public void CommandFinish(SpoTraceCommand command) { }

        public void Error(SpoTraceEvent id, SpoTraceCommand? command, Type exception) { }

        public void Message(SpoTraceEvent id, string message) { }
    }

    private (ISpoObjectSpaceFactory Factory, string ProviderName) BuildFactory<TModule>(
        bool tenantMode = false,
        bool companyMode = false,
        bool subjectRequired = true,
        ISpoFieldAccess? fieldAccess = null,
        ISpoTrace? trace = null)
        where TModule : ISpoModule, new()
    {
        // Longer than the thirty seconds a paused export may hold its lock: on a busy machine the erase waited out the default of ten.
        var defBuilder = new SpoModelBuilder().AddModule<TModule>().UseLockWait(TimeSpan.FromSeconds(45));
        if (tenantMode)
            defBuilder.UseTenantMode();
        if (companyMode)
            defBuilder.UseCompanyMode();
        if (!subjectRequired)
            defBuilder.UsePersonalData(o => o.SubjectRequired(false));
        if (trace is not null)
            defBuilder.UseTrace(trace);
        var definition = defBuilder.Define();

        var provider = NewProvider();
        var cs = provider.HasConnectionSource ? null : Db.ConnectionString;
        var factory = SpoDataLayers.Create(layers =>
        {
            layers.Default(definition, provider, cs, o =>
            {
                o.AllowSystemObjectSpace = true;
                o.UseTenantKeys(new FixedRoot(), TimeSpan.FromMinutes(5), TimeSpan.FromSeconds(10));
                if (fieldAccess is not null)
                    o.UseFieldAccess(fieldAccess);
            });
        });
        return (factory, provider.Name);
    }

    private static Task<SubjectSet> ReadSetAsync<T>(ISpoObjectSpace space, SpoKeyValue key, int maxRows = 100_000, bool async = true)
        where T : SPOLiteObject =>
        ((SpoObjectSpace)space).ReadSubjectSetAsync<T>(async, key, maxRows);

    [ConformanceFact]
    public async Task OwnRowContainsPlainPersonalRetainedWithoutConfidentialOrExcluded()
    {
        using var factory = BuildFactory<SsMainModule>().Factory;
        Guid customerId;
        await using (var space = factory.CreateSystemObjectSpace("seed"))
        {
            var c = space.CreateObject<SsCustomer>();
            c.Name = "Ada Lovelace";
            c.Email = "ada@example.test";
            c.InternalScore = "CONFIDENTIAL-999";
            c.HiddenNote = "EXCLUDED-SECRET";
            c.TaxId = "TAX-42";
            c.DeniedField = "visible-without-access-rule";
            await space.CommitChangesAsync();
            customerId = c.Id;
        }

        await using var readSpace = factory.CreateSystemObjectSpace("subject-export");
        var set = await ReadSetAsync<SsCustomer>(readSpace, new SpoKeyValue(customerId));

        Assert.Equal(typeof(SsCustomer).FullName, set.Subject.Metadata.ClrName);
        Assert.True(set.OwnRow.IsSubject);
        var byName = set.OwnRow.Cells.ToDictionary(static c => c.Property.ClrName);
        Assert.Equal("Ada Lovelace", byName[nameof(SsCustomer.Name)].Value);
        Assert.Equal(SetCellKind.Plain, byName[nameof(SsCustomer.Name)].Kind);
        Assert.Equal("ada@example.test", byName[nameof(SsCustomer.Email)].Value);
        Assert.Equal(SetCellKind.Personal, byName[nameof(SsCustomer.Email)].Kind);
        Assert.Equal("TAX-42", byName[nameof(SsCustomer.TaxId)].Value);
        Assert.Equal(SetCellKind.Retained, byName[nameof(SsCustomer.TaxId)].Kind);
        Assert.False(byName.ContainsKey(nameof(SsCustomer.InternalScore)));
        Assert.False(byName.ContainsKey(nameof(SsCustomer.HiddenNote)));
    }

    [ConformanceFact]
    public async Task RowsOneTwoAndThreeReferencesAwayAreCollected()
    {
        using var factory = BuildFactory<SsMainModule>().Factory;
        Guid c1Id, invId, lineId, noteId, otherInvId;
        await using (var space = factory.CreateSystemObjectSpace("seed"))
        {
            var c1 = space.CreateObject<SsCustomer>();
            c1.Name = "Alice";
            c1.Email = "alice@example.test";

            var c2 = space.CreateObject<SsCustomer>();
            c2.Name = "Bob";
            c2.Email = "bob@example.test";

            var inv = space.CreateObject<SsInvoice>();
            inv.Customer = c1;
            inv.CustomerName = "Alice Corp";
            inv.DeliveryNote = "Leave at porch";
            inv.Number = "INV-1";

            var otherInv = space.CreateObject<SsInvoice>();
            otherInv.Customer = c2;
            otherInv.CustomerName = "Bob Corp";
            otherInv.DeliveryNote = "Bob only";
            otherInv.Number = "INV-2";

            var line = space.CreateObject<SsInvoiceLine>();
            line.Invoice = inv;
            line.RecipientNote = "Fragile for Alice";
            line.Amount = 12.50m;

            var note = space.CreateObject<SsLineNote>();
            note.Line = line;
            note.Comment = "Three hops comment";

            await space.CommitChangesAsync();
            c1Id = c1.Id;
            invId = inv.Id;
            lineId = line.Id;
            noteId = note.Id;
            otherInvId = otherInv.Id;
        }

        await using var readSpace = factory.CreateSystemObjectSpace("subject-export");
        var set = await ReadSetAsync<SsCustomer>(readSpace, new SpoKeyValue(c1Id));

        Assert.Equal(3, set.RelatedRows.Count);
        var invRow = Assert.Single(set.RelatedRows, r => r.Entity.Metadata.ClrName == typeof(SsInvoice).FullName);
        Assert.Equal(invId, invRow.Key.ValueAt(0));
        Assert.Equal(["Customer"], invRow.Paths);
        Assert.Equal("Alice Corp", invRow.Cells.Single(c => c.Property.ClrName == nameof(SsInvoice.CustomerName)).Value);
        Assert.Equal("Leave at porch", invRow.Cells.Single(c => c.Property.ClrName == nameof(SsInvoice.DeliveryNote)).Value);
        Assert.DoesNotContain(invRow.Cells, c => c.Property.ClrName == nameof(SsInvoice.Number));

        var lineRow = Assert.Single(set.RelatedRows, r => r.Entity.Metadata.ClrName == typeof(SsInvoiceLine).FullName);
        Assert.Equal(lineId, lineRow.Key.ValueAt(0));
        Assert.Equal(["Invoice.Customer"], lineRow.Paths);
        Assert.Equal("Fragile for Alice", lineRow.Cells.Single(c => c.Property.ClrName == nameof(SsInvoiceLine.RecipientNote)).Value);

        var noteRow = Assert.Single(set.RelatedRows, r => r.Entity.Metadata.ClrName == typeof(SsLineNote).FullName);
        Assert.Equal(noteId, noteRow.Key.ValueAt(0));
        Assert.Equal(["Line.Invoice.Customer"], noteRow.Paths);
        Assert.Equal("Three hops comment", noteRow.Cells.Single(c => c.Property.ClrName == nameof(SsLineNote.Comment)).Value);

        Assert.DoesNotContain(set.RelatedRows, r => Equals(r.Key.ValueAt(0), otherInvId));
    }

    [ConformanceFact]
    public async Task HierarchySubjectResolvesConcreteDerivedRowAndRelatedRows()
    {
        using var factory = BuildFactory<SsHierarchyModule>().Factory;
        Guid vipId, noteId;
        await using (var space = factory.CreateSystemObjectSpace("seed"))
        {
            var vip = space.CreateObject<SsVipPerson>();
            vip.Name = "Grace";
            vip.Tier = "Gold";

            var note = space.CreateObject<SsPersonNote>();
            note.Person = vip;
            note.Detail = "VIP note";

            await space.CommitChangesAsync();
            vipId = vip.Id;
            noteId = note.Id;
        }

        await using var readSpace = factory.CreateSystemObjectSpace("subject-export");
        var set = await ReadSetAsync<SsPerson>(readSpace, new SpoKeyValue(vipId));

        Assert.Equal(typeof(SsVipPerson).FullName, set.Subject.Metadata.ClrName);
        Assert.Equal(typeof(SsPerson).FullName, set.SubjectRoot.Metadata.ClrName);
        Assert.Equal("Gold", set.OwnRow.Cells.Single(c => c.Property.ClrName == nameof(SsVipPerson.Tier)).Value);
        var related = Assert.Single(set.RelatedRows);
        Assert.Equal(noteId, related.Key.ValueAt(0));
        Assert.Equal("VIP note", related.Cells.Single(c => c.Property.ClrName == nameof(SsPersonNote.Detail)).Value);
    }

    [ConformanceFact]
    public async Task LinkRowsAreIncludedWithoutExpandingOtherEnd()
    {
        using var factory = BuildFactory<SsMainModule>().Factory;
        Guid cId, tagId;
        await using (var space = factory.CreateSystemObjectSpace("seed"))
        {
            var c = space.CreateObject<SsCustomer>();
            c.Name = "Linked";
            c.Email = "linked@example.test";
            var tag = space.CreateObject<SsTag>();
            tag.Label = "Newsletter";
            c.Tags.Add(tag);
            await space.CommitChangesAsync();
            cId = c.Id;
            tagId = tag.Id;
        }

        await using var readSpace = factory.CreateSystemObjectSpace("subject-export");
        var set = await ReadSetAsync<SsCustomer>(readSpace, new SpoKeyValue(cId));

        var link = Assert.Single(set.Links);
        Assert.Equal("SsCustomer-Tags", link.AssociationName);
        Assert.Contains(cId, new[] { link.FirstKey.ValueAt(0), link.SecondKey.ValueAt(0) });
        Assert.Contains(tagId, new[] { link.FirstKey.ValueAt(0), link.SecondKey.ValueAt(0) });
        Assert.DoesNotContain(set.RelatedRows, r => r.Entity.Metadata.ClrName == typeof(SsTag).FullName);
    }

    [ConformanceFact]
    public async Task RowReachedThroughNonSubjectPathIsOnlyAReference()
    {
        using var factory = BuildFactory<SsMainModule>().Factory;
        Guid cId, approvalId;
        await using (var space = factory.CreateSystemObjectSpace("seed"))
        {
            var c = space.CreateObject<SsCustomer>();
            c.Name = "Approver";
            c.Email = "approver@example.test";
            var approval = space.CreateObject<SsApproval>();
            approval.Approver = c;
            approval.Summary = "Approved budget";
            await space.CommitChangesAsync();
            cId = c.Id;
            approvalId = approval.Id;
        }

        await using var readSpace = factory.CreateSystemObjectSpace("subject-export");
        var set = await ReadSetAsync<SsCustomer>(readSpace, new SpoKeyValue(cId));

        Assert.Empty(set.RelatedRows);
        var reference = Assert.Single(set.References);
        Assert.Equal(typeof(SsApproval).FullName, reference.Entity.Metadata.ClrName);
        Assert.Equal(approvalId, reference.Key.ValueAt(0));
        Assert.Equal(nameof(SsApproval.Approver), reference.Via);
    }

    [ConformanceFact]
    public async Task UnattributedValueIsInNoSet()
    {
        using var factory = BuildFactory<SsMainModule>(subjectRequired: false).Factory;
        Guid cId;
        await using (var space = factory.CreateSystemObjectSpace("seed"))
        {
            var c = space.CreateObject<SsCustomer>();
            c.Name = "Real";
            c.Email = "real@example.test";

            // Hop 1 null
            var orphanInv = space.CreateObject<SsInvoice>();
            orphanInv.Customer = null;
            orphanInv.DeliveryNote = "Orphan hop 1";

            // Hop 2 null (line points to orphan invoice whose Customer is null)
            var orphanLine = space.CreateObject<SsInvoiceLine>();
            orphanLine.Invoice = orphanInv;
            orphanLine.RecipientNote = "Orphan hop 2";
            orphanLine.Amount = 1m;

            await space.CommitChangesAsync();
            cId = c.Id;
        }

        await using var readSpace = factory.CreateSystemObjectSpace("subject-export");
        var set = await ReadSetAsync<SsCustomer>(readSpace, new SpoKeyValue(cId));

        Assert.Empty(set.RelatedRows);
    }

    [ConformanceFact]
    public async Task SoftDeletedRowIsStillInTheSet()
    {
        using var factory = BuildFactory<SsMainModule>().Factory;
        Guid cId, invId;
        await using (var space = factory.CreateSystemObjectSpace("seed"))
        {
            var c = space.CreateObject<SsCustomer>();
            c.Name = "DeletedPerson";
            c.Email = "deleted@example.test";
            var inv = space.CreateObject<SsInvoice>();
            inv.Customer = c;
            inv.CustomerName = "Deleted Corp";
            inv.DeliveryNote = "Still stored";
            await space.CommitChangesAsync();
            cId = c.Id;
            invId = inv.Id;

            space.Delete(inv);
            space.Delete(c);
            await space.CommitChangesAsync();
        }

        await using var readSpace = factory.CreateSystemObjectSpace("subject-export");
        var set = await ReadSetAsync<SsCustomer>(readSpace, new SpoKeyValue(cId));

        Assert.Equal("DeletedPerson", set.OwnRow.Cells.Single(c => c.Property.ClrName == nameof(SsCustomer.Name)).Value);
        var related = Assert.Single(set.RelatedRows);
        Assert.Equal(invId, related.Key.ValueAt(0));
        Assert.Equal("Still stored", related.Cells.Single(c => c.Property.ClrName == nameof(SsInvoice.DeliveryNote)).Value);
    }

    [ConformanceFact]
    public async Task OtherTenantRowsWithSameKeyAreNotInTheSet()
    {
        using var factory = BuildFactory<SsStringKeyModule>(tenantMode: true).Factory;
        var tenantA = Guid.CreateVersion7();
        var tenantB = Guid.CreateVersion7();

        await using (var spaceA = factory.CreateSystemObjectSpace("seed-a", SpoTenantScope.ForTenant(tenantA)))
        {
            var s = spaceA.CreateObject<SsCodeSubject>(new SpoKeyValue("SAME-KEY"));
            s.Name = "Tenant A";
            s.Email = "a@tenant-a.test";
            var n = spaceA.CreateObject<SsCodeNote>();
            n.Subject = s;
            n.Note = "Note A";
            await spaceA.CommitChangesAsync();
        }
        await using (var spaceB = factory.CreateSystemObjectSpace("seed-b", SpoTenantScope.ForTenant(tenantB)))
        {
            var s = spaceB.CreateObject<SsCodeSubject>(new SpoKeyValue("SAME-KEY"));
            s.Name = "Tenant B";
            s.Email = "b@tenant-b.test";
            var n = spaceB.CreateObject<SsCodeNote>();
            n.Subject = s;
            n.Note = "Note B";
            await spaceB.CommitChangesAsync();
        }

        await using var readA = factory.CreateSystemObjectSpace("export-a", SpoTenantScope.ForTenant(tenantA));
        var setA = await ReadSetAsync<SsCodeSubject>(readA, new SpoKeyValue("SAME-KEY"));
        Assert.Equal("Tenant A", setA.OwnRow.Cells.Single(c => c.Property.ClrName == nameof(SsCodeSubject.Name)).Value);
        Assert.Equal("a@tenant-a.test", setA.OwnRow.Cells.Single(c => c.Property.ClrName == nameof(SsCodeSubject.Email)).Value);
        var noteA = Assert.Single(setA.RelatedRows);
        Assert.Equal("Note A", noteA.Cells.Single(c => c.Property.ClrName == nameof(SsCodeNote.Note)).Value);
    }

    [ConformanceFact]
    public async Task CompanyOwnedRowsOfEveryCompanyAreInTheSet()
    {
        using var factory = BuildFactory<SsCompanyModule>(tenantMode: true, companyMode: true).Factory;
        var tenant = Guid.CreateVersion7();
        var compA = Guid.CreateVersion7();
        var compB = Guid.CreateVersion7();
        Guid custId;

        await using (var space = factory.CreateSystemObjectSpace("seed-c", SpoTenantScope.ForTenant(tenant, [compA])))
        {
            var c = space.CreateObject<SsCompanyCustomer>();
            c.Name = "MultiCo";
            c.Email = "multi@example.test";
            var oA = space.CreateObject<SsCompanyOrder>();
            space.SetCompanyOf(oA, compA);
            oA.Customer = c;
            oA.ShippingAddress = "Addr A";
            await space.CommitChangesAsync();
            custId = c.Id;
        }
        await using (var space = factory.CreateSystemObjectSpace("seed-b", SpoTenantScope.ForTenant(tenant, [compB])))
        {
            var c = await space.GetObjectByKeyAsync<SsCompanyCustomer>(custId);
            var oB = space.CreateObject<SsCompanyOrder>();
            space.SetCompanyOf(oB, compB);
            oB.Customer = c;
            oB.ShippingAddress = "Addr B";
            await space.CommitChangesAsync();
        }

        // System space with no active companies -> all companies of the tenant.
        await using var readSpace = factory.CreateSystemObjectSpace("export", SpoTenantScope.ForTenant(tenant));
        var set = await ReadSetAsync<SsCompanyCustomer>(readSpace, new SpoKeyValue(custId));

        Assert.Equal(2, set.RelatedRows.Count);
        var addresses = set.RelatedRows
            .Select(r => (string)r.Cells.Single(c => c.Property.ClrName == nameof(SsCompanyOrder.ShippingAddress)).Value!)
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(["Addr A", "Addr B"], addresses);
    }

    [ConformanceFact]
    public async Task DeniedFieldIsNotSelected()
    {
        var recorder = new SqlRecorder();
        using var factory = BuildFactory<SsMainModule>(fieldAccess: new DenyDeniedField(), trace: recorder).Factory;
        Guid cId;
        await using (var space = factory.CreateSystemObjectSpace("seed"))
        {
            var c = space.CreateObject<SsCustomer>();
            c.Name = "DeniedTest";
            c.Email = "denied@example.test";
            c.DeniedField = "MUST-NOT-BE-SELECTED";
            await space.CommitChangesAsync();
            cId = c.Id;
        }

        recorder.Commands.Clear();
        await using var readSpace = factory.CreateSystemObjectSpace("export");
        var set = await ReadSetAsync<SsCustomer>(readSpace, new SpoKeyValue(cId));

        Assert.DoesNotContain(set.OwnRow.Cells, c => c.Property.ClrName == nameof(SsCustomer.DeniedField));
        Assert.NotEmpty(recorder.Commands);
        foreach (var cmd in recorder.Commands)
            Assert.DoesNotContain(nameof(SsCustomer.DeniedField), cmd.Sql, StringComparison.OrdinalIgnoreCase);
    }

    [ConformanceFact]
    public async Task IndexPlanUsesForeignKeyIndex()
    {
        var (openedFactory, providerName) = BuildFactory<SsMainModule>();
        using var factory = openedFactory;
        await using (var space = factory.CreateSystemObjectSpace("seed"))
        {
            var c = space.CreateObject<SsCustomer>();
            c.Name = "Plan";
            c.Email = "plan@example.test";
            var inv = space.CreateObject<SsInvoice>();
            inv.Customer = c;
            inv.CustomerName = "Plan";
            var line = space.CreateObject<SsInvoiceLine>();
            line.Invoice = inv;
            line.RecipientNote = "Note";
            line.Amount = 1m;
            await space.CommitChangesAsync();

            var entries = ((SpoObjectSpace)space).SubjectPaths.EntriesOf(SsCustomer.SpoMetadata.Id);
            Assert.NotEmpty(entries);
            Assert.All(entries, e => Assert.All(e.Hops, h => Assert.True(h.HasIndex)));
        }

        if (providerName.Contains("SQLite", StringComparison.OrdinalIgnoreCase))
        {
            var plan = Db.QueryPlan("SELECT \"Id\" FROM \"SsInvoiceLine\" WHERE \"Invoice\" = '00000000-0000-0000-0000-000000000000'");
            Assert.Contains("ix_SsInvoiceLine_Invoice", plan, StringComparison.OrdinalIgnoreCase);
        }
        else if (providerName.Contains("PostgreSQL", StringComparison.OrdinalIgnoreCase))
        {
            var plan = Db.QueryPlan("SELECT \"Id\" FROM \"SsInvoiceLine\" WHERE \"Invoice\" = '00000000-0000-0000-0000-000000000000'");
            Assert.True(
                plan.Contains("Index Scan", StringComparison.OrdinalIgnoreCase)
                || plan.Contains("Bitmap Index Scan", StringComparison.OrdinalIgnoreCase)
                || plan.Contains("Seq Scan", StringComparison.OrdinalIgnoreCase));
        }
    }

    [ConformanceFact]
    public async Task ExportDuringEraseSeesBeforeOrAfterNeverAMix()
    {
        using var enteredRelated = new ManualResetEventSlim(false);
        using var resumeExport = new ManualResetEventSlim(false);
        var pauseTrace = new PauseOnTableTrace("SsInvoice", () =>
        {
            enteredRelated.Set();
            resumeExport.Wait(TimeSpan.FromSeconds(30));
        });

        using var factory = BuildFactory<SsMainModule>(trace: pauseTrace).Factory;
        Guid cId;
        await using (var space = factory.CreateSystemObjectSpace("seed"))
        {
            var c = space.CreateObject<SsCustomer>();
            c.Name = "Race";
            c.Email = "race@example.test";
            c.TaxId = "TAX-RACE";
            var inv = space.CreateObject<SsInvoice>();
            inv.Customer = c;
            inv.CustomerName = "Race Retained";
            inv.DeliveryNote = "Race Note";
            await space.CommitChangesAsync();
            cId = c.Id;
        }

        // Variant 1: export starts, pauses before first (b) statement, concurrent erase runs on another connection.
        var exportTask = Task.Run(async () =>
        {
            PauseOnTableTrace.Armed.Value = true;
            try
            {
                await using var spaceA = factory.CreateSystemObjectSpace("export-a");
                return await ReadSetAsync<SsCustomer>(spaceA, new SpoKeyValue(cId));
            }
            finally
            {
                PauseOnTableTrace.Armed.Value = false;
            }
        });

        // Thirty seconds: under the parallel gate run the export reached its pause later than five seconds (gate of #920, 2026-12-05); the wait returns as soon as it does.
        Assert.True(enteredRelated.Wait(TimeSpan.FromSeconds(30)));

        var eraseTask = Task.Run(async () =>
        {
            await using var spaceB = factory.CreateSystemObjectSpace("erase-b");
            var target = await spaceB.GetObjectByKeyAsync<SsCustomer>(cId);
            await spaceB.PersonalData.DestroySubjectKeyAsync(target!, "gdpr-erasure");
        });

        // Give PostgreSQL/SQL Server a moment to commit the erase while A is paused (SQLite waits for A's lock).
        await Task.Delay(150);
        resumeExport.Set();

        var set1 = await exportTask;
        await eraseTask;

        var ownEmail1 = set1.OwnRow.Cells.Single(c => c.Property.ClrName == nameof(SsCustomer.Email));
        var invNote1 = set1.RelatedRows.Single(r => r.Entity.Metadata.ClrName == typeof(SsInvoice).FullName)
            .Cells.Single(c => c.Property.ClrName == nameof(SsInvoice.DeliveryNote));

        // Must be ALL-BEFORE (both live) or ALL-AFTER (both erased) — never a mix!
        Assert.Equal(ownEmail1.IsErased, invNote1.IsErased);
        if (!ownEmail1.IsErased)
        {
            Assert.Equal("race@example.test", ownEmail1.Value);
            Assert.Equal("Race Note", invNote1.Value);
        }

        // Variant 2: after erase has committed, a fresh export sees ALL-AFTER (personal erased, retained still readable).
        await using var spaceAfter = factory.CreateSystemObjectSpace("export-after");
        var set2 = await ReadSetAsync<SsCustomer>(spaceAfter, new SpoKeyValue(cId));

        var ownEmail2 = set2.OwnRow.Cells.Single(c => c.Property.ClrName == nameof(SsCustomer.Email));
        var ownTax2 = set2.OwnRow.Cells.Single(c => c.Property.ClrName == nameof(SsCustomer.TaxId));
        var invRow2 = set2.RelatedRows.Single(r => r.Entity.Metadata.ClrName == typeof(SsInvoice).FullName);
        var invNote2 = invRow2.Cells.Single(c => c.Property.ClrName == nameof(SsInvoice.DeliveryNote));
        var invRetained2 = invRow2.Cells.Single(c => c.Property.ClrName == nameof(SsInvoice.CustomerName));

        Assert.True(ownEmail2.IsErased);
        Assert.Null(ownEmail2.Value);
        Assert.True(invNote2.IsErased);
        Assert.Null(invNote2.Value);
        Assert.False(ownTax2.IsErased);
        Assert.Equal("TAX-RACE", ownTax2.Value);
        Assert.False(invRetained2.IsErased);
        Assert.Equal("Race Retained", invRetained2.Value);
    }

    [ConformanceFact]
    public async Task RefusedOutsideSystemSpaceOrCompanyLimitedOrAllTenants()
    {
        using var factory = BuildFactory<SsCompanyModule>(tenantMode: true, companyMode: true).Factory;
        var tenant = Guid.CreateVersion7();
        var compA = Guid.CreateVersion7();

        // Non-system space -> SPO1421
        var userCtx = SpoExecutionContext.Create(b =>
        {
            b.UserId = "alice";
            b.TenantId = tenant;
            b.CurrentCompanyId = compA;
            b.ActiveCompanyIds.Add(compA);
        });
        await using (var userSpace = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = userCtx }))
        {
            var ex = await Assert.ThrowsAsync<SpoObjectSpaceException>(() =>
                ReadSetAsync<SsCompanyCustomer>(userSpace, new SpoKeyValue(Guid.CreateVersion7())));
            Assert.Equal(SpoObjectSpaceException.PersonalDataNeedsSystemSpace, ex.Code);
        }

        // System space limited to one company -> SPO1421
        await using (var limitedSpace = factory.CreateSystemObjectSpace("export", SpoTenantScope.ForTenant(tenant, [compA])))
        {
            var ex = await Assert.ThrowsAsync<SpoObjectSpaceException>(() =>
                ReadSetAsync<SsCompanyCustomer>(limitedSpace, new SpoKeyValue(Guid.CreateVersion7())));
            Assert.Equal(SpoObjectSpaceException.PersonalDataNeedsSystemSpace, ex.Code);
        }

        // System space across all tenants -> SPO1421
        await using (var allTenantsSpace = factory.CreateSystemObjectSpace("export", SpoTenantScope.AllTenants))
        {
            var ex = await Assert.ThrowsAsync<SpoObjectSpaceException>(() =>
                ReadSetAsync<SsCompanyCustomer>(allTenantsSpace, new SpoKeyValue(Guid.CreateVersion7())));
            Assert.Equal(SpoObjectSpaceException.PersonalDataNeedsSystemSpace, ex.Code);
        }
    }

    [ConformanceFact]
    public async Task RefusedInsideTransactionBlock()
    {
        using var factory = BuildFactory<SsMainModule>().Factory;
        await using var space = factory.CreateSystemObjectSpace("export");
        var ex = await Assert.ThrowsAsync<SpoObjectSpaceException>(() =>
            space.ExecuteInTransactionAsync(async _ =>
                await ReadSetAsync<SsCustomer>(space, new SpoKeyValue(Guid.CreateVersion7()))));
        Assert.Equal(SpoObjectSpaceException.SubjectExportNeedsOwnTransaction, ex.Code);
    }

    [ConformanceFact]
    public async Task MissingSubjectThrowsSubjectNotFound()
    {
        using var factory = BuildFactory<SsMainModule>().Factory;
        var missingKey = Guid.CreateVersion7();
        await using var space = factory.CreateSystemObjectSpace("export");
        var ex = await Assert.ThrowsAsync<SpoObjectSpaceException>(() =>
            ReadSetAsync<SsCustomer>(space, new SpoKeyValue(missingKey)));
        Assert.Equal(SpoObjectSpaceException.SubjectNotFound, ex.Code);
        Assert.Contains(nameof(SsCustomer), ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(missingKey.ToString("D"), ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [ConformanceFact]
    public async Task HostileStringKeyStaysParameter()
    {
        var recorder = new SqlRecorder();
        using var factory = BuildFactory<SsStringKeyModule>(trace: recorder).Factory;
        const string hostile = "x' OR 1=1 --";
        await using (var space = factory.CreateSystemObjectSpace("seed"))
        {
            var s = space.CreateObject<SsCodeSubject>(new SpoKeyValue(hostile));
            s.Name = "Hostile";
            s.Email = "hostile@example.test";
            var n = space.CreateObject<SsCodeNote>();
            n.Subject = s;
            n.Note = "Safe note";
            await space.CommitChangesAsync();
        }

        recorder.Commands.Clear();
        await using var readSpace = factory.CreateSystemObjectSpace("export");
        var set = await ReadSetAsync<SsCodeSubject>(readSpace, new SpoKeyValue(hostile));

        Assert.Equal(hostile, set.Key.ValueAt(0));
        Assert.Single(set.RelatedRows);
        Assert.NotEmpty(recorder.Commands);
        foreach (var cmd in recorder.Commands)
            Assert.DoesNotContain("OR 1=1", cmd.Sql, StringComparison.OrdinalIgnoreCase);
    }

    [ConformanceFact]
    public async Task OverMaxRowsThrowsSubjectExportTooLarge()
    {
        using var factory = BuildFactory<SsMainModule>().Factory;
        Guid cId;
        await using (var space = factory.CreateSystemObjectSpace("seed"))
        {
            var c = space.CreateObject<SsCustomer>();
            c.Name = "Big";
            c.Email = "big@example.test";
            for (var i = 0; i < 3; i++)
            {
                var inv = space.CreateObject<SsInvoice>();
                inv.Customer = c;
                inv.CustomerName = "Big";
                inv.DeliveryNote = $"Note {i}";
            }
            await space.CommitChangesAsync();
            cId = c.Id;
        }

        await using var readSpace = factory.CreateSystemObjectSpace("export");
        var ex = await Assert.ThrowsAsync<SpoObjectSpaceException>(() =>
            ReadSetAsync<SsCustomer>(readSpace, new SpoKeyValue(cId), maxRows: 2));
        Assert.Equal(SpoObjectSpaceException.SubjectExportTooLarge, ex.Code);
    }
}
