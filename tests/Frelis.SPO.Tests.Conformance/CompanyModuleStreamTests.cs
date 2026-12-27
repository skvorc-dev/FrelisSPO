using System.Globalization;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>The first module of the two-stream application: the company-owned customers and tags, and the shared countries.</summary>
public sealed class CompanyPartiesModule : ISpoModule
{
    public const string Id = "test.parties";

    public string Stream => Id;

    public IEnumerable<EntityMetadata> Entities => [CoCustomer.SpoMetadata, CoCountry.SpoMetadata, CoTag.SpoMetadata];
}

/// <summary>The second module: company-owned orders, with a sequential number and a reference into the first module, and branches.</summary>
public sealed class CompanyOrdersModule : ISpoModule
{
    public const string Id = "test.orders";

    public string Stream => Id;

    public IEnumerable<EntityMetadata> Entities => [CoOrder.SpoMetadata, CoBranch.SpoMetadata];
}

/// <summary>
/// An application of two modules, each with its own migration stream, in company mode and in tenant plus company mode (card P1.F9.12,
/// D-88, D-157). A module writes its migrations in the company shape, because company ownership is declared on its classes; in tenant
/// mode FrankenSPO puts the tenant column in front, as for any module migration (P1.F10.15).
/// </summary>
public abstract class CompanyModuleStreamTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly Guid TenantA = new("0195f3a0-0000-7000-8000-00000000000a");
    private static readonly Guid CompanyA = new("0195f3a0-0000-7000-8000-0000000000ca");
    private static readonly Guid CompanyB = new("0195f3a0-0000-7000-8000-0000000000cb");

    /// <summary>Replays scaffolded or hand-written operations through the public builder, as a migration class does.</summary>
    private sealed class Replay(IReadOnlyList<SpoMigrationOperation> operations) : SpoMigration
    {
        protected override void Up(SpoMigrationBuilder m)
        {
            foreach (var o in operations)
            {
                _ = o.Kind switch
                {
                    SpoMigrationOperationKind.CreateTable => m.CreateTable(o.Table, o.Columns, o.KeyColumns, o.ForeignKeys, o.UniqueKeys),
                    SpoMigrationOperationKind.CreateIndex when o.Condition is { } c => m.CreateIndex(o.Table, o.Name!, o.KeyColumns, c),
                    SpoMigrationOperationKind.CreateIndex => m.CreateIndex(o.Table, o.Name!, o.KeyColumns),
                    SpoMigrationOperationKind.CreateUniqueIndex when o.Condition is { } c => m.CreateUniqueIndex(o.Table, o.Name!, o.KeyColumns, c),
                    SpoMigrationOperationKind.CreateUniqueIndex => m.CreateUniqueIndex(o.Table, o.Name!, o.KeyColumns),
                    SpoMigrationOperationKind.DropIndex => m.DropIndex(o.Table, o.Name!),
                    _ => throw new InvalidOperationException(o.Kind.ToString()),
                };
            }
        }
    }

    private sealed class Written(Action<SpoMigrationBuilder> up) : SpoMigration
    {
        protected override void Up(SpoMigrationBuilder m) => up(m);
    }

    protected static SpoModelBuilder Parties() => new SpoModelBuilder().AddModule<CompanyPartiesModule>().UseCompanyMode();

    protected static SpoModelBuilder Both() => Parties().AddModule<CompanyOrdersModule>();

    protected static SpoModelBuilder Mode(SpoModelBuilder builder, bool tenantMode) => tenantMode ? builder.UseTenantMode() : builder;

    private SpoMigrationScaffoldResult Scaffold(SpoModelBuilder builder, string stream, string? previous, long version)
    {
        var result = SpoMigrationScaffolder.Scaffold(builder.Define(), NewProvider(), previous,
            new SpoMigrationScaffoldOptions { Stream = stream, Version = version, Name = "M" + version });
        Assert.Empty(result.Refused);
        return result;
    }

    protected sealed record Releases(SpoMigrationRegistration Parties1, SpoMigrationRegistration Parties2, SpoMigrationRegistration Orders1);

    // What the two module authors ship, written in company mode and without tenant mode. Parties 2 drops and re-creates the unique index on
    // the code of a company; orders 1 refers into parties and says so.
    protected Releases Ship()
    {
        var parties = Scaffold(Parties(), CompanyPartiesModule.Id, null, 1);
        var code = parties.Operations.Single(static o => o.Kind == SpoMigrationOperationKind.CreateUniqueIndex && o.Table == "CoCustomer");
        Assert.Equal(["CompanyId", "Code"], code.KeyColumns);
        var again = new Written(m => m.DropIndex("CoCustomer", code.Name!).CreateUniqueIndex("CoCustomer", code.Name!, code.KeyColumns));
        var orders = Scaffold(Both(), CompanyOrdersModule.Id, parties.Snapshot, 1);
        Assert.Equal(["CoOrder", "CoBranch"], orders.Operations.Where(static o => o.Kind == SpoMigrationOperationKind.CreateTable).Select(static o => o.Table));
        return new(new(CompanyPartiesModule.Id, 1, "Parties", new Replay(parties.Operations)),
            new(CompanyPartiesModule.Id, 2, "CodeIndexAgain", again),
            new(CompanyOrdersModule.Id, 1, "Orders", new Replay(orders.Operations), CompanyPartiesModule.Id + ":2"));
    }

    private SpoModel Migrating(SpoModelBuilder builder, params SpoMigrationRegistration[] migrations) =>
        builder.UseSchemaMode(SpoSchemaMode.Migrate).UseMigrations(migrations).Build(NewProvider());

    protected SpoModel Old(Releases r, bool tenantMode) => Migrating(Mode(Parties(), tenantMode), r.Parties1);

    private SpoModel New(Releases r, bool tenantMode) => Migrating(Mode(Both(), tenantMode), r.Parties1, r.Parties2, r.Orders1);

    private SpoModel Requiring(SpoModelBuilder builder, params SpoMigrationRegistration[] migrations) =>
        builder.UseSchemaMode(SpoSchemaMode.RequireCurrent).UseMigrations(migrations).Build(NewProvider());

    private void CheckOnly(SpoModelBuilder builder)
    {
        using var connection = OpenConnection();
        connection.EnsureSchema(builder.Build(NewProvider()).Schema, SpoSchemaMode.CheckOnly);
    }

    private IReadOnlyList<(string Stream, long Version, string Kind)> History() =>
        [.. Db.Rows("SELECT \"stream\", \"version\", \"kind\" FROM \"spo_migrations\" ORDER BY \"stream\", \"version\"")
            .Select(static r => ((string)r[0]!, Convert.ToInt64(r[1], CultureInfo.InvariantCulture), (string)r[2]!))];

    // SQLite enforces foreign keys only when the connection switches them on; a raw connection of the tests does not.
    private void Run(string sql) => Db.Execute((NewProvider().Name == "SQLite" ? "PRAGMA foreign_keys = ON; " : string.Empty) + sql);

    private string Hidden(bool tenantMode, Guid company) => (tenantMode ? Db.GuidLiteral(TenantA) + ", " : string.Empty) + Db.GuidLiteral(company);

    private static string Columns(bool tenantMode) => tenantMode ? "\"TenantId\", \"CompanyId\"" : "\"CompanyId\"";

    private void RefusesAnOrderForAnotherCompanysCustomer(bool tenantMode)
    {
        Run($"INSERT INTO \"CoOrder\" ({Columns(tenantMode)}, \"Id\", \"Customer\", \"Number\") VALUES ({Hidden(tenantMode, CompanyA)}, 1, 1, 1)");
        var error = Assert.ThrowsAny<Exception>(() =>
            Run($"INSERT INTO \"CoOrder\" ({Columns(tenantMode)}, \"Id\", \"Customer\", \"Number\") VALUES ({Hidden(tenantMode, CompanyB)}, 2, 1, 2)"));
        Assert.Contains("foreign key", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    private void AddCustomer(bool tenantMode) =>
        Run($"INSERT INTO \"CoCustomer\" ({Columns(tenantMode)}, \"Id\", \"Code\") VALUES ({Hidden(tenantMode, CompanyA)}, 1, 'A-1')");

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void TwoModuleStreamsAreAppliedInDependencyOrderAndReplayToTheModel(bool tenantMode)
    {
        var releases = Ship();

        var model = New(releases, tenantMode);

        var order = model.MigrationPlan.Migrations.Where(static m => m.Stream is CompanyPartiesModule.Id or CompanyOrdersModule.Id)
            .Select(static m => (m.Stream, m.Version));
        Assert.Equal([(CompanyPartiesModule.Id, 1L), (CompanyPartiesModule.Id, 2L), (CompanyOrdersModule.Id, 1L)], order);
        SpoMigrationVerifier.ReplayMatchesModel(model, NewProvider().HasConnectionSource ? null : Db.ConnectionString);
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnEmptyDatabaseIsCreatedWithBothStreamsStamped(bool tenantMode)
    {
        var releases = Ship();

        Db.ApplyMigrations(New(releases, tenantMode));

        CheckOnly(Mode(Both(), tenantMode));
        var history = History();
        Assert.Contains((CompanyPartiesModule.Id, 2L, "install"), history);
        Assert.Contains((CompanyOrdersModule.Id, 1L, "install"), history);
        AddCustomer(tenantMode);
        RefusesAnOrderForAnotherCompanysCustomer(tenantMode);
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnOlderDatabaseIsUpgradedStreamByStreamWithItsRowsAndStatusAndRequireCurrentFollow(bool tenantMode)
    {
        var releases = Ship();
        Db.ApplyMigrations(Old(releases, tenantMode));
        AddCustomer(tenantMode);
        var release = New(releases, tenantMode);

        var behind = Db.GetMigrationStatus(release);
        var parties = behind.Streams.Single(static s => s.Stream == CompanyPartiesModule.Id);
        Assert.Equal((1L, 2L, 1), (parties.CurrentVersion, parties.LatestVersion, parties.PendingCount));
        var orders = behind.Streams.Single(static s => s.Stream == CompanyOrdersModule.Id);
        Assert.Equal((null, 1L, 1), (orders.CurrentVersion, orders.LatestVersion, orders.PendingCount));
        var required = Requiring(Mode(Both(), tenantMode), releases.Parties1, releases.Parties2, releases.Orders1);
        using (var connection = OpenConnection())
            Assert.Throws<SpoMigrationStateException>(() => connection.EnsureSchema(required.Schema, SpoSchemaMode.RequireCurrent));

        Db.ApplyMigrations(release);

        CheckOnly(Mode(Both(), tenantMode));
        var history = History();
        Assert.Contains((CompanyPartiesModule.Id, 2L, "migration"), history);
        Assert.Contains((CompanyOrdersModule.Id, 1L, "migration"), history);
        var current = Db.GetMigrationStatus(release);
        Assert.All(current.Streams, static s => Assert.Equal(0, s.PendingCount));
        Assert.Equal(2L, current.Streams.Single(static s => s.Stream == CompanyPartiesModule.Id).CurrentVersion);
        Assert.Equal(1L, current.Streams.Single(static s => s.Stream == CompanyOrdersModule.Id).CurrentVersion);
        using (var connection = OpenConnection())
            connection.EnsureSchema(required.Schema, SpoSchemaMode.RequireCurrent);
        Assert.Equal(1L, Convert.ToInt64(Db.Scalar("SELECT count(*) FROM \"CoCustomer\""), CultureInfo.InvariantCulture));
        Assert.Contains("CompanyId", Db.ColumnNames("spo_sequence"));
        RefusesAnOrderForAnotherCompanysCustomer(tenantMode);

        Db.ApplyMigrations(New(releases, tenantMode));
        Assert.Equal(history, History());
    }

    // Fail closed: a module that wrote an owned table without the company column commits nothing.
    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void AModuleMigrationThatLeavesOutTheCompanyColumnIsRolledBack(bool tenantMode)
    {
        var releases = Ship();
        var shared = Scaffold(SharedBoth(), CompanyOrdersModule.Id, Scaffold(SharedParties(), CompanyPartiesModule.Id, null, 1).Snapshot, 1);
        var plain = new SpoMigrationRegistration(CompanyOrdersModule.Id, 1, "Plain", new Replay(shared.Operations), CompanyPartiesModule.Id + ":2");
        Db.ApplyMigrations(Old(releases, tenantMode));
        var before = History();

        var model = Migrating(Mode(Both(), tenantMode), releases.Parties1, releases.Parties2, plain);
        var ex = Assert.Throws<SpoSchemaMismatchException>(() => Db.ApplyMigrations(model));

        Assert.Contains(ex.Differences, static d => d.Table == "CoOrder" && d.Kind == SpoSchemaMismatchKind.MissingColumn);
        Assert.Equal(before, History());
        Assert.DoesNotContain("CoOrder", Db.TableNames());
    }

    private static SpoModelBuilder SharedParties() => new SpoModelBuilder().AddModule<CompanySharedPartiesModule>();

    private static SpoModelBuilder SharedBoth() => SharedParties().AddModule<CompanySharedOrdersModule>();

    // The application has no migration of its own: its stream carries the model hash and gets a new one with the modules' upgrade.
    [ConformanceFact]
    public void AnUpgradeByModuleStreamsAloneWorksWithoutCompanyModeToo()
    {
        var parties = Scaffold(SharedParties(), CompanyPartiesModule.Id, null, 1);
        var orders = Scaffold(SharedBoth(), CompanyOrdersModule.Id, parties.Snapshot, 1);
        var first = new SpoMigrationRegistration(CompanyPartiesModule.Id, 1, "Parties", new Replay(parties.Operations));
        var second = new SpoMigrationRegistration(CompanyOrdersModule.Id, 1, "Orders", new Replay(orders.Operations), CompanyPartiesModule.Id + ":1");
        Db.ApplyMigrations(Migrating(SharedParties(), first));

        var release = Migrating(SharedBoth(), first, second);
        Db.ApplyMigrations(release);

        Assert.Equal(SpoMigrationState.Current, Db.GetMigrationStatus(release).State);
        var history = History();
        Assert.Contains(("app", 0L, "install"), history);
        Db.ApplyMigrations(release);
        Assert.Equal(history, History());
    }

    // Only an upgrade that applied something takes the new model hash: a model that grew without a migration stays refused.
    [ConformanceFact]
    public void AModuleAddedWithoutItsMigrationStaysRefused()
    {
        var parties = Scaffold(SharedParties(), CompanyPartiesModule.Id, null, 1);
        var first = new SpoMigrationRegistration(CompanyPartiesModule.Id, 1, "Parties", new Replay(parties.Operations));
        Db.ApplyMigrations(Migrating(SharedParties(), first));
        var before = History();
        // Branches have no sequential number, so nothing at all is pending.
        var grown = () => SharedParties().AddModule<CompanySharedBranchModule>();

        var nothingPending = Migrating(grown(), first);
        Assert.Equal(SpoMigrationState.ModelAhead, Db.GetMigrationStatus(nothingPending).State);
        Assert.Throws<SpoMigrationStateException>(() => Db.ApplyMigrations(nothingPending));

        // Something else is pending: the upgrade runs it, then finds the table nobody created and commits nothing.
        var unrelated = new SpoMigrationRegistration(CompanyPartiesModule.Id, 2, "Nothing", new Written(static _ => { }));
        Assert.Throws<SpoSchemaMismatchException>(() => Db.ApplyMigrations(Migrating(grown(), first, unrelated)));

        Assert.Equal(before, History());
    }

    [ConformanceFact]
    public void AModuleStreamThatSwitchesCompanyOwnershipStaysRefused()
    {
        var switching = Both().UseMigrations([new SpoMigrationRegistration(CompanyOrdersModule.Id, 1, "Switch",
            new Written(static m => m.EnableCompanyMode("CompanyId")))]);

        Assert.Equal(SpoModelException.CompanyModeIncomplete, Assert.Throws<SpoModelException>(() => switching.Build(NewProvider())).Code);
    }
}

/// <summary>The classes of <see cref="CompanyPartiesModule"/>, none of them company-owned.</summary>
public sealed class CompanySharedPartiesModule : ISpoModule
{
    public string Stream => CompanyPartiesModule.Id;

    public IEnumerable<EntityMetadata> Entities => new CompanySchemaTestsPlainModule().Entities.Take(3);
}

/// <summary>The branches alone, not company-owned: a module that adds a table and no sequential number.</summary>
public sealed class CompanySharedBranchModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => new CompanySchemaTestsPlainModule().Entities.Skip(4);
}

/// <summary>The classes of <see cref="CompanyOrdersModule"/>, none of them company-owned.</summary>
public sealed class CompanySharedOrdersModule : ISpoModule
{
    public string Stream => CompanyOrdersModule.Id;

    public IEnumerable<EntityMetadata> Entities => new CompanySchemaTestsPlainModule().Entities.Skip(3);
}
