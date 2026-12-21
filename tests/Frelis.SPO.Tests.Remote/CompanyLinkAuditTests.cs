using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Audit;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.Remote;

[SpoEntity("2b9c196a-aee4-485b-9e97-0907148c9510")]
[SpoCompanyOwned, SpoSecurityRelevant]
public sealed partial class CompanyAuditSecurityRow : SPOLiteObject<Guid>
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

public sealed class CompanyAuditSecurityModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [CompanyAuditSecurityRow.SpoMetadata];
}

[SpoEntity("c21e2210-bea7-45fc-9c3d-db5f240c2b9b")]
[SpoCompanyOwned]
public sealed partial class CompanyAuditSoftRow : SPOObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

public sealed class CompanyAuditSoftModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [CompanyAuditSoftRow.SpoMetadata];
}

/// <summary>Company-owned links must record the link row's company, also on the actual middle-tier commit route.</summary>
public abstract class CompanyLinkAuditTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly Guid Tenant = new("0195f3a0-0000-7000-8000-000000000b11");
    private static readonly Guid Current = new("0195f3a0-0000-7000-8000-000000000b12");
    private static readonly Guid Owner = new("0195f3a0-0000-7000-8000-000000000b13");
    private const string User = "link-audit-user";
    private ProviderDatabase Local => ((RemoteDatabase)Db).Inner;

    private static ISpoExecutionContext Context(Guid company, bool includeOwner = false) => SpoExecutionContext.Create(b =>
    {
        b.TenantId = Tenant;
        b.CurrentCompanyId = company;
        b.UserId = User;
        if (includeOwner)
            b.ActiveCompanyIds.Add(Owner);
    });

    private SpoModel Seed(SpoAuditLevel level, bool linkExists)
    {
        var model = new SpoModelBuilder().AddModule<CompanyModeModule>().UseTenantMode().UseCompanyMode()
            .UseAudit(level, a => a.NoSeals()).Build(NewProvider());
        using (var seed = Local.OpenObjectSpace(model, Context(Owner)))
        {
            seed.CreateObject<CmInvoice>(1).Text = "invoice";
            if (linkExists)
                seed.CreateObject<CmTag>("tag").Name = "tag";
            seed.CommitChanges();
        }
        // Seed the physical pair separately so the removal tests exercise removal even if link addition is broken.
        if (linkExists)
            Db.Execute($"INSERT INTO \"CmInvoiceTags\" (\"TenantId\", \"CompanyId\", \"CmInvoice\", \"CmTag\") VALUES ({Db.GuidLiteral(Tenant)}, {Db.GuidLiteral(Owner)}, 1, 'tag')");
        return model;
    }

    private void AssertLink(SpoAuditKind kind)
    {
        var row = Assert.Single(Db.Rows($"SELECT \"tenant_id\", \"company_id\", \"actor\", \"entity_id\", \"entity_key\", \"related_entity_id\", \"related_entity_key\" FROM \"spo_audit\" WHERE \"kind\" = {(int)kind}"));
        Assert.Equal(Tenant, Db.ToGuid(row[0]!));
        Assert.Equal(Owner, Db.ToGuid(row[1]!));
        Assert.Equal(User, row[2]);
        Assert.Equal(CmInvoice.SpoMetadata.Id.Value, Db.ToGuid(row[3]!));
        Assert.Equal("1", row[4]);
        Assert.Equal(CmTag.SpoMetadata.Id.Value, Db.ToGuid(row[5]!));
        Assert.Equal("tag", row[6]);
    }

    [ConformanceTheory]
    [InlineData(SpoAuditLevel.Changes, false, false)]
    [InlineData(SpoAuditLevel.Changes, true, false)]
    [InlineData(SpoAuditLevel.Changes, false, true)]
    [InlineData(SpoAuditLevel.Changes, true, true)]
    [InlineData(SpoAuditLevel.Reads, false, false)]
    [InlineData(SpoAuditLevel.Reads, true, false)]
    [InlineData(SpoAuditLevel.Reads, false, true)]
    [InlineData(SpoAuditLevel.Reads, true, true)]
    public async Task AddedLinkUsesOwnerCompanyForAnEndpointInsertedInTheSameCommit(SpoAuditLevel level, bool remote, bool async)
    {
        var model = Seed(level, linkExists: false);
        using var space = (remote ? Db : Local).OpenObjectSpace(model, Context(Current, includeOwner: true));
        var invoice = async ? (await space.GetObjectByKeyAsync<CmInvoice>(1))! : space.GetObjectByKey<CmInvoice>(1)!;
        var tag = space.CreateObject<CmTag>("tag");
        tag.Name = "tag";
        space.SetCompanyOf(tag, Owner);
        invoice.Tags.Add(tag);
        if (async)
            await space.CommitChangesAsync();
        else
            space.CommitChanges();
        AssertLink(SpoAuditKind.LinkAdded);
    }

    [ConformanceFact]
    public void OneLinkInsertBatchKeepsEachPairsCompany()
    {
        var model = Seed(SpoAuditLevel.Changes, linkExists: false);
        using var space = Local.OpenObjectSpace(model, Context(Current, includeOwner: true));
        var first = space.GetObjectByKey<CmInvoice>(1)!;
        var firstTag = space.CreateObject<CmTag>("owner-tag");
        space.SetCompanyOf(firstTag, Owner);
        first.Tags.Add(firstTag);
        var second = space.CreateObject<CmInvoice>(2);
        var secondTag = space.CreateObject<CmTag>("current-tag");
        second.Tags.Add(secondTag);
        space.CommitChanges();

        var rows = Db.Rows($"SELECT \"company_id\", \"entity_key\", \"related_entity_key\" FROM \"spo_audit\" WHERE \"kind\" = {(int)SpoAuditKind.LinkAdded} ORDER BY \"entity_key\"");
        Assert.Equal(2, rows.Count);
        Assert.Equal((Owner, "1", "owner-tag"), (Db.ToGuid(rows[0][0]!), (string)rows[0][1]!, (string)rows[0][2]!));
        Assert.Equal((Current, "2", "current-tag"), (Db.ToGuid(rows[1][0]!), (string)rows[1][1]!, (string)rows[1][2]!));
    }

    [ConformanceTheory]
    [InlineData(SpoAuditLevel.Changes, false, false, false)]
    [InlineData(SpoAuditLevel.Changes, false, false, true)]
    [InlineData(SpoAuditLevel.Changes, false, true, false)]
    [InlineData(SpoAuditLevel.Changes, false, true, true)]
    [InlineData(SpoAuditLevel.Changes, true, false, false)]
    [InlineData(SpoAuditLevel.Changes, true, false, true)]
    [InlineData(SpoAuditLevel.Changes, true, true, false)]
    [InlineData(SpoAuditLevel.Changes, true, true, true)]
    [InlineData(SpoAuditLevel.Reads, false, false, false)]
    [InlineData(SpoAuditLevel.Reads, false, false, true)]
    [InlineData(SpoAuditLevel.Reads, false, true, false)]
    [InlineData(SpoAuditLevel.Reads, false, true, true)]
    [InlineData(SpoAuditLevel.Reads, true, false, false)]
    [InlineData(SpoAuditLevel.Reads, true, false, true)]
    [InlineData(SpoAuditLevel.Reads, true, true, false)]
    [InlineData(SpoAuditLevel.Reads, true, true, true)]
    public async Task ExplicitLinkRemovalUsesOwnerCompanyWhetherAnEndpointIsDeletedOrKept(SpoAuditLevel level, bool remote, bool async, bool deleteEndpoint)
    {
        var model = Seed(level, linkExists: true);
        using var space = (remote ? Db : Local).OpenObjectSpace(model, Context(Current, includeOwner: true));
        var invoice = async ? (await space.GetObjectByKeyAsync<CmInvoice>(1))! : space.GetObjectByKey<CmInvoice>(1)!;
        var tag = async ? (await space.GetObjectByKeyAsync<CmTag>("tag"))! : space.GetObjectByKey<CmTag>("tag")!;
        invoice.Tags.Remove(tag);
        if (deleteEndpoint)
            space.Delete(tag);
        if (async)
            await space.CommitChangesAsync();
        else
            space.CommitChanges();
        AssertLink(SpoAuditKind.LinkRemoved);
    }

    [ConformanceTheory]
    [InlineData(SpoAuditLevel.Changes, false, false)]
    [InlineData(SpoAuditLevel.Changes, true, false)]
    [InlineData(SpoAuditLevel.Changes, false, true)]
    [InlineData(SpoAuditLevel.Changes, true, true)]
    [InlineData(SpoAuditLevel.Reads, false, false)]
    [InlineData(SpoAuditLevel.Reads, true, false)]
    [InlineData(SpoAuditLevel.Reads, false, true)]
    [InlineData(SpoAuditLevel.Reads, true, true)]
    public async Task DeletingOneEndpointRecordsTheRemovedPairWithoutLoadingTheOther(SpoAuditLevel level, bool remote, bool async)
    {
        var model = Seed(level, linkExists: true);
        using var space = (remote ? Db : Local).OpenObjectSpace(model, Context(Current, includeOwner: true));
        var invoice = async ? (await space.GetObjectByKeyAsync<CmInvoice>(1))! : space.GetObjectByKey<CmInvoice>(1)!;
        Assert.False(invoice.Tags.IsLoaded);
        space.Delete(invoice);
        if (async)
            await space.CommitChangesAsync();
        else
            space.CommitChanges();
        AssertLink(SpoAuditKind.LinkRemoved);
    }

    [ConformanceTheory]
    [InlineData(SpoAuditLevel.Changes, false, false)]
    [InlineData(SpoAuditLevel.Changes, true, false)]
    [InlineData(SpoAuditLevel.Changes, false, true)]
    [InlineData(SpoAuditLevel.Changes, true, true)]
    [InlineData(SpoAuditLevel.Reads, false, false)]
    [InlineData(SpoAuditLevel.Reads, true, false)]
    [InlineData(SpoAuditLevel.Reads, false, true)]
    [InlineData(SpoAuditLevel.Reads, true, true)]
    public async Task HardDeleteWithoutAPreviouslyReadCompanyKeepsTheRowCompanyInItsAudit(SpoAuditLevel level, bool remote, bool async)
    {
        var model = Seed(level, linkExists: false);
        using var space = (remote ? Db : Local).OpenObjectSpace(model, Context(Current, includeOwner: true));
        var invoice = async ? (await space.GetObjectByKeyAsync<CmInvoice>(1))! : space.GetObjectByKey<CmInvoice>(1)!;
        space.Delete(invoice);
        if (async)
            await space.CommitChangesAsync();
        else
            space.CommitChanges();
        var row = Assert.Single(Db.Rows($"SELECT \"company_id\", \"entity_id\", \"entity_key\" FROM \"spo_audit\" WHERE \"kind\" = {(int)SpoAuditKind.Delete}"));
        Assert.NotNull(row[0]);
        Assert.Equal(Owner, Db.ToGuid(row[0]!));
        Assert.Equal(CmInvoice.SpoMetadata.Id.Value, Db.ToGuid(row[1]!));
        Assert.Equal("1", row[2]);
    }


    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CascadedHardDeletesOfCompanyOwnedRowsKeepTheirCompany(bool remote)
    {
        var model = Seed(SpoAuditLevel.Changes, linkExists: false);
        using (var seed = Local.OpenObjectSpace(model, Context(Owner)))
        {
            var invoice = seed.GetObjectByKey<CmInvoice>(1)!;
            invoice.Lines.Add(seed.CreateObject<CmLine>(10));
            invoice.Note = seed.CreateObject<CmNote>(11);
            seed.CommitChanges();
        }
        using (var space = (remote ? Db : Local).OpenObjectSpace(model, Context(Current, includeOwner: true)))
        {
            space.Delete((await space.GetObjectByKeyAsync<CmInvoice>(1))!);
            await space.CommitChangesAsync();
        }
        var entries = Db.Rows($"SELECT \"company_id\", \"entity_id\" FROM \"spo_audit\" WHERE \"kind\" = {(int)SpoAuditKind.Delete}");
        Assert.Equal(3, entries.Count);
        Assert.All(entries, row => Assert.Equal(Owner, Db.ToGuid(row[0]!)));
        Assert.Equal(new[] { CmInvoice.SpoMetadata.Id.Value, CmLine.SpoMetadata.Id.Value, CmNote.SpoMetadata.Id.Value }.Order(),
            entries.Select(row => Db.ToGuid(row[1]!)).Order());
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SoftDeleteThenLocalPurgeKeepsTheOwnedRowCompany(bool remote)
    {
        var model = new SpoModelBuilder().AddModule<CompanyAuditSoftModule>().UseTenantMode().UseCompanyMode()
            .UseAudit(SpoAuditLevel.Changes, a => a.NoSeals()).Build(NewProvider());
        using (var seed = Local.OpenObjectSpace(model, Context(Owner)))
        {
            seed.CreateObject<CompanyAuditSoftRow>(1).Name = "purge";
            seed.CommitChanges();
        }
        using (var space = (remote ? Db : Local).OpenObjectSpace(model, Context(Current, includeOwner: true)))
        {
            space.Delete((await space.GetObjectByKeyAsync<CompanyAuditSoftRow>(1))!);
            await space.CommitChangesAsync();
        }
        // Purge is explicitly local-only; the previous soft-delete commit may have gone through the middle tier.
        using (var space = Local.OpenObjectSpace(model, Context(Current, includeOwner: true)))
        {
            space.Purge(await space.Query<CompanyAuditSoftRow>().OnlyDeleted().SingleAsync());
            await space.CommitChangesAsync();
        }
        foreach (var kind in new[] { SpoAuditKind.Delete, SpoAuditKind.Purge })
        {
            var company = Assert.Single(Db.Rows($"SELECT \"company_id\" FROM \"spo_audit\" WHERE \"kind\" = {(int)kind}"));
            Assert.Equal(Owner, Db.ToGuid(company[0]!));
        }
    }

    [ConformanceFact]
    public void CompanyOwnedBulkChangesKeepTheCompanyReturnedByEachRow()
    {
        var model = new SpoModelBuilder().AddModule<CompanyAuditSoftModule>().UseTenantMode().UseCompanyMode()
            .UseAudit(SpoAuditLevel.Changes, a => a.NoSeals()).Build(NewProvider());
        foreach (var (company, id) in new[] { (Owner, 1), (Current, 2) })
        {
            using var seed = Local.OpenObjectSpace(model, Context(company));
            seed.CreateObject<CompanyAuditSoftRow>(id).Name = "before";
            seed.CommitChanges();
        }
        using (var space = Local.OpenObjectSpace(model, Context(Current, includeOwner: true)))
        {
            Assert.Equal(2, space.Query<CompanyAuditSoftRow>().ExecuteUpdate(s => s.Set(row => row.Name, "after")));
            Assert.Equal(2, space.Query<CompanyAuditSoftRow>().ExecuteDelete());
            Assert.Equal(2, space.Query<CompanyAuditSoftRow>().OnlyDeleted().ExecuteDelete(purge: true));
        }
        foreach (var kind in new[] { SpoAuditKind.BulkUpdate, SpoAuditKind.BulkDelete, SpoAuditKind.BulkPurge })
        {
            var rows = Db.Rows($"SELECT \"company_id\", \"entity_key\" FROM \"spo_audit\" WHERE \"kind\" = {(int)kind} ORDER BY \"entity_key\"");
            Assert.Equal(2, rows.Count);
            Assert.Equal((Owner, "1"), (Db.ToGuid(rows[0][0]!), (string)rows[0][1]!));
            Assert.Equal((Current, "2"), (Db.ToGuid(rows[1][0]!), (string)rows[1][1]!));
        }
    }

    private sealed class FixedTenantKeys : ISpoTenantKeyProvider
    {
        public byte[]? GetRootKey(Guid tenantId) => Enumerable.Repeat((byte)73, 32).ToArray();
        public ValueTask<byte[]?> GetRootKeyAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(GetRootKey(tenantId));
    }

    [ConformanceFact]
    public void BoxedCompanyOwnedRowsUseTheSchemaCompanyEvenWithoutATypedRowSlot()
    {
        var model = new SpoModelBuilder().AddModule<BulkAuditCompanyModule>().UseTenantMode().UseCompanyMode()
            .UseTenantKeys(new FixedTenantKeys()).UseAudit(SpoAuditLevel.Changes, a => a.NoSeals()).Build(NewProvider());
        using (var space = Local.OpenObjectSpace(model, Context(Current, includeOwner: true)))
        {
            var row = space.CreateObject<BaCompany>(1);
            row.Amount = 1;
            space.SetCompanyOf(row, Owner);
            space.CommitChanges();
        }
        using (var space = Local.OpenObjectSpace(model, Context(Current, includeOwner: true)))
        {
            var row = space.GetObjectByKey<BaCompany>(1)!;
            row.Amount = 2;
            space.CommitChanges();
            space.Delete(row);
            space.CommitChanges();
        }
        using (var space = Local.OpenObjectSpace(model, Context(Current, includeOwner: true)))
        {
            space.Purge(space.Query<BaCompany>().OnlyDeleted().Single());
            space.CommitChanges();
        }
        foreach (var kind in new[] { SpoAuditKind.Create, SpoAuditKind.Update, SpoAuditKind.Delete, SpoAuditKind.Purge })
        {
            var row = Assert.Single(Db.Rows($"SELECT \"company_id\" FROM \"spo_audit\" WHERE \"kind\" = {(int)kind}"));
            Assert.Equal(Owner, Db.ToGuid(row[0]!));
        }
    }

    [ConformanceFact]
    public async Task ACompanyOwnedChangeWithoutACompanyFailsTheAuditWrite()
    {
        var model = Seed(SpoAuditLevel.Changes, linkExists: false);
        using (var connection = Local.OpenConnection(model.Provider))
        using (var transaction = connection.BeginTransaction())
        {
            var info = model.FindEntity(CmInvoice.SpoMetadata.Id.Value)!;
            var item = new AuditWriter.ChangeItem(null, info, null, null, SpoChangeOperation.Deleted, null, KeyText: "1");
            var error = await Assert.ThrowsAsync<SpoObjectSpaceException>(() => AuditWriter.WriteChangesAsync(
                true, model, connection, transaction, Context(Owner), null, null, [item], null, default).AsTask());
            Assert.Equal(SpoObjectSpaceException.UnscopedStatement, error.Code);
        }
        Assert.Empty(Db.Rows($"SELECT \"id\" FROM \"spo_audit\" WHERE \"kind\" = {(int)SpoAuditKind.Delete}"));
    }

    private sealed class AuditReaderAccess : ISpoAuditAccess
    {
        public Task<bool> IsAllowedAsync(ISpoExecutionContext context, SpoAuditPermission permission, CancellationToken cancellationToken = default) =>
            Task.FromResult(permission == SpoAuditPermission.Read);
    }

    private ISpoObjectSpaceFactory AuditFactory(SpoAuditLevel level) => Local.CreateFactory(
        new SpoModelBuilder().AddModule<CompanyModeModule>().UseTenantMode().UseCompanyMode().UseAudit(level, a => a.NoSeals()).Define(),
        o => { o.AllowSystemObjectSpace = true; o.UseAuditAccess(new AuditReaderAccess()); });

    private static ISpoExecutionContext LegacyContext() => SpoExecutionContext.Create(b =>
    {
        b.TenantId = Tenant;
        b.UserId = User;
    });

    // Recreate the historical row shape with a real entry hash and no modification to an existing audit row.
    private async Task<Guid> LegacyEntry(SpoModel model, EntityMetadata entity, string key, SpoAuditKind kind)
    {
        using var connection = Local.OpenConnection(model.Provider);
        return (await AuditWriter.WriteAdminEntryAsync(true, model, connection, null, LegacyContext(), null,
            kind, entity.Id.Value, entity.ClrName, key, "legacy company unavailable", default, companyIndependent: true))!.Value;
    }

    [ConformanceFact]
    public async Task ACompanyReaderCannotSeeLegacyNullCompanyRowsOfAnOwnedClass()
    {
        var model = Seed(SpoAuditLevel.Reads, linkExists: false);
        var hidden = await LegacyEntry(model, CmInvoice.SpoMetadata, "1", SpoAuditKind.Delete);
        var shared = await LegacyEntry(model, CmCountry.SpoMetadata, "1", SpoAuditKind.Delete);
        using (var connection = Local.OpenConnection(model.Provider))
            await ReadAuditRecorder.RecordAsync(true, model, connection, null, null, LegacyContext(), null,
                CmInvoice.SpoMetadata.Id.Value, CmInvoice.SpoMetadata.ClrName, "get-by-key", 1, ["1"], default);
        using var factory = AuditFactory(SpoAuditLevel.Reads);
        foreach (var company in new[] { Current, Owner })
        {
            using var reader = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = Context(company) });
            var query = reader.Audit.Query().ByKind(SpoAuditKind.Delete);
            var entry = Assert.Single(await query.ToListAsync());
            Assert.Equal(shared, entry.Id);
            Assert.Equal(1L, await query.CountAsync());
            Assert.DoesNotContain(await reader.Audit.ReadsOfAsync<CmInvoice>(1), e => e.CompanyId is null);
        }
        using (var reader = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = Context(Owner) }))
        {
            var invoice = (await reader.GetObjectByKeyAsync<CmInvoice>(1))!;
            Assert.DoesNotContain(await reader.Audit.ForObjectAsync(invoice), e => e.Id == hidden);
        }
        using var sys = factory.CreateSystemObjectSpace("legacy-audit-test", SpoTenantScope.ForTenant(Tenant, [Owner, Current]));
        Assert.Contains(await sys.Audit.Query().ByKind(SpoAuditKind.Delete).ToListAsync(), e => e.Id == hidden);
        Assert.Contains(await sys.Audit.ReadsOfAsync<CmInvoice>(1), e => e.CompanyId is null);
    }

    [ConformanceFact]
    public async Task HiddenLegacyHistoryRefusesReconstructionAndRevert()
    {
        var model = Seed(SpoAuditLevel.Values, linkExists: false);
        using var factory = AuditFactory(SpoAuditLevel.Values);
        using var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = Context(Owner) });
        var invoice = (await space.GetObjectByKeyAsync<CmInvoice>(1))!;
        invoice.Text = "changed";
        await space.CommitChangesAsync();
        var updated = Assert.Single(await space.Audit.Query().ByEntity<CmInvoice>().ByKind(SpoAuditKind.Update).ToListAsync());
        // A later old row lacks its company; silently skipping it can manufacture the wrong history.
        await Task.Delay(20);
        _ = await LegacyEntry(model, CmInvoice.SpoMetadata, "1", SpoAuditKind.Update);
        var stateError = Assert.Throws<SpoObjectSpaceException>(() => space.Audit.GetStateAt(invoice, updated.OccurredAtUtc.AddTicks(-1)));
        var laterStateError = Assert.Throws<SpoObjectSpaceException>(() => space.Audit.GetStateAt(invoice, updated.OccurredAtUtc.AddTicks(7)));
        Assert.Equal(SpoObjectSpaceException.AuditAccessDenied, laterStateError.Code);
        var revertError = Assert.Throws<SpoObjectSpaceException>(() => space.Audit.Revert(invoice, updated.TransactionId));
        Assert.Equal(SpoObjectSpaceException.AuditAccessDenied, stateError.Code);
        Assert.Equal(SpoObjectSpaceException.AuditAccessDenied, revertError.Code);
        Assert.DoesNotContain("legacy company unavailable", stateError.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("legacy company unavailable", revertError.Message, StringComparison.Ordinal);
        Assert.Equal("changed", invoice.Text);
    }

    [ConformanceFact]
    public async Task CompanyReadersSeeOnlyTheHashOfAnIndependentRawWrite()
    {
        var model = Seed(SpoAuditLevel.Changes, linkExists: false);
        using (var connection = Local.OpenConnection(model.Provider))
        using (var transaction = connection.BeginTransaction())
        {
            var info = model.FindEntity(CmInvoice.SpoMetadata.Id.Value)!;
            await UnauditedWriteGuard.RecordRawWriteAsync(true, model, connection, transaction, Context(Owner), null,
                [info], [info], 123, "0123456789abcdef", "private company repair", default);
            transaction.Commit();
        }
        using var factory = AuditFactory(SpoAuditLevel.Changes);
        using (var reader = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = Context(Current) }))
        {
            var entry = Assert.Single(await reader.Audit.Query().ByKind(SpoAuditKind.RawWrite).ToListAsync());
            Assert.Null(entry.CompanyId);
            Assert.Equal(CmInvoice.SpoMetadata.Id.Value, entry.EntityId);
            Assert.Equal(User, entry.Actor);
            Assert.Equal("raw-write: hash=0123456789abcdef", entry.Reason);
        }
        using var sys = factory.CreateSystemObjectSpace("raw-audit-test", SpoTenantScope.ForTenant(Tenant, [Owner, Current]));
        var complete = Assert.Single(await sys.Audit.Query().ByKind(SpoAuditKind.RawWrite).ToListAsync());
        Assert.Contains("rows=123", complete.Reason);
        Assert.Contains("private company repair", complete.Reason);
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StagedCompanySecurityEventUsesTheCommitCompany(bool async)
    {
        var model = new SpoModelBuilder().AddModule<CompanyAuditSecurityModule>().UseTenantMode().UseCompanyMode()
            .UseAudit(SpoAuditLevel.Changes, a => a.NoSeals()).Build(NewProvider());
        using var space = Local.OpenObjectSpace(model, Context(Current, includeOwner: true));
        var key = Guid.NewGuid();
        var item = space.CreateObject<CompanyAuditSecurityRow>(key);
        item.Name = "changed";
        space.SetCompanyOf(item, Owner);
        space.ObjectSaving += (_, e) => space.Audit.StageSecurityEvent(SpoAuditKind.PasswordChanged, e.Object);
        if (async)
            await space.CommitChangesAsync();
        else
            space.CommitChanges();
        var row = Assert.Single(Db.Rows($"SELECT \"company_id\", \"entity_id\", \"entity_key\" FROM \"spo_audit\" WHERE \"kind\" = {(int)SpoAuditKind.PasswordChanged}"));
        Assert.Equal(Owner, Db.ToGuid(row[0]!));
        Assert.Equal(CompanyAuditSecurityRow.SpoMetadata.Id.Value, Db.ToGuid(row[1]!));
        Assert.Equal(key.ToString("D"), row[2]);
    }
}
