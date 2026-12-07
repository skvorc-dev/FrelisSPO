using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>The execution context travels to the ObjectSpace, and the migration status reads a source without writing (CTX-01).</summary>
public abstract class ExecutionContextTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private sealed class Ops(Action<SpoMigrationBuilder> up) : SpoMigration
    {
        protected override void Up(SpoMigrationBuilder m) => up(m);
    }

    private SpoModel Model(bool withDispatch = false, SpoSchemaMode mode = SpoSchemaMode.CreateOrCheck, params SpoMigrationRegistration[] migrations)
    {
        var builder = new SpoModelBuilder().AddModule<VisitModule>();
        if (withDispatch)
            builder = builder.AddModule<DispatchModule>();
        return builder.UseMigrations(migrations).UseSchemaMode(mode).Build(NewProvider());
    }

    private static string? FormatOf(SchemaColumn c) => c.StorageType switch
    {
        SpoStorageType.Guid => c.GuidFormat.ToString(),
        SpoStorageType.DateTime => c.DateTimeFormat.ToString(),
        SpoStorageType.DateTimeOffset => c.DateTimeOffsetFormat.ToString(),
        SpoStorageType.Decimal => c.DecimalFormat.ToString(),
        _ => null,
    };

    // Release 2 adds Dispatch with migration 1.
    private SpoModel Release2(SpoSchemaMode mode = SpoSchemaMode.Migrate)
    {
        var table = Model(true).Schema.Tables.Single(t => t.Name == "Dispatch");
        var migration = new SpoMigrationRegistration("app", 1, "AddDispatch", new Ops(m => m.CreateTable(table.Name,
            table.Columns.Select(c => new SpoMigrationColumn(c.Name, c.StorageType, c.IsNullable) { MaxLength = c.MaxLength, Format = FormatOf(c) }), table.PrimaryKey)));
        return Model(true, mode, migration);
    }

    // ---- context ----

    private static readonly Guid TenantA = Guid.CreateVersion7();
    private static readonly Guid TenantB = Guid.CreateVersion7();
    private static readonly Guid Company = Guid.CreateVersion7();

    [ConformanceFact]
    public void AContextRoundTripsToTheObjectSpace()
    {
        var context = SpoExecutionContext.Create(b =>
        {
            b.TenantId = TenantA;
            b.CurrentCompanyId = Company;
            b.UserId = "u-7";
            b.Roles.Add("admin");
            b.SetItem("region", "eu");
        });

        using var space = Db.OpenObjectSpace(Model(), context);

        Assert.Same(context, space.Context);
        Assert.Equal((TenantA, Company, "u-7"), (space.Context.TenantId, space.Context.CurrentCompanyId, space.Context.UserId));
        Assert.Equal("admin", Assert.Single(space.Context.Roles));
        Assert.True(space.Context.TryGetItem<string>("region", out var region));
        Assert.Equal("eu", region);
        Assert.False(space.Context.IsSystem);
    }

    [ConformanceFact]
    public void TheSameInstanceReachesTheSavingEventAndTheCommittedEvent()
    {
        var context = SpoExecutionContext.Create(b => b.UserId = "hook-user");
        var seen = new List<ISpoExecutionContext>();

        using var space = Db.OpenObjectSpace(Model(), context);
        space.ObjectSaving += (_, e) => seen.Add(e.Context.ExecutionContext);
        space.Committed += (sender, _) => seen.Add(((ISpoObjectSpace)sender!).Context);
        var visit = space.CreateObject<Visit>();
        visit.Day = new DateOnly(2026, 11, 16);
        space.CommitChanges();

        Assert.Equal(2, seen.Count);
        Assert.All(seen, c => Assert.Same(context, c));
        Assert.Equal("hook-user", visit.CreatedBy);
    }

    [ConformanceFact]
    public void TwoObjectSpacesWithDifferentContextsDoNotLeakIntoEachOther()
    {
        var model = Model();
        using var first = Db.OpenObjectSpace(model, SpoExecutionContext.Create(b => { b.TenantId = TenantA; b.UserId = "ua"; b.SetItem("k", 1); }));
        using var second = Db.OpenObjectSpace(model, SpoExecutionContext.Create(b => b.TenantId = TenantB));

        Assert.Equal((TenantA, "ua"), (first.Context.TenantId, first.Context.UserId));
        Assert.Equal((TenantB, (string?)null), (second.Context.TenantId, second.Context.UserId));
        Assert.True(first.Context.TryGetItem<int>("k", out _));
        Assert.False(second.Context.TryGetItem<int>("k", out _));
    }

    [ConformanceFact]
    public void WithoutAContextTheObjectSpaceExposesTheEmptyContextAndWorksAsBefore()
    {
        var model = Model();

        using var space = model.OpenObjectSpace(Db);

        Assert.Same(SpoExecutionContext.Empty, space.Context);
        Assert.Null(space.Context.TenantId);
        Assert.Null(space.Context.UserId);
        Assert.Contains("Visit", Db.TableNames());
    }

    [ConformanceFact]
    public void ANullContextIsTheEmptyContext()
    {
        using var space = Db.OpenObjectSpace(Model(), (ISpoExecutionContext)null!);
        Assert.Same(SpoExecutionContext.Empty, space.Context);
    }

    // ---- migration status ----

    [ConformanceFact]
    public void StatusOfAFreshDatabaseIsEmptyAndWritesNothing()
    {
        var status = Db.GetMigrationStatus(Release2());

        Assert.Equal(SpoMigrationState.Empty, status.State);
        var stream = Assert.Single(status.Streams);
        Assert.Equal(("app", null, 1L, 0), (stream.Stream, stream.CurrentVersion, stream.LatestVersion, stream.PendingCount));
        Assert.Empty(Db.TableNames());
    }

    [ConformanceFact]
    public void StatusOfACurrentDatabaseIsCurrent()
    {
        using (Db.OpenObjectSpace(Model(false, SpoSchemaMode.Migrate))) { }

        var status = Db.GetMigrationStatus(Model(false, SpoSchemaMode.Migrate));

        Assert.Equal(SpoMigrationState.Current, status.State);
        var stream = Assert.Single(status.Streams);
        Assert.Equal((0L, 0L, 0), (stream.CurrentVersion, stream.LatestVersion, stream.PendingCount));
    }

    [ConformanceFact]
    public void StatusOfADatabaseWithPendingMigrationsCountsThemAndChangesNothing()
    {
        using (Db.OpenObjectSpace(Model(false, SpoSchemaMode.Migrate))) { }
        var before = Db.SchemaFingerprint();

        var status = Db.GetMigrationStatus(Release2());

        Assert.Equal(SpoMigrationState.Pending, status.State);
        var stream = Assert.Single(status.Streams);
        Assert.Equal((0L, 1L, 1), (stream.CurrentVersion, stream.LatestVersion, stream.PendingCount));
        Assert.Equal(before, Db.SchemaFingerprint());
        Assert.DoesNotContain("Dispatch", Db.TableNames());

        Db.ApplyMigrations(Release2());
        var after = Db.GetMigrationStatus(Release2());
        Assert.Equal(SpoMigrationState.Current, after.State);
        Assert.Equal(1L, after.Streams[0].CurrentVersion);
    }

    [ConformanceFact]
    public void StatusOfADatabaseWithoutHistoryIsNotUnderMigrationsAndStaysSo()
    {
        using (Db.OpenObjectSpace(Model())) { }

        var status = Db.GetMigrationStatus(Model(false, SpoSchemaMode.Migrate));

        Assert.Equal(SpoMigrationState.NotUnderMigrations, status.State);
        Assert.False(status.CanAdopt);
        Assert.DoesNotContain("spo_migrations", Db.TableNames());
    }

    [ConformanceFact]
    public void StatusReportsANewerDatabaseAndAModelThatIsAheadOfItsMigrations()
    {
        using (Db.OpenObjectSpace(Model(false, SpoSchemaMode.Migrate))) { }
        Db.ApplyMigrations(Release2());

        Assert.Equal(SpoMigrationState.Newer, Db.GetMigrationStatus(Model(false, SpoSchemaMode.Migrate)).State);
    }

    [ConformanceFact]
    public void StatusOfAModelWithoutAMigrationForItsChangeIsModelAhead()
    {
        using (Db.OpenObjectSpace(Model(false, SpoSchemaMode.Migrate))) { }

        Assert.Equal(SpoMigrationState.ModelAhead, Db.GetMigrationStatus(Model(true, SpoSchemaMode.Migrate)).State);
    }
}
