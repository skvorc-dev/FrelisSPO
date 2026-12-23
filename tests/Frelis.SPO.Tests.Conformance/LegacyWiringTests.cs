using System.Data.Common;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("2e467453-f435-40ec-a21b-b1b4e060bb21", Table = "LwAccount")]
public partial class LwGeneratedAccount : SPOLiteObject<int>
{
    [SpoAssociation("LwAccount-Teams")] public partial SpoCollection<LwGeneratedTeam> Teams { get; }
}

[SpoEntity("2e467453-f435-40ec-a21b-b1b4e060bb22", Table = "LwTeam")]
public partial class LwGeneratedTeam : SPOLiteObject<int>
{
    [SpoAssociation("LwAccount-Teams")] public partial SpoCollection<LwGeneratedAccount> Accounts { get; }
}

public sealed class LwGeneratedLinkModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [LwGeneratedAccount.SpoMetadata, LwGeneratedTeam.SpoMetadata];
}

[SpoEntity("2e467453-f435-40ec-a21b-b1b4e060bb23")]
public partial class LwAccount : SPOLiteObject<int>;

[SpoEntity("2e467453-f435-40ec-a21b-b1b4e060bb24")]
public partial class LwTeam : SPOLiteObject<int>;

[SpoDatabaseKey, SpoLegacyColumns(SoftDeleteMarker = "DeletedMark", LockCounter = "LockCount")]
[SpoEntity("2e467453-f435-40ec-a21b-b1b4e060bb25", Table = "LwAccountTeams")]
public partial class LwMembership : SPOObject<long>
{
    [SpoField(1), SpoAssociation("LwMembership-Account")] public partial LwAccount Account { get; set; }
    [SpoField(2), SpoAssociation("LwMembership-Team")] public partial LwTeam Team { get; set; }
}

public sealed class LwLinkModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [LwAccount.SpoMetadata, LwTeam.SpoMetadata, LwMembership.SpoMetadata];
}

[SpoCompanyOwned, SpoDatabaseKey, SpoLegacyColumns(SoftDeleteMarker = "DeletedMark", LockCounter = "LockCount")]
[SpoEntity("2e467453-f435-40ec-a21b-b1b4e060bb26")]
public partial class LwNumbered : SPOObject<int>
{
    [SpoField(1), SpoSequential] public long Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }
    [SpoField(2)] public bool Visible { get => field; set => SetPropertyValue(nameof(Visible), ref field, value); }
    [SpoField(3)] public int Secret { get => GetPropertyValue(nameof(Secret), ref field); set => SetPropertyValue(nameof(Secret), ref field, value); }
}

public sealed class LwNumberedModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [LwNumbered.SpoMetadata];
}

public abstract class LegacyWiringTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    protected abstract string KeyDefinition { get; }
    protected abstract string IntegerType { get; }
    protected abstract string ClockType { get; }
    protected abstract string ActorType { get; }

    protected virtual void VerifyWrites(string sql)
    {
        Assert.Contains("INSERT INTO \"LwAccountTeams\"", sql, StringComparison.Ordinal);
        Assert.Contains("\"DeletedMark\" =", sql, StringComparison.Ordinal);
        Assert.Contains("\"LockCount\" IS NULL", sql, StringComparison.Ordinal);
    }

    private SpoModel CheckOnly<TModule>(RecordingTrace? trace = null) where TModule : ISpoModule, new()
    {
        var builder = new SpoModelBuilder().AddModule<TModule>().UseSchemaMode(SpoSchemaMode.CheckOnly);
        return (trace is null ? builder : builder.UseTrace(trace)).Build(NewProvider());
    }

    [ConformanceFact]
    public void ALegacyLinkClassCanBeAdoptedAndSharesItsLinksWithARawClient()
    {
        Db.Execute($"""CREATE TABLE "LwAccount" ("Id" {IntegerType} NOT NULL PRIMARY KEY)""");
        Db.Execute($"""CREATE TABLE "LwTeam" ("Id" {IntegerType} NOT NULL PRIMARY KEY)""");
        Db.Execute($"""
            CREATE TABLE "LwAccountTeams" (
                "Id" {KeyDefinition}, "CreatedAt" {ClockType}, "ModifiedAt" {ClockType},
                "DeletedMark" {IntegerType}, "LockCount" {IntegerType}, "CreatedBy" {ActorType}, "ModifiedBy" {ActorType},
                "Account" {IntegerType} NOT NULL REFERENCES "LwAccount" ("Id"), "Team" {IntegerType} NOT NULL REFERENCES "LwTeam" ("Id"))
            """);
        Db.Execute("""INSERT INTO "LwAccount" ("Id") VALUES (4)""");
        Db.Execute("""INSERT INTO "LwTeam" ("Id") VALUES (7), (8)""");
        Db.Execute("""INSERT INTO "LwAccountTeams" ("Account", "Team") VALUES (4, 7)""");

        // Derive only index names from metadata. The tables, key, legacy columns, references and initial row were supplied by the old schema.
        var trace = new RecordingTrace();
        var model = CheckOnly<LwLinkModule>(trace);
        foreach (var index in model.Schema.Tables.Single(t => t.Name == "LwAccountTeams").Indexes)
            Db.Execute($"CREATE INDEX \"{index.Name}\" ON \"LwAccountTeams\" ({string.Join(", ", index.Columns.Select(c => "\"" + c + "\""))})");
        var before = Db.SchemaFingerprint();
        var error = Assert.Throws<SpoSchemaMismatchException>(() => Open(CheckOnly<LwGeneratedLinkModule>()));
        Assert.Contains(error.Differences, x => x.Kind == SpoSchemaMismatchKind.GeneratedLinkTableHasExtraColumns && x.Table == "LwAccountTeams");

        using (Open(model)) { }
        var adopting = new SpoModelBuilder().AddModule<LwLinkModule>().UseSchemaMode(SpoSchemaMode.Migrate)
            .UseBaseline(new SpoBaselineRegistration("app", 1, "ExistingLinks", model.ExportSchemaSnapshot())).Build(NewProvider());
        Db.Adopt(adopting);
        Assert.Equal(before, string.Join("\n", Db.SchemaFingerprint().Split('\n').Where(line => !line.Contains("spo_migrations", StringComparison.Ordinal))));
        Assert.Equal("adopted", Db.Scalar("""SELECT "kind" FROM "spo_migrations" WHERE "stream" = 'app'"""));
        Assert.Equal([7], LiveTeams());

        using var space = Open(model);
        var old = Assert.Single(space.Query<LwMembership>().ToList());
        Assert.Equal(0L, old.Version);
        Assert.Equal((4, 7), (old.Account.Id, old.Team.Id));
        var added = space.CreateObject<LwMembership>();
        added.Account = old.Account;
        added.Team = space.GetObjectByKey<LwTeam>(8)!;
        space.CommitChanges();
        Assert.True(added.Id > 0);
        Assert.Equal([7, 8], LiveTeams());

        space.Delete(old);
        space.CommitChanges();
        Assert.Equal([8], LiveTeams());
        using var read = Open(model);
        var deleted = Assert.Single(read.Query<LwMembership>().OnlyDeleted().ToList());
        Assert.Equal(old.Id, deleted.Id);
        Assert.Equal(1L, deleted.Version);
        read.Restore(deleted);
        read.CommitChanges();
        Assert.Equal([7, 8], LiveTeams());
        var writes = trace.Entries.Where(e => e.Id == SpoTraceEvent.CommandStart
            && e.Command!.Operation is SpoTraceOperation.Insert or SpoTraceOperation.Update or SpoTraceOperation.Delete);
        VerifyWrites(string.Join("\n", writes.Select(e => e.Command!.Sql)));
    }

    [ConformanceFact]
    public void TheNumberIndexKeepsDeletedRowsOfTheGeneratedKeyClass()
    {
        var model = new SpoModelBuilder().AddModule<LwNumberedModule>().UseCompanyMode().Build(NewProvider());
        using var space = Db.OpenObjectSpace(model, SpoExecutionContext.Create(b => b.CurrentCompanyId = Guid.CreateVersion7()));
        var first = space.CreateObject<LwNumbered>();
        space.CommitChanges();
        space.Delete(first);
        space.CommitChanges();
        var second = space.CreateObject<LwNumbered>();
        space.CommitChanges();

        Assert.True(first.Id > 0);
        Assert.Equal(1L, first.Number);
        Assert.Equal(2L, second.Number);
        Assert.ThrowsAny<DbException>(() => Db.Execute("""UPDATE "LwNumbered" SET "Number" = 1 WHERE "DeletedMark" IS NULL"""));
    }

    private int[] LiveTeams() =>
        [.. Db.Rows("""SELECT "Team" FROM "LwAccountTeams" WHERE "DeletedMark" IS NULL ORDER BY "Team" """)
            .Select(r => Convert.ToInt32(r[0], System.Globalization.CultureInfo.InvariantCulture))];
}

/// <summary>PostgreSQL can generate a key in a tenant-scoped composite database key.</summary>
public abstract class LegacyGeneratedKeyIsolationTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private sealed class Policy : ISpoQueryFilter, ISpoWriteGate, ISpoFieldAccess
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) =>
            operation == SpoOperation.Read ? SpoFilter.FromLambda<LwNumbered>(x => x.Visible) : null;

        public SpoGateResult Check(SpoChangeEntry change, ISpoExecutionContext context) =>
            change.Operation == SpoWriteOperation.Delete && context.UserId == "reader"
                ? SpoGateResult.Deny("test.delete-denied") : SpoGateResult.Allow;

        public SpoFieldGrant Grant(EntityMetadata type, PropertyMetadata field, SpoOperation operation, ISpoExecutionContext context) =>
            field.ClrName == nameof(LwNumbered.Secret) && context.UserId == "reader"
                ? SpoFieldGrant.Denied : SpoFieldGrant.Granted;
    }

    [ConformanceTheory]
    [InlineData(0, 0)]
    [InlineData(0, 1)]
    [InlineData(1, 0)]
    [InlineData(1, 1)]
    public void AMarkedGeneratedRowUsesTheSameIsolationAndAccessRules(int tenant, int company)
    {
        var policy = new Policy();
        SpoModelBuilder Builder() => new SpoModelBuilder().AddModule<LwNumberedModule>().UseTenantMode().UseCompanyMode();
        var plain = Builder().Build(NewProvider());
        var guarded = Builder().UseQueryFilter(policy).UseWriteGate(policy).UseFieldAccess(policy).Build(NewProvider());
        Guid[] tenants = [Guid.CreateVersion7(), Guid.CreateVersion7()];
        Guid[] companies = [Guid.CreateVersion7(), Guid.CreateVersion7()];
        ISpoObjectSpace Cell(SpoModel model, int t, int c, string user) =>
            Db.OpenObjectSpace(model, SpoExecutionContext.Create(b =>
            {
                b.TenantId = tenants[t];
                b.CurrentCompanyId = companies[c];
                b.UserId = user;
            }));

        var keys = new int[2, 2];
        for (var t = 0; t < 2; t++)
            for (var c = 0; c < 2; c++)
            {
                using var seed = Cell(plain, t, c, "owner");
                var live = seed.CreateObject<LwNumbered>();
                (live.Visible, live.Secret) = (true, 70);
                seed.CreateObject<LwNumbered>();
                var deleted = seed.CreateObject<LwNumbered>();
                deleted.Visible = true;
                seed.CommitChanges();
                seed.Delete(deleted);
                seed.CommitChanges();
                keys[t, c] = live.Id;
            }

        using var reader = Cell(guarded, tenant, company, "reader");
        var own = Assert.Single(reader.Query<LwNumbered>().ToList());
        Assert.Equal(keys[tenant, company], own.Id);
        Assert.Throws<SpoFieldNotGrantedException>(() => own.Secret);
        Assert.Single(reader.Query<LwNumbered>().OnlyDeleted().ToList());
        Assert.Null(reader.GetObjectByKey<LwNumbered>(keys[1 - tenant, company]));
        Assert.Null(reader.GetObjectByKey<LwNumbered>(keys[tenant, 1 - company]));
        reader.Delete(own);
        var denied = Assert.Throws<SpoAccessDeniedException>(reader.CommitChanges);
        Assert.Equal("test.delete-denied", denied.ReasonCode);
        using var check = Cell(guarded, tenant, company, "owner");
        Assert.Equal(70, Assert.Single(check.Query<LwNumbered>().ToList()).Secret);
    }
}

public abstract class LegacyLinkShapeTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    [ConformanceTheory]
    [InlineData("int NULL")]
    [InlineData("int NOT NULL DEFAULT 0")]
    [EnglishMessages]
    public void CheckOnlyNamesAnExtendedLinkTableAndSuggestsMappingALinkClass(string column)
    {
        var builder = new SpoModelBuilder().AddModule<ManyToManyModule>();
        using (Open(builder.Build(NewProvider()))) { }
        Db.Execute($"ALTER TABLE \"MmPostTags\" ADD \"LegacyColumn\" {column}");
        var before = Db.SchemaFingerprint();
        var check = new SpoModelBuilder().AddModule<ManyToManyModule>().UseSchemaMode(SpoSchemaMode.CheckOnly).Build(NewProvider());

        var error = Assert.Throws<SpoSchemaMismatchException>(() => Open(check));

        Assert.Contains(error.Differences, d => d.Kind == SpoSchemaMismatchKind.GeneratedLinkTableHasExtraColumns && d.Table == "MmPostTags");
        Assert.Contains("MmPostTags", error.Message, StringComparison.Ordinal);
        Assert.Contains("map it as a link class", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, Db.SchemaFingerprint());
    }
}
