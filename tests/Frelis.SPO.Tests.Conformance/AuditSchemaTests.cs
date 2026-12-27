using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Audit;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Sql;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("7a1b2c3d-4e5f-4a6b-8c7d-000000001521")]
public sealed partial class AuditSchemaItem : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(100)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

[SpoEntity("aebe640b-f3bc-40d1-82fb-45b4104da19d", Table = "custom_spo_audit")]
public sealed partial class AuditNamedApplicationItem : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(100)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

public sealed class AuditNamedApplicationModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [AuditNamedApplicationItem.SpoMetadata];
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
        Assert.DoesNotContain(model.Schema.Tables, t => t.AuditKind != AuditTableKind.None);
    }

    [ConformanceTheory]
    [InlineData(SpoSchemaMode.CreateOrCheck)]
    [InlineData(SpoSchemaMode.Migrate)]
    public async Task ApplicationTableWithAnAuditSuffixSupportsNormalUpdates(SpoSchemaMode mode)
    {
        var provider = NewProvider();
        var definition = new SpoModelBuilder()
            .AddModule<AuditNamedApplicationModule>()
            .UseAudit(SpoAuditLevel.Changes, a => a.NoSeals())
            .UseSchemaMode(mode)
            .Define();
        using var factory = SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString));
        if (mode == SpoSchemaMode.Migrate)
            await factory.MigrateAsync();

        using (var space = factory.CreateObjectSpace())
        {
            var item = space.CreateObject<AuditNamedApplicationItem>();
            item.Name = "created";
            await space.CommitChangesAsync();
            item.Name = "updated";
            await space.CommitChangesAsync();
        }

        using var read = factory.CreateObjectSpace();
        Assert.Equal("updated", Assert.Single(read.Query<AuditNamedApplicationItem>().ToList()).Name);
    }

    [ConformanceTheory]
    [InlineData(false, SpoSchemaMode.CreateOrCheck, false, false)]
    [InlineData(true, SpoSchemaMode.CreateOrCheck, false, false)]
    [InlineData(false, SpoSchemaMode.Migrate, false, false)]
    [InlineData(true, SpoSchemaMode.Migrate, false, false)]
    [InlineData(true, SpoSchemaMode.Migrate, true, false)]
    [InlineData(true, SpoSchemaMode.Migrate, false, true)]
    public async Task ExistingAuditSchemaCanBeCheckedAndReconciled(bool useAsync, SpoSchemaMode repairMode, bool script, bool adopted)
    {
        var provider = NewProvider();
        var dialect = ((ISqlDialectProvider)provider).Dialect;
        SpoModelDefinition Definition(SpoSchemaMode mode) => new SpoModelBuilder()
            .AddModule<AuditSchemaModule>()
            .UseAudit(SpoAuditLevel.Changes, a => a.NoSeals())
            .UseSchemaMode(mode)
            .Define();
        var check = Definition(SpoSchemaMode.CheckOnly);
        var schema = check.Bind(provider).Schema;
        foreach (var table in schema.Tables)
        {
            Db.Execute(dialect.RenderCreateTable(table));
            if (provider.Name != "SQL Server")
                foreach (var index in table.Indexes)
                    Db.Execute($"CREATE {(index.IsUnique ? "UNIQUE " : "")}INDEX {dialect.QuoteIdentifier(index.Name)} "
                        + $"ON {dialect.QuoteTable(table.Name)} ({string.Join(", ", index.Columns.Select(dialect.QuoteIdentifier))})");
        }

        using (var factory = Db.CreateFactory(check))
        {
            if (provider.Name == "SQLite")
                await Activate(factory);
            else
            {
                var mismatch = await Assert.ThrowsAsync<SpoSchemaMismatchException>(() => Activate(factory));
                Assert.Equal("SPO1004", mismatch.Code);
                Assert.Equal(3, mismatch.Differences.Count);
                Assert.All(mismatch.Differences, diff => Assert.Equal(SpoSchemaMismatchKind.AuditGuardMissing, diff.Kind));
            }
        }
        var repairDefinition = Definition(repairMode);
        using (var repair = Db.CreateFactory(repairDefinition))
        {
            if (repairMode == SpoSchemaMode.Migrate)
            {
                var history = repairDefinition.Bind(provider).Schema.History!;
                var columns = history.Table.Columns.Select(static column => column.Name == "stream" ? column with { MaxLength = 100 } : column);
                Db.Execute(dialect.RenderCreateTable(new SchemaTable(history.TableName, columns, history.Table.PrimaryKey)));
                var renderer = new MigrationScriptSql(dialect, static (_, value, _) => value ?? DBNull.Value, [], "COMMIT");
                foreach (var record in history.InstallRecords())
                    Db.Execute(renderer.InsertHistory(history, adopted ? record with { Kind = "adopted", AdoptedFrom = "existing" } : record));

                using var requireCurrent = Db.CreateFactory(Definition(SpoSchemaMode.RequireCurrent));
                if (adopted && provider.Name != "SQLite")
                {
                    var mismatch = await Assert.ThrowsAsync<SpoSchemaMismatchException>(() => Activate(requireCurrent));
                    Assert.Equal(SpoSchemaMismatchKind.AuditGuardMissing, mismatch.Kind);
                }
                else
                    await Activate(requireCurrent);

                if (script)
                {
                    var repairScript = await repair.GenerateMigrationScriptAsync();
                    Assert.Equal(provider.Name == "SQLite", repairScript.IsEmpty);
                    if (!repairScript.IsEmpty)
                        Db.Execute(repairScript.Sql);
                    Assert.True(repair.GenerateMigrationScript().IsEmpty);
                }
                else if (useAsync)
                    await repair.MigrateAsync();
                else
                    repair.Migrate();
            }
            else
                await Activate(repair);
        }
        using var verify = Db.CreateFactory(check);
        await Activate(verify);

        async Task Activate(Frelis.SPO.Abstractions.ObjectSpace.ISpoObjectSpaceFactory factory)
        {
            if (useAsync)
                await factory.ActivateAsync();
            else
                factory.Activate();
        }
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
