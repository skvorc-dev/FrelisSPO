using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>A class that every release of <see cref="BuiltInStreamTests"/> has.</summary>
[SpoEntity("6c1e9a20-3b5d-4c7e-9f10-2a4b6c8d0e01")]
public partial class BsPlain : SPOLiteObject<int>
{
    [SpoField(1), SpoMaxLength(20)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

/// <summary>A class with a sequential number: with it the model has the counter table.</summary>
[SpoEntity("6c1e9a20-3b5d-4c7e-9f10-2a4b6c8d0e02")]
public partial class BsNumbered : SPOLiteObject<int>
{
    [SpoField(1), SpoSequential] public long Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }
}

/// <summary>A data subject: with it the model has the personal data tables and the key tables.</summary>
[SpoEntity("6c1e9a20-3b5d-4c7e-9f10-2a4b6c8d0e03"), SpoDataSubject]
public partial class BsSubject : SPOLiteObject<int>
{
    [SpoField(1), SpoMaxLength(20)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

/// <summary>A release with personal data protection.</summary>
public sealed class BsSubjectModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [BsPlain.SpoMetadata, BsSubject.SpoMetadata];
}

/// <summary>A release without the feature.</summary>
public sealed class BsPlainModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [BsPlain.SpoMetadata];
}

/// <summary>A release with sequential numbers.</summary>
public sealed class BsNumberedModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [BsPlain.SpoMetadata, BsNumbered.SpoMetadata];
}

public sealed class BsOwnedModule : ISpoModule
{
    internal static EntityMetadata Owned(EntityMetadata m) =>
        new(m.Id, m.ClrName, m.Properties, m.CreateInstance, m.TableName, m.BaseObject, m.TablePrefix) { Indexes = m.Indexes, CompanyOwned = true };

    public IEnumerable<EntityMetadata> Entities => [Owned(BsPlain.SpoMetadata)];
}

public sealed class BsOwnedNumberedModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [BsOwnedModule.Owned(BsPlain.SpoMetadata), BsNumbered.SpoMetadata];
}

/// <summary>
/// FrankenSPO's own migration streams when the feature that needs one goes away and comes back: a database that had the stream is not
/// newer than the application, and a later version of the stream than the application knows still is. The streams of guarded tables
/// (audit, keys, personal data) are different: a database that has one refuses a model with the feature turned off (SPO1648).
/// </summary>
public abstract class BuiltInStreamTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    [ConformanceFact]
    public void TheCounterStreamStaysKnownAfterTheLastNumberedClassIsRemovedAndNumbersContinue()
    {
        static SpoModelBuilder With() => new SpoModelBuilder().AddModule<BsNumberedModule>();
        static SpoModelBuilder Without() => new SpoModelBuilder().AddModule<BsPlainModule>();

        var model = OffAndOnAgain("frankenspo", With, Without, () => Add(With, 1, 1));

        // The counter row stayed in the database, so the number that was given is not given again, although the class's table is new.
        using var space = Db.OpenObjectSpace(model);
        var next = space.CreateObject<BsNumbered>(2);
        space.CommitChanges();
        Assert.Equal(2, next.Number);
    }

    [ConformanceFact]
    public void TheRequestLogStreamStaysKnownAfterTheRequestLogIsTurnedOff()
    {
        static SpoModelBuilder With() => Without().UseRemoteRequestLog();
        static SpoModelBuilder Without() => new SpoModelBuilder().AddModule<BsPlainModule>();

        OffAndOnAgain("spo.middletier", With, Without, static () => { });
    }

    // The counter table stays when the last numbered class goes. A company or tenant switch made while it is not used must change it too,
    // or the numbered class that comes back would find a table of the old shape, and companies or tenants would share a counter.
    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void ACompanyModeSwitchWithoutANumberedClassChangesTheCounterTableThatIsThere(bool on)
    {
        var releases = new Releases(this);
        if (on)
        {
            releases.Apply<BsNumberedModule>(company: false);
            Insert(numbered: 1);
            releases.Apply<BsPlainModule>(company: false);
            releases.Apply<BsOwnedModule>(company: true);
            releases.Apply<BsOwnedNumberedModule>(company: true);
        }
        else
        {
            releases.Apply<BsOwnedNumberedModule>(company: true);
            releases.Apply<BsOwnedModule>(company: true);
            releases.Apply<BsPlainModule>(company: false);
            releases.Apply<BsNumberedModule>(company: false);
        }
        Assert.Equal(on, Db.ColumnNames("spo_sequence").Contains("CompanyId"));
    }

    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void ATenantModeSwitchWithoutANumberedClassChangesTheCounterTableThatIsThere(bool on)
    {
        var releases = new Releases(this);
        releases.Apply<BsNumberedModule>(tenant: !on);
        releases.Apply<BsPlainModule>(tenant: !on);
        releases.Apply<BsPlainModule>(tenant: on);
        releases.Apply<BsNumberedModule>(tenant: on);
        Assert.Equal(on, Db.ColumnNames("spo_sequence").Contains("TenantId"));
    }

    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void ACompanyModeSwitchOfAModelThatNeverNumberedAnythingNeedsNoCounterTable(bool on)
    {
        var releases = new Releases(this);
        if (on)
        {
            releases.Apply<BsPlainModule>(company: false);
            releases.Apply<BsOwnedModule>(company: true);
            releases.Apply<BsOwnedNumberedModule>(company: true);
        }
        else
        {
            releases.Apply<BsOwnedModule>(company: true);
            releases.Apply<BsPlainModule>(company: false);
            releases.Apply<BsNumberedModule>(company: false);
        }
        Assert.Equal(on, Db.ColumnNames("spo_sequence").Contains("CompanyId"));
    }

    // The table of the request log has the tenant column in every mode, so a tenant switch has nothing to change there.
    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void ATenantModeSwitchWithoutTheRequestLogLeavesItUsable(bool on)
    {
        var releases = new Releases(this);
        releases.Apply<BsPlainModule>(tenant: !on, requestLog: true);
        releases.Apply<BsPlainModule>(tenant: !on);
        releases.Apply<BsPlainModule>(tenant: on);
        releases.Apply<BsPlainModule>(tenant: on, requestLog: true);
    }

    [ConformanceTheory]
    [InlineData("audit", "frankenspo-audit")]
    [InlineData("audit-reads", "frankenspo-audit-reads")]
    [InlineData("keys", "frankenspo-keys")]
    [InlineData("personal-data", "frankenspo-personal-data")]
    public void ADatabaseWithTheTablesOfAGuardedFeatureRefusesAModelWithTheFeatureTurnedOff(string feature, string stream)
    {
        SpoModelBuilder With() => feature switch
        {
            "audit" => Audited(SpoAuditLevel.Changes),
            "audit-reads" => Audited(SpoAuditLevel.Reads),
            "keys" => new SpoModelBuilder().AddModule<BsPlainModule>().UseKeyTable(),
            _ => new SpoModelBuilder().AddModule<BsSubjectModule>(),
        };
        SpoModelBuilder Without() => feature == "audit-reads" ? Audited(SpoAuditLevel.Changes) : new SpoModelBuilder().AddModule<BsPlainModule>();

        var result = SpoMigrationScaffolder.Scaffold(With().Define(), NewProvider(), null, new SpoMigrationScaffoldOptions { Version = 1, Name = "M1" });
        SpoMigrationRegistration[] migrations = [new("app", 1, "M1", new MigrationDataTests.Replay(result.Operations, null), null, result.LosesData)];
        Db.ApplyMigrations(With().UseSchemaMode(SpoSchemaMode.Migrate).UseMigrations(migrations).Build(NewProvider()));

        Refused(stream, "SPO1648");
        // The status does not call such a database newer than the application.
        Assert.Equal(SpoMigrationState.FeatureOff, Status());
        // A later version of the stream was written by a newer application: that is what is said then.
        Db.Execute($"UPDATE \"spo_migrations\" SET \"version\" = 2 WHERE \"stream\" = '{stream}'");
        Refused(stream, "SPO1043");
        Assert.Equal(SpoMigrationState.Newer, Status());
        Db.Execute($"UPDATE \"spo_migrations\" SET \"version\" = 1 WHERE \"stream\" = '{stream}'");

        // Turned on again, the application opens.
        foreach (var mode in new[] { SpoSchemaMode.Migrate, SpoSchemaMode.RequireCurrent })
            Db.OpenObjectSpace(With().UseSchemaMode(mode).UseMigrations(migrations).Build(NewProvider())).Dispose();

        // The key tables of the tenants have their own stream: alone it is refused too.
        if (feature == "keys")
        {
            Db.Execute($"DELETE FROM \"spo_migrations\" WHERE \"stream\" = '{stream}'");
            Refused("frankenspo-tenant-keys", "SPO1648");
        }

        SpoMigrationState Status() => Db.GetMigrationStatus(Without().UseSchemaMode(SpoSchemaMode.Migrate).UseMigrations(migrations).Build(NewProvider())).State;

        void Refused(string name, string code)
        {
            foreach (var mode in new[] { SpoSchemaMode.Migrate, SpoSchemaMode.RequireCurrent })
            {
                var error = Assert.Throws<SpoMigrationStateException>(() =>
                    Db.OpenObjectSpace(Without().UseSchemaMode(mode).UseMigrations(migrations).Build(NewProvider())).Dispose());
                Assert.Equal((code, SpoMigrationStateKind.Newer, name), (error.Code, error.Kind, error.Name));
            }
        }

        static SpoModelBuilder Audited(SpoAuditLevel level) =>
            new SpoModelBuilder().AddModule<BsPlainModule>().UseAudit(level, static audit => audit.NoSeals());
    }

    private void Insert(int numbered) => Db.Execute("INSERT INTO \"BsNumbered\" (\"Id\", \"Number\") VALUES (" + numbered + ", " + numbered + ")");

    // Releases of one application: each is scaffolded from the snapshot of the one before and applied, then opened in CheckOnly.
    private sealed class Releases(BuiltInStreamTests tests)
    {
        private static readonly Guid Fill = new("0199aaaa-0000-7000-8000-0000000000a1");
        private List<SpoMigrationRegistration> migrations = [];
        private string? snapshot;

        public void Apply<TModule>(bool company = false, bool tenant = false, bool requestLog = false)
            where TModule : ISpoModule, new()
        {
            SpoModelBuilder Builder()
            {
                var builder = new SpoModelBuilder().AddModule<TModule>();
                if (company)
                    builder.UseCompanyMode();
                if (tenant)
                    builder.UseTenantMode();
                if (requestLog)
                    builder.UseRemoteRequestLog();
                return builder;
            }

            var version = migrations.Count + 1;
            var result = SpoMigrationScaffolder.Scaffold(Builder().Define(), tests.NewProvider(), snapshot,
                new SpoMigrationScaffoldOptions { Version = version, Name = "M" + version });
            Assert.Empty(result.Refused);
            var next = migrations.ToList();
            if (result.HasChanges)
                next.Add(new("app", version, "M" + version, new MigrationDataTests.Replay(result.Operations, Fill), null, result.LosesData));
            tests.Db.ApplyMigrations(Builder().UseSchemaMode(SpoSchemaMode.Migrate).UseMigrations([.. next]).Build(tests.NewProvider()));
            using (var connection = tests.OpenConnection())
                connection.EnsureSchema(Builder().Build(tests.NewProvider()).Schema, SpoSchemaMode.CheckOnly);
            migrations = next;
            if (result.HasChanges)
                snapshot = result.Snapshot;
        }
    }

    private void Add(Func<SpoModelBuilder> builder, int id, long expected)
    {
        using var space = Db.OpenObjectSpace(builder().Build(NewProvider()));
        var item = space.CreateObject<BsNumbered>(id);
        space.CommitChanges();
        Assert.Equal(expected, item.Number);
    }

    // Installs with the feature, upgrades to the release without it, then back; each release must open in the three schema modes.
    private SpoModel OffAndOnAgain(string stream, Func<SpoModelBuilder> with, Func<SpoModelBuilder> without, Action use)
    {
        var migrations = new List<SpoMigrationRegistration>();
        string? snapshot = null;

        SpoModel Release(Func<SpoModelBuilder> builder)
        {
            var version = migrations.Count + 1;
            var result = SpoMigrationScaffolder.Scaffold(builder().Define(), NewProvider(), snapshot,
                new SpoMigrationScaffoldOptions { Version = version, Name = "M" + version });
            Assert.Empty(result.Refused);
            if (result.HasChanges)
            {
                migrations.Add(new("app", version, "M" + version, new MigrationDataTests.Replay(result.Operations, null), null, result.LosesData));
                snapshot = result.Snapshot;
            }

            var model = builder().UseSchemaMode(SpoSchemaMode.Migrate).UseMigrations([.. migrations]).Build(NewProvider());
            Db.ApplyMigrations(model);
            foreach (var mode in new[] { SpoSchemaMode.Migrate, SpoSchemaMode.CheckOnly, SpoSchemaMode.RequireCurrent })
                Db.OpenObjectSpace(builder().UseSchemaMode(mode).UseMigrations([.. migrations]).Build(NewProvider())).Dispose();
            return model;
        }

        Release(with);
        use();
        Release(without);
        var back = Release(with);
        Release(without);

        // A later version of the stream than this application knows was written by a newer one.
        Db.Execute($"UPDATE \"spo_migrations\" SET \"version\" = 2 WHERE \"stream\" = '{stream}'");
        var error = Assert.Throws<SpoMigrationStateException>(() => Db.ApplyMigrations(
            without().UseSchemaMode(SpoSchemaMode.Migrate).UseMigrations([.. migrations]).Build(NewProvider())));
        Assert.Equal(SpoMigrationStateKind.Newer, error.Kind);
        Db.Execute($"UPDATE \"spo_migrations\" SET \"version\" = 1 WHERE \"stream\" = '{stream}'");

        back = Release(with);
        return back;
    }
}
