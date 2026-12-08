using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("5e1c7a20-3b8d-4f61-9a2e-0c4d6b8f1a01")]
public partial class Track : SPOBaseObject
{
    [SpoField(1)][SpoColumn("title_text")] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";
    [SpoField(2)] public int DurationMs { get => field; set => SetPropertyValue(nameof(DurationMs), ref field, value); }
    [SpoField(3)][SpoColumn("order")] public int Position { get => field; set => SetPropertyValue(nameof(Position), ref field, value); }
}

[SpoEntity("5e1c7a20-3b8d-4f61-9a2e-0c4d6b8f1a02")]
public partial class Badge : SPOLiteObject<Guid>
{
    [SpoField(1)][SpoColumn("select")] public string Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); } = "";
}

public sealed class ColumnNameModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [Track.SpoMetadata, Badge.SpoMetadata];
}

// Two properties that name the same column: the explicit name takes part in the collision check (SPO1016).
[SpoEntity("5e1c7a20-3b8d-4f61-9a2e-0c4d6b8f1a03")]
public partial class ClashingRecord : SPOBaseObject
{
    [SpoField(1)][SpoColumn("Shared")] public string First { get => field; set => SetPropertyValue(nameof(First), ref field, value); } = "";
    [SpoField(2)] public string Shared { get => field; set => SetPropertyValue(nameof(Shared), ref field, value); } = "";
}

public sealed class ClashingModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [ClashingRecord.SpoMetadata];
}

public abstract class ColumnNameTests(ProviderFixture fixture) : ConformanceTests(fixture)
{

    private ISpoObjectSpace Open(SpoNamingConvention convention = SpoNamingConvention.None, SpoSchemaMode mode = SpoSchemaMode.CreateOrCheck) =>
        new SpoModelBuilder().AddModule<ColumnNameModule>().UseNamingConvention(convention).UseSchemaMode(mode)
            .Build(NewProvider()).OpenObjectSpace(Db);

    private List<string> Columns(string table) => [.. Db.ColumnNames(table)];

    private void Execute(string sql)
    {
        Db.Execute(Db.Ddl(sql));
    }

    [ConformanceFact]
    public void SchemaUsesTheExplicitNamesAndTheConventionForTheRest()
    {
        using (var space = Open()) space.CommitChanges();

        Assert.Equal(["Id", "CreatedAt", "ModifiedAt", "IsDeleted", "DeletedAt", "Version", "CreatedBy", "ModifiedBy", "DeletedBy", "title_text", "DurationMs", "order"], Columns("Track"));
        Assert.Equal(["Id", "select"], Columns("Badge"));
        Assert.Equal("Id", Db.PrimaryKeyColumn("Badge"));
    }

    private string? ExecuteScalar(string sql)
    {
        return Db.Scalar(sql)?.ToString();
    }

    [ConformanceFact]
    public void ExplicitNameWinsOverSnakeCase()
    {
        using (var space = Open(SpoNamingConvention.SnakeCase)) space.CommitChanges();

        Assert.Equal(["id", "created_at", "modified_at", "is_deleted", "deleted_at", "version", "created_by", "modified_by", "deleted_by", "title_text", "duration_ms", "order"], Columns("Track"));
    }

    [ConformanceFact]
    public void CrudAndQueriesUseTheExplicitNames()
    {
        Guid track, badge;
        using (var space = Open())
        {
            var track2 = space.CreateObject<Track>();
            track2.Title = "intro";
            track2.DurationMs = 120;
            track2.Position = 2;
            track = track2.Id;
            var track3 = space.CreateObject<Track>();
            track3.Title = "later";
            track3.DurationMs = 90;
            track3.Position = 5;
            var badge2 = space.CreateObject<Badge>();
            badge2.Text = "gold";
            badge = badge2.Id;
            space.CommitChanges();
        }

        using (var space = Open())
        {
            space.GetObjectByKey<Track>(track)!.Title = "outro";
            space.CommitChanges();
        }

        using var check = Open();
        Assert.Equal("outro", check.GetObjectByKey<Track>(track)!.Title);
        Assert.Single(check.Query<Track>().Where(t => t.Title == "outro").ToList());
        Assert.Equal([2, 5], check.Query<Track>().OrderBy(t => t.Position).ToList().Select(t => t.Position));
        Assert.Equal("gold", check.GetObjectByKey<Badge>(badge)!.Text);
        Assert.Single(check.Query<Badge>().Where(b => b.Text == "gold").ToList());
    }

    [ConformanceFact]
    public void DeleteOfALiteEntityIsARealDelete()
    {
        Guid badge;
        using (var space = Open())
        {
            var badge2 = space.CreateObject<Badge>();
            badge2.Text = "temp";
            badge = badge2.Id;
            space.CommitChanges();
        }

        using (var space = Open())
        {
            space.Delete(space.GetObjectByKey<Badge>(badge)!);
            space.CommitChanges();
        }

        Assert.Equal("0", ExecuteScalar("SELECT count(*) FROM \"Badge\""));
    }

    [ConformanceFact]
    public void CheckOnlyMatchesTheExplicitNamesOfAHandWrittenTable()
    {
        Execute("""
            CREATE TABLE "Track" ("Id" BLOB NOT NULL, "CreatedAt" TICKS NOT NULL, "ModifiedAt" TICKS NOT NULL,
            "IsDeleted" BOOL NOT NULL, "DeletedAt" TICKS, "Version" INTEGER NOT NULL, "CreatedBy" TEXT250, "ModifiedBy" TEXT250, "DeletedBy" TEXT250, "title_text" TEXT NOT NULL,
            "DurationMs" INT32 NOT NULL, "order" INT32 NOT NULL, PRIMARY KEY ("Id"))
            """);
        Execute("""
            CREATE TABLE "Badge" ("Id" BLOB NOT NULL, "select" TEXT NOT NULL, PRIMARY KEY ("Id"))
            """);

        using var space = Open(mode: SpoSchemaMode.CheckOnly);
        Assert.Empty(space.Query<Track>().ToList());
    }

    [ConformanceFact]
    public void CheckOnlyRejectsTheConventionNameWhereTheExplicitNameIsSet()
    {
        Execute("""
            CREATE TABLE "Track" ("Id" BLOB NOT NULL, "CreatedAt" TICKS NOT NULL, "ModifiedAt" TICKS NOT NULL,
            "IsDeleted" BOOL NOT NULL, "DeletedAt" TICKS, "Version" INTEGER NOT NULL, "CreatedBy" TEXT250, "ModifiedBy" TEXT250, "DeletedBy" TEXT250, "Title" TEXT NOT NULL,
            "DurationMs" INT32 NOT NULL, "order" INT32 NOT NULL, PRIMARY KEY ("Id"))
            """);

        var ex = Assert.Throws<SpoSchemaMismatchException>(() => Open(mode: SpoSchemaMode.CheckOnly));
        Assert.Equal(SpoSchemaMismatchKind.MissingColumn, ex.Kind);
        Assert.Equal("title_text", ex.Column);
    }

    [ConformanceFact]
    public void TwoPropertiesThatNameTheSameColumnFailActivation()
    {
        var ex = Assert.Throws<SpoModelException>(() =>
            new SpoModelBuilder().AddModule<ClashingModule>().Build(NewProvider()));
        Assert.Equal(SpoModelException.DuplicateColumnName, ex.Code);
    }
}
