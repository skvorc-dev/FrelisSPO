using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Audit;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("7a1b2c3d-4e5f-4a6b-8c7d-000000001521")]
public sealed partial class AuditSchemaItem : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(100)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

public sealed class AuditSchemaModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [AuditSchemaItem.SpoMetadata];
}

/// <summary>Audit trail tables, indexes, and FrankenSPO-owned migration streams on every provider (card P1.F15.2).</summary>
public abstract class AuditSchemaTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    [ConformanceFact]
    public void BasicOnlyModelCreatesNoAuditTables()
    {
        var model = new SpoModelBuilder()
            .AddModule<AuditSchemaModule>()
            .Build(NewProvider());
        Assert.Null(model.AuditTable);
        Assert.Null(model.AuditValueTable);
        Assert.Null(model.AuditSealTable);
        Assert.Null(model.AuditReadTable);
        Assert.Null(model.AuditReadKeyTable);
        Assert.DoesNotContain(model.Schema.Tables, t => AuditTables.KindOf(t.Name) != AuditTableKind.None);
    }

    [ConformanceFact]
    public async Task ValuesModelCreatesCoreAuditTablesWithoutReadTablesAndPassesCheckOnly()
    {
        var provider = NewProvider();
        var definition = new SpoModelBuilder()
            .AddModule<AuditSchemaModule>()
            .UseAudit(SpoAuditLevel.Values, a => a.NoSeals())
            .Define();
        using (var factory = SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString)))
        {
            await factory.ActivateAsync();
        }

        // CheckOnly on the same database passes.
        var checkDef = new SpoModelBuilder()
            .AddModule<AuditSchemaModule>()
            .UseAudit(SpoAuditLevel.Values, a => a.NoSeals())
            .UseSchemaMode(SpoSchemaMode.CheckOnly)
            .Define();
        using var checkFactory = SpoDataLayers.Create(d => d.Default(checkDef, provider, provider.HasConnectionSource ? null : Db.ConnectionString));
        await checkFactory.ActivateAsync();

        var model = definition.Bind(provider);
        Assert.NotNull(model.AuditTable);
        Assert.NotNull(model.AuditValueTable);
        Assert.NotNull(model.AuditSealTable);
        Assert.Null(model.AuditReadTable);
        Assert.Null(model.AuditReadKeyTable);
    }

    [ConformanceFact]
    public async Task ReadsModelInTenantAndCompanyModeCreatesAllFiveTablesAndMigratesCleanly()
    {
        var provider = NewProvider();
        var migrated = new SpoModelBuilder()
            .AddModule<AuditSchemaModule>()
            .UseTenantMode()
            .UseCompanyMode()
            .UseTablePrefix("app_")
            .UseAudit(SpoAuditLevel.Reads, a => a.NoSeals())
            .UseSchemaMode(SpoSchemaMode.Migrate)
            .Define();
        using (var factory = SpoDataLayers.Create(d => d.Default(migrated, provider, provider.HasConnectionSource ? null : Db.ConnectionString)))
        {
            await factory.MigrateAsync();
        }

        // CheckOnly verifies every audit table and index matches CreateOrCheck.
        var checkDef = new SpoModelBuilder()
            .AddModule<AuditSchemaModule>()
            .UseTenantMode()
            .UseCompanyMode()
            .UseTablePrefix("app_")
            .UseAudit(SpoAuditLevel.Reads, a => a.NoSeals())
            .UseSchemaMode(SpoSchemaMode.CheckOnly)
            .Define();
        using var checkFactory = SpoDataLayers.Create(d => d.Default(checkDef, provider, provider.HasConnectionSource ? null : Db.ConnectionString));
        await checkFactory.ActivateAsync();

        var model = migrated.Bind(provider);
        Assert.Equal("app_spo_audit", model.AuditTable!.Name);
        Assert.Equal("app_spo_audit_value", model.AuditValueTable!.Name);
        Assert.Equal("app_spo_audit_seal", model.AuditSealTable!.Name);
        Assert.Equal("app_spo_audit_read", model.AuditReadTable!.Name);
        Assert.Equal("app_spo_audit_read_key", model.AuditReadKeyTable!.Name);
        Assert.Contains(model.AuditTable.Columns, c => c.Name == AuditTables.TenantId);
        Assert.Contains(model.AuditTable.Columns, c => c.Name == AuditTables.CompanyId);
    }
}
