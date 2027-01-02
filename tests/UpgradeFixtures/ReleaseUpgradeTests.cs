using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Security;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.UpgradeFixtures;

public abstract class ReleaseUpgradeTests(ProviderFixture fixture, string database) : ConformanceTests(fixture)
{
    [ConformanceTheory]
    [InlineData("alpha.6")]
    [InlineData("alpha.7")]
    [InlineData("alpha.8")]
    public async Task AReleasedDatabaseCanBeMigratedAndReadWithTheCurrentPackages(string release)
    {
        LoadFixture(release);
        var definition = UpgradeFixture.Definition(ReplayClock());
        using (var migration = Db.CreateFactory(definition, options =>
        {
            UpgradeFixture.Configure(options);
            options.SchemaMode = SpoSchemaMode.Migrate;
        }))
        {
            await migration.MigrateAsync();
        }

        foreach (var mode in new[] { SpoSchemaMode.CheckOnly, SpoSchemaMode.CreateOrCheck, SpoSchemaMode.RequireCurrent })
        {
            using var factory = Db.CreateFactory(definition, options =>
            {
                UpgradeFixture.Configure(options);
                options.SchemaMode = mode;
            });
            await factory.ActivateAsync();
            using var read = OpenCompany(factory);
            var existing = await read.GetObjectByKeyAsync<UpgradeRecord>(UpgradeFixture.LiveRecord);
            Assert.NotNull(existing);
            Assert.Equal("historic record", existing.Name);
            Assert.Equal(UpgradeFixture.ProtectedReference, existing.Reference);
            Assert.True(existing.Number > 0);
        }

        using var current = Db.CreateFactory(definition, options =>
        {
            UpgradeFixture.Configure(options);
            options.SchemaMode = SpoSchemaMode.RequireCurrent;
        });
        using var system = OpenCompany(current);
        var old = (await system.GetObjectByKeyAsync<UpgradeRecord>(UpgradeFixture.LiveRecord))!;
        var deleted = Assert.Single(await system.Query<UpgradeRecord>().OnlyDeleted().ToListAsync());
        Assert.Equal(UpgradeFixture.DeletedRecord, deleted.Id);
        Assert.True(deleted.IsDeleted);
        Assert.Equal(UpgradeFixture.Label, Assert.Single(old.Labels).Id);

        await using (var content = await old.Document!.OpenReadAsync())
        using (var reader = new StreamReader(content))
            Assert.Equal(UpgradeFixture.DocumentText, await reader.ReadToEndAsync());

        var security = SpoSecurity.Create(definition, current);
        var context = security.CreateContext(new SpoExternalIdentity
        {
            UserId = "fixture user",
            TenantId = UpgradeFixture.Tenant,
            Roles = [UpgradeFixture.SeedRole],
            AllowedCompanyIds = [UpgradeFixture.Company],
        }, UpgradeFixture.Company);
        using (var ordinary = current.CreateObjectSpace(new SpoObjectSpaceOptions { Context = context }))
            Assert.Equal(UpgradeFixture.LiveRecord, Assert.Single(await ordinary.Query<UpgradeRecord>().ToListAsync()).Id);

        using var audit = current.CreateSystemObjectSpace("verify released audit entries", SpoTenantScope.ForTenant(UpgradeFixture.Tenant));
        var aged = await audit.Audit.VerifyAsync();
        var pending = Assert.Single(aged.Findings);
        Assert.Equal(SpoAuditVerifyFindingKind.UnsealedPastLag, pending.Kind);
        Assert.True(aged.SealsChecked > 0);
        Assert.True(aged.EntriesChecked > 0);
        await audit.Audit.SealAsync(ignoreLag: true);
        var verified = await audit.Audit.VerifyAsync();
        Assert.True(verified.IsValid, $"Audit verification of {database}/{release} reported {FindingKinds(verified)}.");
        Assert.True(verified.SealsChecked > aged.SealsChecked);

        var next = system.CreateObject<UpgradeRecord>();
        system.SetCompanyOf(next, UpgradeFixture.Company);
        next.Name = "record added after upgrade";
        next.Reference = "new reference";
        await system.CommitChangesAsync();
        Assert.True(next.Number > Math.Max(old.Number, deleted.Number));
        using var independent = OpenCompany(current);
        var written = await independent.GetObjectByKeyAsync<UpgradeRecord>(next.Id);
        Assert.NotNull(written);
        Assert.Equal("new reference", written.Reference);
    }

    [ConformanceTheory]
    [InlineData("alpha.6")]
    [InlineData("alpha.7")]
    [InlineData("alpha.8")]
    public async Task VerificationDetectsAChangedValueInAnImportedFixture(string release)
    {
        LoadFixture(release, changeHistoricalValue: true);
        var definition = UpgradeFixture.Definition(ReplayClock());
        using var factory = Db.CreateFactory(definition, options =>
        {
            UpgradeFixture.Configure(options);
            options.SchemaMode = SpoSchemaMode.Migrate;
        });
        await factory.MigrateAsync();
        using var audit = factory.CreateSystemObjectSpace("verify changed fixture", SpoTenantScope.ForTenant(UpgradeFixture.Tenant));
        var verified = await audit.Audit.VerifyAsync();
        Assert.False(verified.IsValid);
        Assert.Contains(verified.Findings, finding => finding.Kind == SpoAuditVerifyFindingKind.EntryHashMismatch);
    }

    private static string FindingKinds(SpoAuditVerifyReport report) =>
        string.Join(", ", report.Findings.Select(finding => finding.Kind).Distinct());

    private void LoadFixture(string release, bool changeHistoricalValue = false)
    {
        var name = $"UpgradeFixtures.{database}-{release}.sql";
        using var stream = typeof(ReleaseUpgradeTests).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"The recorded database fixture '{name}' is missing.");
        using var reader = new StreamReader(stream);
        var script = reader.ReadToEnd();
        if (changeHistoricalValue)
        {
            // Prepare alternate import data for the negative check. The installed append-only guards stay in force.
            var statements = script.Split('\n');
            var index = Assert.Single(Enumerable.Range(0, statements.Length), i =>
                statements[i].StartsWith("INSERT INTO ", StringComparison.Ordinal)
                && statements[i].Contains("spo_audit_value", StringComparison.Ordinal)
                && statements[i].Contains("historic record", StringComparison.Ordinal));
            statements[index] = statements[index].Replace("historic record", "changed record", StringComparison.Ordinal);
            script = string.Join('\n', statements);
        }
        RestoreFixtureSql(script);
        Db.Execute(RenameStreams);
    }

    // The statement of the upgrading page for a database of alpha.10 or earlier.
    private const string RenameStreams =
        "UPDATE \"spo_migrations\" SET \"stream\" = REPLACE(\"stream\", 'frankenspo', 'frelis-spo') "
        + "WHERE \"stream\" IN ('frankenspo', 'frankenspo-types', 'frankenspo-keys', 'frankenspo-tenant-keys', 'frankenspo-personal-data', 'frankenspo-audit', 'frankenspo-audit-reads', 'frankenspo.files')";

    private TimeProvider ReplayClock()
    {
        var lastAudit = Db.Scalar("""
            SELECT MAX("occurred_at") FROM "spo_audit"
            """);
        var snapshotTime = lastAudit switch
        {
            long ticks => new DateTimeOffset(ticks, TimeSpan.Zero),
            DateTime stamp => new DateTimeOffset(DateTime.SpecifyKind(stamp, DateTimeKind.Utc)),
            DateTimeOffset stamp => stamp.ToUniversalTime(),
            _ => throw new InvalidOperationException("The released fixture has no usable audit timestamp."),
        };
        return new ShipmentClock(snapshotTime.AddMinutes(1));
    }

    private sealed class ShipmentClock(DateTimeOffset captured) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => captured;
    }

    protected virtual void RestoreFixtureSql(string script) => Db.Execute(script);

    private static ISpoObjectSpace OpenCompany(ISpoObjectSpaceFactory factory) =>
        factory.CreateSystemObjectSpace("check upgrade fixture", SpoTenantScope.ForTenant(UpgradeFixture.Tenant, [UpgradeFixture.Company]));
}
