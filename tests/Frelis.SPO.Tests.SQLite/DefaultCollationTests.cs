using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Provider.SQLite;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

[SpoEntity("2d5aed4d-e9de-4078-a215-a5f61687e4fc")]
[SpoIndex(nameof(Code), Unique = true)]
public partial class DcWord : SPOLiteObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Code { get => field; set => SetPropertyValue(nameof(Code), ref field, value); } = "";
    [SpoField(2), SpoCollation("unicode"), SpoMaxLength(40)] public string Exact { get => field; set => SetPropertyValue(nameof(Exact), ref field, value); } = "";
}

public sealed class DefaultCollationModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [DcWord.SpoMetadata];
}

public sealed class DefaultCollationTests : IDisposable
{
    private readonly SqliteDatabase db = new();

    public void Dispose() => db.Dispose();

    internal static SpoModelBuilder Builder() => new SpoModelBuilder().AddModule<DefaultCollationModule>();

    [Fact]
    public void TheDefaultControlsComparisonSortAndUniquenessAndAnExplicitCollationWins()
    {
        var model = Builder().UseDefaultCollation("hr-HR", ignoreCase: true).Build(new SqliteProvider());
        using var space = db.OpenObjectSpace(model);
        var first = space.CreateObject<DcWord>(1);
        (first.Code, first.Exact) = ("z", "z");
        var second = space.CreateObject<DcWord>(2);
        (second.Code, second.Exact) = ("ž", "ž");
        var third = space.CreateObject<DcWord>(3);
        (third.Code, third.Exact) = ("A", "A");
        space.CommitChanges();

        var query = space.Query<DcWord>();
        Assert.Equal([3, 1, 2], query.OrderBy(w => w.Code).Select(w => w.Id).ToList());
        Assert.Equal(1, query.Count(w => w.Code == "a"));
        Assert.Equal(0, query.Count(w => w.Exact == "a"));
        space.CreateObject<DcWord>(4).Code = "a";
        Assert.Throws<SpoUniqueViolationException>(() => space.CommitChanges());
    }

    private sealed class Ops(Action<SpoMigrationBuilder> up) : SpoMigration
    {
        protected override void Up(SpoMigrationBuilder m) => up(m);
    }

    private static SpoMigrationRegistration Migration(long version, Action<SpoMigrationBuilder> up, bool allowDataLoss = false) =>
        new("app", version, "M" + version, new Ops(up), null, allowDataLoss);

    private static void CreateTable(SpoMigrationBuilder m, string table, string collation, bool ignoreCase)
    {
        m.CreateTable(table,
        [
            new("Id", SpoStorageType.Int32, false),
            new("Code", SpoStorageType.String, false) { MaxLength = 40, Collation = collation, CollationIgnoresCase = ignoreCase },
            new("Exact", SpoStorageType.String, false) { MaxLength = 40, Collation = "unicode" },
        ], ["Id"]);
    }

    [Fact]
    public void CheckOnlyReportsTheChangedDefaultAndMigrateAppliesAnAuthoredRebuild()
    {
        var first = Migration(1, m =>
        {
            CreateTable(m, "DcWord", "unicode", false);
            m.CreateUniqueIndex("DcWord", "ux_DcWord_Code", ["Code"]);
        });
        var old = Builder().UseDefaultCollation("unicode").UseSchemaMode(SpoSchemaMode.Migrate)
            .UseMigrations([first]).Build(new SqliteProvider());
        using (var writer = db.OpenObjectSpace(old))
        {
            writer.CreateObject<DcWord>(1).Code = "A";
            writer.CommitChanges();
        }
        var check = Builder().UseDefaultCollation("hr-HR", ignoreCase: true).UseSchemaMode(SpoSchemaMode.CheckOnly)
            .Build(new SqliteProvider());
        var mismatch = Assert.Throws<SpoSchemaMismatchException>(() => db.OpenObjectSpace(check));
        Assert.Equal(["Code"], mismatch.Differences.Where(d => d.Kind == SpoSchemaMismatchKind.ColumnDiffers).Select(d => d.Column));

        var second = Migration(2, m =>
        {
            CreateTable(m, "DcWordNext", "hr-HR", true);
            m.Sql("SQLite", """
                INSERT INTO "DcWordNext" ("Id", "Code", "Exact")
                SELECT "Id", "Code", "Exact" FROM "DcWord"
                """);
            m.DropTable("DcWord");
            m.RenameTable("DcWordNext", "DcWord");
            m.CreateUniqueIndex("DcWord", "ux_DcWord_Code", ["Code"]);
        }, allowDataLoss: true); // The replacement already contains all rows.
        var updated = Builder().UseDefaultCollation("hr-HR", ignoreCase: true).UseSchemaMode(SpoSchemaMode.Migrate)
            .UseMigrations([first, second]).Build(new SqliteProvider());
        using var reader = db.OpenObjectSpace(updated);
        Assert.Equal(1, reader.Query<DcWord>().Count(w => w.Code == "a"));
    }
}
