using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>The parent of the reference-index entities.</summary>
[SpoEntity("5a1d3c20-7e11-4b0a-9c01-2d3e4f506a01")]
public partial class RxParent : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

/// <summary>A child whose code is unique per parent among the rows that are not soft-deleted: a reference as an index member.</summary>
[SpoIndex(nameof(Parent), nameof(Code), Unique = true, Condition = SpoIndexCondition.NotDeleted)]
[SpoEntity("5a1d3c20-7e11-4b0a-9c01-2d3e4f506a02")]
public partial class RxContact : SPOBaseObject
{
    [SpoField(1), SpoAssociation("RxParent-RxContact")] public partial RxParent? Parent { get; set; }
    [SpoField(2)] public int Code { get => field; set => SetPropertyValue(nameof(Code), ref field, value); }
}

/// <summary>A child with a plain declared index that starts with the reference: it serves the child list, so no second index is made.</summary>
[SpoIndex(nameof(Parent), nameof(Rank))]
[SpoEntity("5a1d3c20-7e11-4b0a-9c01-2d3e4f506a03")]
public partial class RxCovered : SPOBaseObject
{
    [SpoField(1), SpoAssociation("RxParent-RxCovered")] public partial RxParent? Parent { get; set; }
    [SpoField(2)] public int Rank { get => field; set => SetPropertyValue(nameof(Rank), ref field, value); }
}

/// <summary>A child that opted out of the default index.</summary>
[SpoEntity("5a1d3c20-7e11-4b0a-9c01-2d3e4f506a04")]
public partial class RxQuiet : SPOBaseObject
{
    [SpoField(1), SpoAssociation("RxParent-RxQuiet", Index = false)] public partial RxParent? Parent { get; set; }
}

/// <summary>A child with the default index only.</summary>
[SpoEntity("5a1d3c20-7e11-4b0a-9c01-2d3e4f506a05")]
public partial class RxPlain : SPOBaseObject
{
    [SpoField(1), SpoAssociation("RxParent-RxPlain")] public partial RxParent? Parent { get; set; }
}

/// <summary>A child that names its reference by the <c>[SpoKeyOf]</c> view of the key.</summary>
[SpoIndex(nameof(ParentId), nameof(Code), Unique = true)]
[SpoEntity("5a1d3c20-7e11-4b0a-9c01-2d3e4f506a06")]
public partial class RxKeyed : SPOBaseObject
{
    [SpoField(1), SpoAssociation("RxParent-RxKeyed")] public partial RxParent? Parent { get; set; }
    [SpoKeyOf(nameof(Parent))] public partial Guid? ParentId { get; }
    [SpoField(2)] public int Code { get => field; set => SetPropertyValue(nameof(Code), ref field, value); }
}

public sealed class ReferenceIndexModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
        [RxParent.SpoMetadata, RxContact.SpoMetadata, RxCovered.SpoMetadata, RxQuiet.SpoMetadata, RxPlain.SpoMetadata, RxKeyed.SpoMetadata];
}

/// <summary>
/// A reference as an index member and the default index of a reference (card P1.F8.7): the unique (reference, code) with the
/// soft-delete condition, the default index, its opt-out, and the migration that gives an existing database the new indexes.
/// </summary>
public abstract class ReferenceIndexTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private sealed class Ops(Action<SpoMigrationBuilder> up) : SpoMigration
    {
        protected override void Up(SpoMigrationBuilder m) => up(m);
    }

    private SpoModelBuilder Builder() => new SpoModelBuilder().AddModule<ReferenceIndexModule>();

    private SpoModel Model(SpoSchemaMode mode = SpoSchemaMode.CreateOrCheck) => Builder().UseSchemaMode(mode).Build(NewProvider());

    private long Count(string table) => Convert.ToInt64(Db.Scalar($"SELECT count(*) FROM \"{table}\""), System.Globalization.CultureInfo.InvariantCulture);

    private static IReadOnlyList<SchemaIndex> IndexesOf(SpoModel model, string table) => model.Schema.Tables.Single(t => t.Name == table).Indexes;

    [ConformanceFact]
    public void ADefaultIndexIsOnEveryReferenceUnlessACoveringIndexExistsOrTheReferenceOptedOut()
    {
        var model = Model();

        // The declared unique index leads with the reference; its condition leaves out soft-deleted rows, so the default index stays beside it.
        var contact = IndexesOf(model, "RxContact");
        Assert.Equal(["ix_RxContact_Parent", "ux_RxContact_Parent_Code"], contact.Select(i => i.Name).Order(StringComparer.Ordinal));
        var unique = contact.Single(i => i.IsUnique);
        Assert.Equal(["Parent", "Code"], unique.Columns);
        Assert.Equal(SchemaIndexCondition.Equal("IsDeleted", false), unique.Condition);
        var plainOne = contact.Single(i => !i.IsUnique);
        Assert.Equal(["Parent"], plainOne.Columns);
        Assert.Null(plainOne.Condition);

        // An unconditional declared index that starts with the reference's columns is the index of the reference.
        Assert.Equal(["Parent", "Rank"], Assert.Single(IndexesOf(model, "RxCovered")).Columns);
        // The unique index over the key view covers it too.
        var keyed = Assert.Single(IndexesOf(model, "RxKeyed"));
        Assert.True(keyed.IsUnique);
        Assert.Equal(["Parent", "Code"], keyed.Columns);
        // The opt-out leaves the column without an index; a plain reference has the default.
        Assert.Empty(IndexesOf(model, "RxQuiet"));
        Assert.Equal(["Parent"], Assert.Single(IndexesOf(model, "RxPlain")).Columns);
    }

    [ConformanceFact]
    public void ALiveDuplicateOfParentAndCodeIsRefusedAndOneBesideADeletedRowIsAllowed()
    {
        var model = Model();
        RxParent first, second;
        using (var seed = Open(model))
        {
            var one = seed.CreateObject<RxParent>();
            var two = seed.CreateObject<RxParent>();
            (first, second) = (one, two);
            var kept = seed.CreateObject<RxContact>();
            (kept.Parent, kept.Code) = (one, 7);
            var gone = seed.CreateObject<RxContact>();
            (gone.Parent, gone.Code) = (one, 8);
            seed.CommitChanges();
            seed.Delete(gone);
            seed.CommitChanges();
        }

        using var space = Open(model);
        var parent = space.GetObject<RxParent>(first);

        // The code of a deleted row is free again under the same parent.
        var again = space.CreateObject<RxContact>();
        (again.Parent, again.Code) = (parent, 8);
        // The same code under another parent is a different value.
        var other = space.CreateObject<RxContact>();
        (other.Parent, other.Code) = (space.GetObject<RxParent>(second), 7);
        space.CommitChanges();

        // A live duplicate is the typed violation naming the index and its columns, never values.
        var clash = space.CreateObject<RxContact>();
        (clash.Parent, clash.Code) = (parent, 7);
        var error = Assert.Throws<SpoUniqueViolationException>(() => space.CommitChanges());

        Assert.Equal(("RxContact", "ux_RxContact_Parent_Code"), (error.Table, error.Constraint));
        Assert.Equal(["Parent", "Code"], error.Columns);
        Assert.True(space.IsNewObject(clash));
        Assert.Equal(4L, Count("RxContact"));
    }

    [ConformanceFact]
    public void TheUniqueIndexOverTheKeyViewRefusesTheSameParentAndCode()
    {
        var model = Model();
        using var space = Open(model);
        var parent = space.CreateObject<RxParent>();
        var one = space.CreateObject<RxKeyed>();
        (one.Parent, one.Code) = (parent, 1);
        space.CommitChanges();

        var two = space.CreateObject<RxKeyed>();
        (two.Parent, two.Code) = (parent, 1);
        var error = Assert.Throws<SpoUniqueViolationException>(() => space.CommitChanges());

        Assert.Equal(["Parent", "Code"], error.Columns);
        Assert.Equal(1L, Count("RxKeyed"));
    }

    [ConformanceFact]
    public void CheckOnlyNamesAMissingDefaultIndexAndAnExtraOneIsNoDifference()
    {
        Open(Model()).Dispose();
        Open(Model(SpoSchemaMode.CheckOnly)).Dispose();

        Db.ApplyOperations(new Ops(m => m.DropIndex("RxPlain", "ix_RxPlain_Parent")).GetOperations());
        var error = Assert.Throws<SpoSchemaMismatchException>(() => Open(Model(SpoSchemaMode.CheckOnly)).Dispose());
        Assert.Equal([new SpoSchemaDifference(SpoSchemaMismatchKind.MissingIndex, "RxPlain") { Index = "ix_RxPlain_Parent" }], error.Differences);

        // An index on the opted-out column is more than the model asks for, which is no difference.
        Db.ApplyOperations(new Ops(m => m.CreateIndex("RxPlain", "ix_RxPlain_Parent", ["Parent"]).CreateIndex("RxQuiet", "ix_RxQuiet_Parent", ["Parent"])).GetOperations());
        Open(Model(SpoSchemaMode.CheckOnly)).Dispose();
    }

    [ConformanceFact]
    public void TheSnapshotRecordsTheDefaultIndexByFieldNumber()
    {
        var snapshot = Model().Snapshot.Entities;

        Assert.Contains(snapshot.Single(e => e.Table == "RxPlain").Indexes, fields => fields.SequenceEqual([1]));
        Assert.Empty(snapshot.Single(e => e.Table == "RxQuiet").Indexes);
        Assert.Empty(snapshot.Single(e => e.Table == "RxQuiet").IndexDefinitions);
    }

    private static Action<SpoMigrationBuilder> CreateTable(SpoModel model, string name) => m =>
    {
        var table = model.Schema.Tables.Single(t => t.Name == name);
        m.CreateTable(table.Name, table.Columns.Select(c => new SpoMigrationColumn(c.Name, c.StorageType, c.IsNullable)
        {
            MaxLength = c.MaxLength,
            Format = c.StorageType switch
            {
                SpoStorageType.Guid => c.GuidFormat.ToString(),
                SpoStorageType.DateTime => c.DateTimeFormat.ToString(),
                SpoStorageType.DateTimeOffset => c.DateTimeOffsetFormat.ToString(),
                _ => null,
            },
        }), table.PrimaryKey);
    };

    private string? Source => NewProvider().HasConnectionSource ? null : Db.ConnectionString;

    private SpoModel Migrated(params Action<SpoMigrationBuilder>[] releases) => Builder().UseSchemaMode(SpoSchemaMode.Migrate)
        .UseMigrations(releases.Select((up, i) => new SpoMigrationRegistration("app", i + 1, $"M{i + 1}", new Ops(up), null, false))).Build(NewProvider());

    // Release 1: the tables without the reference indexes, as a database made before this card has them.
    private Action<SpoMigrationBuilder> ReleaseOne(SpoModel plain) => m =>
    {
        foreach (var table in new[] { "RxParent", "RxContact", "RxCovered", "RxQuiet", "RxPlain", "RxKeyed" })
            CreateTable(plain, table)(m);
    };

    // Release 2: the indexes the model now has.
    private static void ReleaseTwo(SpoMigrationBuilder m) => m
        .CreateIndex("RxContact", "ix_RxContact_Parent", ["Parent"])
        .CreateUniqueIndex("RxContact", "ux_RxContact_Parent_Code", ["Parent", "Code"], SchemaIndexCondition.Equal("IsDeleted", false))
        .CreateIndex("RxCovered", "ix_RxCovered_Parent_Rank", ["Parent", "Rank"])
        .CreateIndex("RxPlain", "ix_RxPlain_Parent", ["Parent"])
        .CreateUniqueIndex("RxKeyed", "ux_RxKeyed_Parent_Code", ["Parent", "Code"]);

    [ConformanceFact]
    public void AnExistingDatabaseIsBroughtToTheModelByCreateIndexStepsAndReplayEqualsCreate()
    {
        var plain = Model();

        var error = Assert.Throws<SpoSchemaMismatchException>(() => SpoMigrationVerifier.ReplayMatchesModel(Migrated(ReleaseOne(plain)), Source));
        Assert.All(error.Differences, d => Assert.Equal(SpoSchemaMismatchKind.MissingIndex, d.Kind));
        Assert.Equal(
            ["ix_RxContact_Parent", "ix_RxCovered_Parent_Rank", "ix_RxPlain_Parent", "ux_RxContact_Parent_Code", "ux_RxKeyed_Parent_Code"],
            error.Differences.Select(d => d.Index!).Order(StringComparer.Ordinal));

        SpoMigrationVerifier.ReplayMatchesModel(Migrated(ReleaseOne(plain), ReleaseTwo), Source);
    }
}
