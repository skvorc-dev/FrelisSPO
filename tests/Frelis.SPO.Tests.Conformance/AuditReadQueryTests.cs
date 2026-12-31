using System.Globalization;
using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Audit;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("7a1b2c3d-4e5f-4a6b-8c7d-000000001581")]
[SpoAudit(SpoAuditLevel.Reads)]
public sealed partial class AuditPatient : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(100)] public string Code { get => field; set => SetPropertyValue(nameof(Code), ref field, value); } = "";
    [SpoField(2), SpoMaxLength(200)] public string Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); } = "";
}

[SpoEntity("7a1b2c3d-4e5f-4a6b-8c7d-000000001582")]
[SpoAudit(SpoAuditLevel.Values)]
public sealed partial class AuditNonReadItem : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(100)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";
}

public sealed class AuditReadsModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
    [
        AuditPatient.SpoMetadata,
        AuditNonReadItem.SpoMetadata,
    ];
}

/// <summary>
/// Conformance tests for level Reads A: query, page, cursor page, projection, aggregate, read key cap &amp; truncation,
/// sanitized filter text with ? placeholders, identity-map hit exclusion, and Block-mode fail-closed behavior (D-92, card P1.F15.8).
/// </summary>
public abstract class AuditReadQueryTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    [ConformanceFact]
    public async Task AuditObjectKeysAndTransactionIdsOnlyFindTheCurrentTenantsEntries()
    {
        var definition = new SpoModelBuilder().AddModule<AuditReadsModule>()
            .UseTenantMode().UseAudit(SpoAuditLevel.Reads, audit => audit.NoSeals()).Define();
        var provider = Db.CreateProvider();
        using var factory = SpoDataLayers.Create(layers => layers.Default(
            definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString,
            options => options.AllowSystemObjectSpace = true));
        var ownTenant = Guid.CreateVersion7();
        var foreignTenant = Guid.CreateVersion7();

        async Task<AuditPatient> WriteAndReadAsync(Guid tenant)
        {
            using var seed = factory.CreateSystemObjectSpace("seed audit", SpoTenantScope.ForTenant(tenant));
            var patient = seed.CreateObject<AuditPatient>();
            patient.Code = "case";
            await seed.CommitChangesAsync();
            using var read = factory.CreateObjectSpace(new SpoObjectSpaceOptions
            {
                Context = SpoExecutionContext.Create(context => { context.TenantId = tenant; context.UserId = "reader"; }),
            });
            Assert.NotNull(await read.GetObjectByKeyAsync<AuditPatient>(patient.Id));
            return patient;
        }

        var patient = await WriteAndReadAsync(ownTenant);
        var otherPatient = await WriteAndReadAsync(foreignTenant);
        using var own = factory.CreateSystemObjectSpace("own audit", SpoTenantScope.ForTenant(ownTenant));
        using var other = factory.CreateSystemObjectSpace("other audit", SpoTenantScope.ForTenant(foreignTenant));

        var ownEntry = Assert.Single(await own.Audit.ForObjectAsync(patient), entry => entry.Kind == SpoAuditKind.Create);
        var foreignEntry = Assert.Single(await other.Audit.ForObjectAsync(otherPatient), entry => entry.Kind == SpoAuditKind.Create);
        Assert.NotEmpty(await own.Audit.ReadsOfAsync<AuditPatient>(patient.Id));
        Assert.NotEmpty(await other.Audit.ReadsOfAsync<AuditPatient>(otherPatient.Id));
        Assert.Empty(await own.Audit.ReadsOfAsync<AuditPatient>(otherPatient.Id));
        Assert.Empty(await own.Audit.ForObjectAsync(otherPatient));
        Assert.Single(await own.Audit.Query().ByTransaction(ownEntry.TransactionId).ByKind(SpoAuditKind.Create).ToListAsync());
        Assert.Empty(await own.Audit.Query().ByTransaction(foreignEntry.TransactionId).ToListAsync());
        Assert.Equal(0L, await own.Audit.Query().ByEntity<AuditPatient>().ByEntityKey(otherPatient.Id.ToString("D")).CountAsync());

        var denied = await Assert.ThrowsAsync<SpoObjectSpaceException>(() => own.Audit.DecryptAsync([foreignEntry]));
        Assert.Equal(SpoObjectSpaceException.AuditAccessDenied, denied.Code);
    }

    private long Count(string sql) => Convert.ToInt64(Db.Scalar(sql), CultureInfo.InvariantCulture);

    private string? Text(string sql)
    {
        var v = Db.Scalar(sql);
        return v is null || v is DBNull ? null : Convert.ToString(v, CultureInfo.InvariantCulture);
    }

    [ConformanceFact]
    public async Task QueryPageCursorProjectionAggregateAndKeyCapAreRecordedWithoutLeakingFilterValues()
    {
        var provider = NewProvider();
        var definition = new SpoModelBuilder()
            .AddModule<AuditReadsModule>()
            .UseAudit(SpoAuditLevel.Basic, o => o.ReadKeyCap(2).NoSeals())
            .Define();
        using var factory = SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString));
        await factory.ActivateAsync();
        var ctx = SpoExecutionContext.Create(b => b.UserId = "doctor");

        Guid firstId;
        using (var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = ctx }))
        {
            for (var i = 1; i <= 4; i++)
            {
                var p = space.CreateObject<AuditPatient>();
                p.Code = $"P-{i}";
                p.Note = $"note-{i}";
            }
            var other = space.CreateObject<AuditNonReadItem>();
            other.Title = "ValuesOnly";
            await space.CommitChangesAsync();
            firstId = space.Query<AuditPatient>().OrderBy(p => p.Code).First().Id;
        }

        // Clear any reads from seeding's First() by tracking baseline.
        var baselineReads = Count($"SELECT COUNT(*) FROM \"{AuditTables.ReadName}\"");
        var baselineKeys = Count($"SELECT COUNT(*) FROM \"{AuditTables.ReadKeyName}\"");

        // 1. Full query returning 4 rows with ReadKeyCap(2): 1 read row (row_count=4, truncated=true) and exactly 2 key rows.
        using (var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = ctx }))
        {
            var list = space.Query<AuditPatient>().OrderBy(p => p.Code).ToList();
            Assert.Equal(4, list.Count);

            // Identity-map hit on already-loaded object writes 0 additional read rows.
            var beforeHit = Count($"SELECT COUNT(*) FROM \"{AuditTables.ReadName}\"");
            var again = await space.GetObjectByKeyAsync<AuditPatient>(firstId);
            Assert.NotNull(again);
            Assert.Equal(beforeHit, Count($"SELECT COUNT(*) FROM \"{AuditTables.ReadName}\""));
        }

        Assert.Equal(baselineReads + 1, Count($"SELECT COUNT(*) FROM \"{AuditTables.ReadName}\""));
        Assert.Equal(baselineKeys + 2, Count($"SELECT COUNT(*) FROM \"{AuditTables.ReadKeyName}\""));
        Assert.Equal(1L, Count($"SELECT COUNT(*) FROM \"{AuditTables.ReadName}\" WHERE \"row_count\" = 4"));
        Assert.True(Convert.ToBoolean(Db.Scalar($"SELECT \"truncated\" FROM \"{AuditTables.ReadName}\" WHERE \"row_count\" = 4"), CultureInfo.InvariantCulture));

        // 2. Hostile filter values never appear in filter_text.
        using (var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = ctx }))
        {
            const string hostile1 = "' OR 1=1 --";
            const string hostile2 = "%_";
            const string hostile3 = "; DROP TABLE x";
            _ = space.Query<AuditPatient>().Where(p => p.Code == hostile1 || p.Note.Contains(hostile2) || p.Code == hostile3).ToList();
            _ = space.Query<AuditPatient>().Where(p => p.Code == "P-1").Select(p => p.Code).ToList();
            _ = space.Query<AuditPatient>().Where(p => p.Code == "P-1").Count();
            _ = space.Query<AuditPatient>().OrderBy(p => p.Code).ToPage(1, 2);
            _ = space.Query<AuditPatient>().OrderBy(p => p.Code).ToPageAfter(null, 2);

            // Class below Reads writes nothing.
            var beforeNonRead = Count($"SELECT COUNT(*) FROM \"{AuditTables.ReadName}\"");
            _ = space.Query<AuditNonReadItem>().ToList();
            Assert.Equal(beforeNonRead, Count($"SELECT COUNT(*) FROM \"{AuditTables.ReadName}\""));
        }

        Assert.Equal(0L, Count($"SELECT COUNT(*) FROM \"{AuditTables.ReadName}\" WHERE \"filter_text\" LIKE '%OR 1=1%' OR \"filter_text\" LIKE '%DROP TABLE%' OR \"filter_text\" LIKE '%P-1%'"));
        Assert.True(Count($"SELECT COUNT(*) FROM \"{AuditTables.ReadName}\" WHERE \"filter_text\" LIKE 'projection:%'") >= 1);
        Assert.True(Count($"SELECT COUNT(*) FROM \"{AuditTables.ReadName}\" WHERE \"filter_text\" LIKE 'aggregate:%'") >= 1);
        Assert.True(Count($"SELECT COUNT(*) FROM \"{AuditTables.ReadName}\" WHERE \"filter_text\" LIKE 'cursor%'") >= 1);
    }

    [ConformanceFact]
    public async Task BlockModeFailsClosedWhenReadAuditTableIsUnavailable()
    {
        var provider = NewProvider();
        var definition = new SpoModelBuilder()
            .AddModule<AuditReadsModule>()
            .UseAudit(SpoAuditLevel.Basic, o => o.ReadAuditFailure(SpoAuditFailure.Block).NoSeals())
            .Define();
        using var factory = SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString));
        await factory.ActivateAsync();
        var ctx = SpoExecutionContext.Create(b => b.UserId = "doctor");

        using (var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = ctx }))
        {
            var p = space.CreateObject<AuditPatient>();
            p.Code = "P-1";
            await space.CommitChangesAsync();
        }

        // Drop spo_audit_read so inserting the read audit row fails.
        Db.Execute($"DROP TABLE \"{AuditTables.ReadName}\"");

        using (var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = ctx }))
        {
            Assert.ThrowsAny<Exception>(() => space.Query<AuditPatient>().ToList());
        }
    }
}
