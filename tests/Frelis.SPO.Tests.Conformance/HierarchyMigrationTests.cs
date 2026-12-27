using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>A root that lives alone in release 1 and gains a derived class in release 2.</summary>
[SpoEntity("4a7b8c10-2d3e-4f50-8a61-b2c3d4e5f701")]
public partial class HmNote : SPOLiteObject<Guid>
{
    [SpoField(1), SpoMaxLength(40)] public string Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); } = "";
}

[SpoEntity("4a7b8c10-2d3e-4f50-8a61-b2c3d4e5f702"), SpoMapInheritance(SpoInheritance.ParentTable)]
public sealed partial class HmUrgentNote : HmNote
{
    [SpoField(2)] public int Level { get => field; set => SetPropertyValue(nameof(Level), ref field, value); }
}

public sealed class HierarchyFirstReleaseModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [HmNote.SpoMetadata];
}

public sealed class HierarchySecondReleaseModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [HmNote.SpoMetadata, HmUrgentNote.SpoMetadata];
}

/// <summary>
/// Migrations of a hierarchy (card P1.F2b.3, D-84): the first derived class of a root with rows adds <c>spo_type</c> with the root's own id as
/// the default for the rows that are there, a parent-table class adds nullable columns, an own table is created with its foreign key, and
/// the scaffolded migrations replay to the model.
/// </summary>
public abstract class HierarchyMigrationTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    /// <summary>Replays scaffolded operations through the public builder, as the scaffolded class does.</summary>
    private sealed class Replay(IReadOnlyList<SpoMigrationOperation> operations) : SpoMigration
    {
        protected override void Up(SpoMigrationBuilder m)
        {
            foreach (var o in operations)
            {
                _ = o.Kind switch
                {
                    SpoMigrationOperationKind.CreateTable => m.CreateTable(o.Table, o.Columns, o.KeyColumns, o.ForeignKeys, o.UniqueKeys),
                    SpoMigrationOperationKind.AddColumn => m.AddColumn(o.Table, o.Column!),
                    SpoMigrationOperationKind.CreateIndex when o.Condition is { } c => m.CreateIndex(o.Table, o.Name!, o.KeyColumns, c),
                    SpoMigrationOperationKind.CreateIndex => m.CreateIndex(o.Table, o.Name!, o.KeyColumns),
                    SpoMigrationOperationKind.CreateUniqueIndex => m.CreateUniqueIndex(o.Table, o.Name!, o.KeyColumns),
                    _ => throw new InvalidOperationException(o.Kind.ToString()),
                };
            }
        }
    }

    private SpoMigrationScaffoldResult Scaffold(SpoModelBuilder builder, string? previous, long version)
    {
        var result = SpoMigrationScaffolder.Scaffold(builder.Define(), NewProvider(), previous, new SpoMigrationScaffoldOptions { Version = version, Name = "M" + version });
        Assert.Empty(result.Refused);
        return result;
    }

    private static SpoMigrationRegistration Registration(SpoMigrationScaffoldResult result, long version) =>
        new("app", version, "M" + version, new Replay(result.Operations), null, result.LosesData);

    private SpoModel Migrating(SpoModelBuilder builder, params SpoMigrationRegistration[] migrations) =>
        builder.UseSchemaMode(SpoSchemaMode.Migrate).UseMigrations(migrations).Build(NewProvider());

    private void ReplayMatchesModel(SpoModel model) =>
        SpoMigrationVerifier.ReplayMatchesModel(model, NewProvider().HasConnectionSource ? null : Db.ConnectionString);

    private static SpoModelBuilder First() => new SpoModelBuilder().AddModule<HierarchyFirstReleaseModule>();

    private static SpoModelBuilder Second() => new SpoModelBuilder().AddModule<HierarchySecondReleaseModule>();

    [ConformanceFact]
    public void TheFirstDerivedClassAddsTheTypeColumnWithTheRootsIdAsTheDefaultForExistingRows()
    {
        var first = Scaffold(First(), null, 1);
        var model1 = Migrating(First(), Registration(first, 1));
        Db.ApplyMigrations(model1);
        using (var space = Db.OpenObjectSpace(model1))
        {
            space.CreateObject<HmNote>().Text = "one";
            space.CreateObject<HmNote>().Text = "two";
            space.CommitChanges();
        }

        var second = Scaffold(Second(), first.Snapshot, 2);
        var type = Assert.Single(second.Operations, o => o is { Kind: SpoMigrationOperationKind.AddColumn, Column.Name: "spo_type" });
        Assert.False(type.Column!.IsNullable);
        Assert.Equal(HmNote.SpoMetadata.Id.Value, type.Column.DefaultValue);
        Assert.Contains("DefaultValue = new Guid(\"" + HmNote.SpoMetadata.Id.Value.ToString("D") + "\")", second.MigrationCode, StringComparison.Ordinal);
        Assert.True(Assert.Single(second.Operations, o => o is { Kind: SpoMigrationOperationKind.AddColumn, Column.Name: "Level" }).Column!.IsNullable);
        Assert.Contains(second.Operations, o => o.Kind == SpoMigrationOperationKind.CreateIndex && o.KeyColumns.SequenceEqual(["spo_type"]));

        Db.ApplyMigrations(Migrating(Second(), Registration(first, 1), Registration(second, 2)));

        var types = Db.Rows("SELECT \"spo_type\" FROM \"HmNote\"").Select(row => Db.ToGuid(row[0]!)).ToList();
        Assert.Equal([HmNote.SpoMetadata.Id.Value, HmNote.SpoMetadata.Id.Value], types);
    }

    [ConformanceFact]
    public void ADerivedClassAddedByALaterMigrationReplaysToTheModel()
    {
        var first = Scaffold(First(), null, 1);
        var second = Scaffold(Second(), first.Snapshot, 2);

        ReplayMatchesModel(Migrating(Second(), Registration(first, 1), Registration(second, 2)));
    }

    [ConformanceFact]
    public void AHierarchyWithAnOwnTableIsCreatedByItsFirstMigrationAndReplaysToTheModel()
    {
        var first = Scaffold(new SpoModelBuilder().AddModule<HierarchySchemaModule>(), null, 1);
        var note = first.Operations.Single(o => o.Kind == SpoMigrationOperationKind.CreateTable && o.Table == "HdCreditNote");
        Assert.Equal("HdDocument", Assert.Single(note.ForeignKeys).ReferencedTable);
        // The columns of the parent-table classes are columns of the tables that hold them.
        Assert.Contains(first.Operations.Single(o => o.Kind == SpoMigrationOperationKind.CreateTable && o.Table == "HdDocument").Columns, c => c.Name == "Total" && c.IsNullable);
        Assert.Contains(note.Columns, c => c.Name == "Share" && c.IsNullable);

        ReplayMatchesModel(Migrating(new SpoModelBuilder().AddModule<HierarchySchemaModule>(), Registration(first, 1)));
    }

    [ConformanceFact]
    public void TheTypeTableIsCreatedByTheBuiltInMigrationAndFilledByMigrate()
    {
        var first = Scaffold(First(), null, 1);
        var second = Scaffold(Second(), first.Snapshot, 2);
        var model = Migrating(Second(), Registration(first, 1), Registration(second, 2));

        Db.ApplyMigrations(model);

        var rows = Db.Rows("SELECT \"type_id\", \"name\", \"class\", \"root\" FROM \"spo_types\"")
            .ToDictionary(row => Db.ToGuid(row[0]!), row => ((string)row[1]!, (string)row[2]!, (string)row[3]!));
        Assert.Equal(2, rows.Count);
        Assert.Equal(("HmNote", typeof(HmNote).FullName!, "HmNote"), rows[HmNote.SpoMetadata.Id.Value]);
        Assert.Equal(("HmUrgentNote", typeof(HmUrgentNote).FullName!, "HmNote"), rows[HmUrgentNote.SpoMetadata.Id.Value]);
    }
}
