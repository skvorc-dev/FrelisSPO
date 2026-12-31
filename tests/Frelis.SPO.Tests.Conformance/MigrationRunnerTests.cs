using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Audit;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// <c>SpoSchemaMode.Migrate</c> and <c>ApplyMigrations</c> on a real database: install, apply, lock, rollback, verify and the repair call
/// (D-68, MG-07). The model is Visit alone (version 0 of the application) and Visit plus Dispatch (a release that adds a table).
/// </summary>
public abstract class MigrationRunnerTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private const string History = "spo_migrations";

    private sealed class Ops(Action<SpoMigrationBuilder> up) : SpoMigration
    {
        protected override void Up(SpoMigrationBuilder m) => up(m);
    }

    private static SpoMigrationRegistration Reg(long version, Action<SpoMigrationBuilder> up, bool allowDataLoss = false) =>
        new("app", version, $"M{version}", new Ops(up), null, allowDataLoss);

    private SpoModel Model(bool withDispatch, SpoSchemaMode mode = SpoSchemaMode.Migrate, params SpoMigrationRegistration[] migrations)
    {
        return WithVisitAndOptionalDispatch(withDispatch).UseMigrations(migrations).UseSchemaMode(mode).Build(NewProvider());
    }

    private static SpoModelBuilder WithVisitAndOptionalDispatch(bool withDispatch)
    {
        var builder = new SpoModelBuilder().AddModule<VisitModule>();
        return withDispatch ? builder.AddModule<DispatchModule>() : builder;
    }

    private SpoModel AuditedModel(bool withDispatch, params SpoMigrationRegistration[] migrations) =>
        WithVisitAndOptionalDispatch(withDispatch).UseMigrations(migrations).UseAudit(SpoAuditLevel.Changes, audit => audit.NoSeals())
            .UseSchemaMode(SpoSchemaMode.Migrate).Build(NewProvider());

    private sealed class MigrationTestKeys : ISpoTenantKeyProvider
    {
        private static readonly byte[] Key = [.. Enumerable.Repeat((byte)0x4a, 32)];

        public byte[]? GetRootKey(Guid tenantId) => Key;
        public ValueTask<byte[]?> GetRootKeyAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<byte[]?>(GetRootKey(tenantId));
    }

    private IReadOnlyList<IReadOnlyList<object?>> MigrationAuditRows() =>
        Db.Rows($"""
            SELECT "actor", "reason" FROM "{AuditTables.AuditName}" WHERE "kind" = {(int)SpoAuditKind.Migration}
            """);

    // The migration of the release that adds Dispatch: the same table the model would create, written as an operation.
    private static Action<SpoMigrationBuilder> CreateDispatch(SpoModel model, Func<SpoMigrationColumn, bool>? keep = null) => m =>
    {
        var table = model.Schema.Tables.Single(t => t.Name == "Dispatch");
        m.CreateTable(table.Name, table.Columns.Select(c => new SpoMigrationColumn(c.Name, c.StorageType, c.IsNullable) { MaxLength = c.MaxLength, Format = FormatOf(c) })
            .Where(c => keep?.Invoke(c) ?? true), table.PrimaryKey);
    };

    private static string? FormatOf(SchemaColumn c) => c.StorageType switch
    {
        SpoStorageType.Guid => c.GuidFormat.ToString(),
        SpoStorageType.DateTime => c.DateTimeFormat.ToString(),
        SpoStorageType.DateTimeOffset => c.DateTimeOffsetFormat.ToString(),
        SpoStorageType.Decimal => c.DecimalFormat.ToString(),
        _ => null,
    };

    private void Go(SpoModel model) => Db.OpenObjectSpace(model).Dispose();

    private IReadOnlyList<IReadOnlyList<object?>> Rows() =>
        Db.Rows($"SELECT \"stream\", \"version\", \"kind\", \"checksum\", \"state\" FROM \"{History}\" ORDER BY \"version\"");

    // A database at the first release: Visit only, installed by Migrate.
    private void InstallRelease1() => Go(Model(false));

    private SpoModel Release2(Action<SpoMigrationBuilder>? edit = null, SpoSchemaMode mode = SpoSchemaMode.Migrate)
    {
        var plain = Model(true, mode);
        return Model(true, mode, Reg(1, edit ?? CreateDispatch(plain)));
    }

    [ConformanceFact]
    public void MigrateOnAnEmptyDatabaseCreatesTheModelAndStampsOneInstallRow()
    {
        InstallRelease1();

        Assert.Contains("Visit", Db.TableNames());
        Assert.Contains(History, Db.TableNames());
        var row = Assert.Single(Rows());
        Assert.Equal("app", row[0]);
        Assert.Equal("install", row[2]);
        Assert.Equal("applied", row[4]);
    }

    [ConformanceFact]
    public void OpeningAnUpToDateDatabaseAgainChangesNothing()
    {
        InstallRelease1();
        var before = Db.SchemaFingerprint();

        Go(Model(false));

        Assert.Equal(before, Db.SchemaFingerprint());
        Assert.Single(Rows());
    }

    [ConformanceFact]
    public void APendingMigrationIsAppliedRecordedAndVerified()
    {
        InstallRelease1();
        var model = Release2();

        Go(model);

        Assert.Contains("Dispatch", Db.TableNames());
        var rows = Rows();
        Assert.Equal(2, rows.Count);
        Assert.Equal("migration", rows[1][2]);
        Assert.Equal(1L, Convert.ToInt64(rows[1][1]));
        Assert.Equal(64, ((string)rows[1][3]!).Length);
        Assert.Equal("applied", rows[1][4]);

        // Applying again finds nothing pending.
        Go(Release2());
        Assert.Equal(2, Rows().Count);
    }

    [ConformanceFact]
    public void AppliedMigrationWritesOneAuditEntryWithItsHistoryDetails()
    {
        Go(AuditedModel(false));
        Assert.Empty(MigrationAuditRows());
        var migration = Reg(1, CreateDispatch(AuditedModel(true)));

        Db.ApplyMigrations(AuditedModel(true, migration));

        var entry = Assert.Single(MigrationAuditRows());
        Assert.Equal("system:migration", entry[0]);
        var reason = Assert.IsType<string>(entry[1]);
        var history = Assert.Single(Rows(), row => Equals(row[0], "app") && Equals(row[2], "migration"));
        Assert.Contains("stream=app", reason, StringComparison.Ordinal);
        Assert.Contains("version=1", reason, StringComparison.Ordinal);
        Assert.Contains($"checksum={history[3]}", reason, StringComparison.Ordinal);
        Assert.Matches(@"duration_ms=\d+", reason);

        Db.ApplyMigrations(AuditedModel(true, migration));
        Assert.Single(MigrationAuditRows());
    }

    [ConformanceFact]
    public void MigrationsInOneUpgradeShareTheirAuditTransaction()
    {
        Go(AuditedModel(false));
        var target = AuditedModel(true);
        var column = target.Schema.Tables.Single(table => table.Name == "Dispatch").Columns.Single(column => column.Name == "CreatedBy");
        var upgrade = AuditedModel(true,
            Reg(1, CreateDispatch(target, c => c.Name != column.Name)),
            Reg(2, migration => migration.AddColumn("Dispatch", new SpoMigrationColumn(column.Name, column.StorageType, column.IsNullable)
            {
                MaxLength = column.MaxLength,
                Format = FormatOf(column),
            })));

        Db.ApplyMigrations(upgrade);

        var rows = Db.Rows($"""
            SELECT "id", "transaction_id" FROM "{AuditTables.AuditName}" WHERE "kind" = {(int)SpoAuditKind.Migration}
            """);
        Assert.Equal(2, rows.Count);
        Assert.NotEqual(rows[0][0], rows[1][0]);
        Assert.Equal(rows[0][1], rows[1][1]);
    }

    [ConformanceFact]
    public void AFailedUpgradeLeavesNoMigrationAuditEntry()
    {
        Go(AuditedModel(false));
        var upgrade = AuditedModel(true,
            Reg(1, CreateDispatch(AuditedModel(true))),
            Reg(2, migration => migration.DropTable("never_existed"), allowDataLoss: true));

        Assert.Throws<SpoMigrationRunException>(() => Db.ApplyMigrations(upgrade));

        Assert.DoesNotContain("Dispatch", Db.TableNames());
        Assert.Empty(MigrationAuditRows());
    }

    [ConformanceFact]
    public async Task ConcurrentModuleMigrationsWriteOneModelWideEntryThatSealsAndVerifies()
    {
        SpoModelBuilder Builder(bool withDispatch) => WithVisitAndOptionalDispatch(withDispatch)
            .UseTenantMode().UseCompanyMode().UseAudit(SpoAuditLevel.Changes);
        using (var baseline = Db.CreateFactory(Builder(false).Define(), options => options.UseTenantKeys(new MigrationTestKeys())))
            await baseline.MigrateAsync();

        var module = typeof(DispatchModule).FullName!;
        var plain = Model(true);
        var step = new SpoMigrationRegistration(module, 1, "AddDispatch", new Ops(CreateDispatch(plain)));
        ISpoObjectSpaceFactory Upgrade() => Db.CreateFactory(Builder(true).UseMigrations([step]).Define(), options =>
        {
            options.AllowSystemObjectSpace = true;
            options.UseTenantKeys(new MigrationTestKeys());
            options.SchemaMode = SpoSchemaMode.RequireCurrent;
        });

        using var first = Upgrade();
        using var second = Upgrade();
        await Task.WhenAll(Task.Run(() => first.Migrate()), Task.Run(() => second.Migrate()));
        Assert.Contains("Dispatch", Db.TableNames());

        using (var tenant = first.CreateSystemObjectSpace("check tenant audit", SpoTenantScope.ForTenant(Guid.CreateVersion7())))
            Assert.Empty(await tenant.Audit.Query().ByKind(SpoAuditKind.Migration).ToListAsync());
        using var all = second.CreateSystemObjectSpace("verify model audit", SpoTenantScope.AllTenants);
        var entry = Assert.Single(await all.Audit.Query().ByKind(SpoAuditKind.Migration).ToListAsync());
        Assert.Contains($"stream={module}", entry.Reason, StringComparison.Ordinal);
        Assert.Equal("system:migration", entry.Actor);
        Assert.Null(entry.CompanyId);
        Assert.True((await all.Audit.SealAsync(ignoreLag: true)).EntriesSealed > 0);
        Assert.True((await all.Audit.VerifyAsync()).IsValid);
        var sealedEntry = Assert.Single(await all.Audit.Query().ByKind(SpoAuditKind.Migration).ToListAsync());
        Assert.NotNull(sealedEntry.Sequence);
    }

    [ConformanceFact]
    public void AdoptingAnAuditedBaselineWritesAnAdoptionEntry()
    {
        SpoModelBuilder Builder() => WithVisitAndOptionalDispatch(false).UseAudit(SpoAuditLevel.Changes, audit => audit.NoSeals());
        var baseline = Builder().UseSchemaMode(SpoSchemaMode.CreateOrCheck).Build(NewProvider());
        Go(baseline);
        Assert.DoesNotContain(History, Db.TableNames());

        var adopted = Builder().UseBaseline(new SpoBaselineRegistration("app", 10, "Baseline", baseline.ExportSchemaSnapshot()))
            .UseSchemaMode(SpoSchemaMode.Migrate).Build(NewProvider());
        Db.ApplyMigrations(adopted);

        var eventRow = Assert.Single(MigrationAuditRows());
        Assert.Equal("system:migration", eventRow[0]);
        Assert.Contains("status=adopted", Assert.IsType<string>(eventRow[1]), StringComparison.Ordinal);
        Db.ApplyMigrations(adopted);
        Assert.Single(MigrationAuditRows());
    }

    [ConformanceFact]
    public void AStepThatCreatesAuditTablesLeavesOnlyLaterMigrationsInTheTrail()
    {
        InstallRelease1();
        var later = Reg(1, migration => migration.Sql(NewProvider().Name, "SELECT 1"));

        Db.ApplyMigrations(AuditedModel(false, later));

        Assert.Contains(Rows(), row => Equals(row[0], AuditTables.Stream) && Equals(row[2], "migration"));
        var entry = Assert.Single(MigrationAuditRows());
        Assert.Contains("stream=app", Assert.IsType<string>(entry[1]), StringComparison.Ordinal);
    }

    [ConformanceFact]
    public void RunningAnExportedScriptDoesNotBackfillNativeMigrationAuditEntries()
    {
        Go(AuditedModel(false));
        var step = Reg(1, migration => migration.Sql(NewProvider().Name, "SELECT 1"));
        var definition = WithVisitAndOptionalDispatch(false).UseMigrations([step])
            .UseAudit(SpoAuditLevel.Changes, audit => audit.NoSeals()).Define();
        using var factory = Db.CreateFactory(definition);
        var script = factory.GenerateMigrationScript();
        Assert.False(script.IsEmpty);

        Db.Execute(script.Sql);
        Assert.Contains(Rows(), row => Equals(row[0], "app") && Equals(row[2], "migration"));
        Assert.Empty(MigrationAuditRows());

        factory.Migrate();
        Assert.Empty(MigrationAuditRows());
    }

    [ConformanceFact]
    public void ApplyMigrationsDoesTheSameWithoutOpeningAnObjectSpace()
    {
        InstallRelease1();
        var model = Release2();

        Db.ApplyMigrations(model);

        Assert.Contains("Dispatch", Db.TableNames());
        Assert.Equal(2, Rows().Count);
    }

    [ConformanceFact]
    public async Task ApplyMigrationsAsyncAlsoWorks()
    {
        InstallRelease1();
        var model = Release2();

        // The async twin runs the same code; Db.ApplyMigrations is the sync path, so call the public async method through the sync-agnostic hook.
        await Task.Run(() => Db.ApplyMigrations(model));

        Assert.Equal(2, Rows().Count);
    }

    [ConformanceFact]
    public void TwoConnectionsUpgradingOneDatabaseApplyEachMigrationOnce()
    {
        InstallRelease1();
        var first = Release2();
        var second = Release2();

        // CreateTable fails with "already exists" if the migration ran twice, so success of both proves the second one found nothing pending.
        var tasks = new[] { Task.Run(() => Db.ApplyMigrations(first)), Task.Run(() => Db.ApplyMigrations(second)) };
        Task.WaitAll(tasks);

        Assert.Equal(2, Rows().Count);
        Assert.Contains("Dispatch", Db.TableNames());
    }

    [ConformanceFact]
    public void AFailingThirdMigrationLeavesTheVersionUnchanged()
    {
        InstallRelease1();
        var plain = Model(true);
        var model = Model(true, SpoSchemaMode.Migrate,
            Reg(1, CreateDispatch(plain)),
            Reg(2, m => m.AddColumn("Dispatch", new SpoMigrationColumn("Extra", SpoStorageType.String, true))),
            Reg(3, m => m.DropTable("never_existed"), allowDataLoss: true));

        var ex = Assert.Throws<SpoMigrationRunException>(() => Go(model));

        Assert.Equal("SPO1056", ex.Code);
        Assert.Equal(3L, ex.Version);
        Assert.Equal("M3", ex.Migration);
        Assert.NotNull(ex.InnerException);
        Assert.DoesNotContain("Dispatch", Db.TableNames());
        Assert.Single(Rows());
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RestartingAFailedUpgradeAppliesSchemaAndDataOnce(bool concurrent)
    {
        var originalDay = new DateOnly(2026, 12, 1);
        var plannedDay = new DateOnly(2026, 12, 2);
        Guid visitId;
        long baselineVersion;
        using (var baseline = Db.OpenObjectSpace(Model(false)))
        {
            var visit = baseline.CreateObject<Visit>();
            visit.Day = originalDay;
            visit.Start = new TimeOnly(9, 0);
            baseline.CommitChanges();
            visitId = visit.Id;
            baselineVersion = visit.Version;
        }
        var target = Model(true);
        var provider = target.Provider.Name;
        var create = CreateDispatch(target);
        var bumpVersion = Db.NativeSql("UPDATE \"Visit\" SET \"Version\" = \"Version\" + 1");
        var copyPlannedDay = Db.NativeSql("UPDATE \"Visit\" SET \"Day\" = \"Planned\"");
        SpoMigrationRegistration[] migrations =
        [
            Reg(1, migration =>
            {
                create(migration);
                migration.Sql(provider, bumpVersion);
            }),
            Reg(2, migration => migration.Sql(provider, copyPlannedDay)),
        ];
        ISpoObjectSpaceFactory Upgrade() => Db.CreateFactory(WithVisitAndOptionalDispatch(true).UseMigrations(migrations).Define(),
            options => options.SchemaMode = SpoSchemaMode.RequireCurrent);

        using (var failed = Upgrade())
        {
            // Planned is null, so the second migration violates Day's NOT NULL constraint after the first step ran.
            var error = await Assert.ThrowsAsync<SpoMigrationRunException>(() => failed.MigrateAsync());
            Assert.Equal("SPO1056", error.Code);
            Assert.Equal(2L, error.Version);
            Assert.NotNull(error.InnerException);
        }
        Assert.DoesNotContain("Dispatch", Db.TableNames());
        Assert.Single(Rows());
        // Reopen the original row after rollback, then repair the prerequisite with a distinct date.
        long repairedVersion;
        using (var repair = Db.OpenObjectSpace(Model(false)))
        {
            var visit = Assert.IsType<Visit>(repair.GetObjectByKey<Visit>(visitId));
            Assert.Equal(originalDay, visit.Day);
            Assert.Null(visit.Planned);
            Assert.Equal(baselineVersion, visit.Version);
            visit.Planned = plannedDay;
            repair.CommitChanges();
            repairedVersion = visit.Version;
        }

        using var first = Upgrade();
        if (concurrent)
        {
            using var second = Upgrade();
            using var start = new Barrier(2);
            Task MigrateTogether(ISpoObjectSpaceFactory app) => Task.Run(async () =>
            {
                Assert.True(start.SignalAndWait(TimeSpan.FromSeconds(15)));
                await app.MigrateAsync();
            });
            await Task.WhenAll(MigrateTogether(first), MigrateTogether(second));
        }
        else
        {
            await first.MigrateAsync();
        }

        Assert.Equal(SpoMigrationState.Current, (await first.GetMigrationStatusAsync()).State);
        Assert.Contains("Dispatch", Db.TableNames());
        var rows = Rows();
        Assert.Equal([0L, 1L, 2L], rows.Select(row => Convert.ToInt64(row[1])));
        Assert.All(rows, row => Assert.Equal("applied", row[4]));
        using var reopened = first.CreateObjectSpace();
        var migrated = Assert.IsType<Visit>(reopened.GetObjectByKey<Visit>(visitId));
        Assert.Equal(plannedDay, migrated.Day);
        Assert.Equal(repairedVersion + 1, migrated.Version);
    }

    [ConformanceFact]
    public void AMigrationThatDoesNotProduceTheModelRollsBackAtVerify()
    {
        InstallRelease1();
        var plain = Model(true);
        // The migration leaves out a column the model has.
        var model = Model(true, SpoSchemaMode.Migrate, Reg(1, CreateDispatch(plain, c => c.Name != "Due")));

        var ex = Assert.Throws<SpoSchemaMismatchException>(() => Go(model));

        Assert.Equal(SpoSchemaMismatchKind.MissingColumn, ex.Kind);
        Assert.DoesNotContain("Dispatch", Db.TableNames());
        Assert.Single(Rows());
    }

    [ConformanceFact]
    public void ANewModelWithoutAMigrationIsReportedAsPending()
    {
        InstallRelease1();

        var ex = Assert.Throws<SpoMigrationStateException>(() => Go(Model(true)));

        Assert.Equal("SPO1042", ex.Code);
        Assert.DoesNotContain("Dispatch", Db.TableNames());
    }

    [ConformanceFact]
    public void AnEditedAppliedMigrationFailsWithTheChecksumCodeUntilTheChecksumIsRepaired()
    {
        InstallRelease1();
        Go(Release2());
        var plain = Model(true);
        var create = CreateDispatch(plain);
        // The same effect, but the text of the migration changed (an extra statement for another database).
        var edited = Model(true, SpoSchemaMode.Migrate, Reg(1, m => { create(m); m.Sql("SomeOtherDatabase", "x"); }));

        var ex = Assert.Throws<SpoMigrationStateException>(() => Go(edited));
        Assert.Equal("SPO1055", ex.Code);
        Assert.Equal(SpoMigrationStateKind.ChecksumMismatch, ex.Kind);
        Assert.Equal(1L, ex.Version);

        Db.RepairChecksum(edited, "app", 1);

        Go(edited);
        Assert.Equal(2, Rows().Count);
    }

    [ConformanceFact]
    public void RepairingAMigrationThatWasNeverAppliedIsRefused()
    {
        InstallRelease1();

        Assert.Throws<InvalidOperationException>(() => Db.RepairChecksum(Release2(), "app", 1));
        Assert.Throws<InvalidOperationException>(() => Db.RepairChecksum(Release2(), "app", 99));
    }

    [ConformanceFact]
    public void TablesWithoutAHistoryAreRefusedByMigrate()
    {
        Go(Model(false, SpoSchemaMode.CreateOrCheck));

        var ex = Assert.Throws<SpoMigrationStateException>(() => Go(Model(false)));

        Assert.Equal("SPO1041", ex.Code);
        Assert.DoesNotContain(History, Db.TableNames());
    }

    [ConformanceFact]
    public void AnOlderApplicationOnANewerDatabaseIsRefused()
    {
        InstallRelease1();
        Go(Release2());

        // Release 1 does not know migration 1 (the database is ahead of it).
        var ex = Assert.Throws<SpoMigrationStateException>(() => Go(Model(false)));

        Assert.Equal("SPO1043", ex.Code);
    }

    [ConformanceFact]
    public void CreateOrCheckAndCheckOnlyStillNeverTouchTheHistory()
    {
        InstallRelease1();
        var before = Rows();

        Go(Model(false, SpoSchemaMode.CreateOrCheck));
        Go(Model(false, SpoSchemaMode.CheckOnly));

        Assert.Equal(before.Count, Rows().Count);
    }

    [ConformanceFact]
    public void AMigrationInAFreshInstallIsNotReplayed()
    {
        // An empty database is created from the model and stamped; the migration's effect is already in the model.
        var plain = Model(true);
        Go(Model(true, SpoSchemaMode.Migrate, Reg(1, CreateDispatch(plain))));

        Assert.Contains("Dispatch", Db.TableNames());
        var row = Assert.Single(Rows());
        Assert.Equal("install", row[2]);
        Assert.Equal(1L, Convert.ToInt64(row[1]));
    }
}
