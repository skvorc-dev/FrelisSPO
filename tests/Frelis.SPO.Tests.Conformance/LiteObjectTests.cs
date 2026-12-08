using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("9d3e4f50-6172-4c83-9d94-aeb5c6d7e8f1")]
public partial class LtTag : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = "";
}

[SpoEntity("9d3e4f50-6172-4c83-9d94-aeb5c6d7e8f2")]
public partial class LtCode : SPOLiteObject<string>
{
    [SpoField(1)] public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = "";
}

[SpoEntity("9d3e4f50-6172-4c83-9d94-aeb5c6d7e8f3")]
public partial class LtSlot : SPOLiteObject<int>
{
    [SpoField(1)] public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = "";
}

[SpoEntity("9d3e4f50-6172-4c83-9d94-aeb5c6d7e8f4")]
public partial class LtTick : SPOLiteObject<long>
{
    [SpoField(1)] public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = "";
}

// A full entity that references lite entities.
[SpoEntity("9d3e4f50-6172-4c83-9d94-aeb5c6d7e8f5")]
public partial class LtNote : SPOBaseObject
{
    [SpoField(3)] public string Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); } = "";

    [SpoField(1), SpoAssociation("LtNote-Tag")] public partial LtTag? Tag { get; set; }

    [SpoKeyOf(nameof(Tag))] public partial Guid? TagId { get; }
    [SpoField(2), SpoAssociation("LtNote-Code")] public partial LtCode? Code { get; set; }

    [SpoKeyOf(nameof(Code))] public partial string? CodeId { get; }
}

// A lite entity that references a full entity.
[SpoEntity("9d3e4f50-6172-4c83-9d94-aeb5c6d7e8f6")]
public partial class LtPin : SPOLiteObject<long>
{
    [SpoField(1), SpoAssociation("LtPin-Note")] public partial LtNote Note { get; set; }

    [SpoKeyOf(nameof(Note))] public partial Guid NoteId { get; }
}

// A lite entity with its own name for the key column.
[SpoEntity("9d3e4f50-6172-4c83-9d94-aeb5c6d7e8f7")]
[SpoBaseObject(IdColumn = "lt_marker_id")]
public partial class LtMarker : SPOLiteObject<int>
{
    [SpoField(1)] public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = "";
}

public sealed class LiteObjectModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
        [LtTag.SpoMetadata, LtCode.SpoMetadata, LtSlot.SpoMetadata, LtTick.SpoMetadata, LtNote.SpoMetadata, LtPin.SpoMetadata, LtMarker.SpoMetadata];
}

public sealed class LiteCodeModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [LtCode.SpoMetadata];
}

/// <summary>
/// <c>SPOLiteObject&lt;TKey&gt;</c> end to end (D-92, D-110, P1.F3.4): only <c>Id</c> and the entity's own fields are stored, a delete
/// removes the row, there is no version check, and the model-wide switches and <c>KeepSuppliedAuditTimes()</c> do not reach it.
/// </summary>
public abstract class LiteObjectTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly string[] SystemColumns = ["CreatedAt", "ModifiedAt", "IsDeleted", "DeletedAt", "Version"];

    private static readonly string[] LiteTables = ["LtTag", "LtCode", "LtSlot", "LtTick", "LtMarker"];

    private SpoModel Model(Func<SpoModelBuilder, SpoModelBuilder>? configure = null, SpoSchemaMode mode = SpoSchemaMode.CreateOrCheck)
    {
        var builder = new SpoModelBuilder().AddModule<LiteObjectModule>().UseSchemaMode(mode);
        return (configure?.Invoke(builder) ?? builder).Build(NewProvider());
    }

    private long Count(string table) => Convert.ToInt64(Db.Scalar($"SELECT count(*) FROM \"{table}\""), System.Globalization.CultureInfo.InvariantCulture);

    // ---- One CRUD round per key type.

    private void InsertGetUpdateDelete<T>(SpoModel model, SpoKeyValue key, string table, Func<T, string> label, Action<T, string> setLabel)
        where T : SPOLiteObject
    {
        using (var space = model.OpenObjectSpace(Db))
        {
            setLabel(space.CreateObject<T>(key), "first");
            space.CommitChanges();
        }

        using (var space = model.OpenObjectSpace(Db))
        {
            var loaded = space.GetObjectByKey<T>(key)!;
            Assert.Equal("first", label(loaded));
            setLabel(loaded, "second");
            space.CommitChanges();
        }

        using (var space = model.OpenObjectSpace(Db))
        {
            Assert.Equal("second", label(space.GetObjectByKey<T>(key)!));
            space.Delete(space.GetObjectByKey<T>(key)!);
            space.CommitChanges();
        }

        Assert.Equal(0L, Count(table)); // a real DELETE: the row is gone
        using var read = model.OpenObjectSpace(Db);
        Assert.Null(read.GetObjectByKey<T>(key));
        Assert.Empty(read.Query<T>().ToList());
    }

    [ConformanceFact]
    public void AGuidKeyedLiteObjectInsertsGetsUpdatesAndDeletes()
    {
        var id = Guid.NewGuid();
        InsertGetUpdateDelete<LtTag>(Model(), new SpoKeyValue(id), "LtTag", t => t.Label, (t, v) => t.Label = v);
    }

    [ConformanceFact]
    public void AStringKeyedLiteObjectInsertsGetsUpdatesAndDeletes() =>
        InsertGetUpdateDelete<LtCode>(Model(), new SpoKeyValue("HR"), "LtCode", c => c.Label, (c, v) => c.Label = v);

    [ConformanceFact]
    public void AnIntKeyedLiteObjectInsertsGetsUpdatesAndDeletes() =>
        InsertGetUpdateDelete<LtSlot>(Model(), new SpoKeyValue(0), "LtSlot", s => s.Label, (s, v) => s.Label = v);

    [ConformanceFact]
    public void ALongKeyedLiteObjectInsertsGetsUpdatesAndDeletes() =>
        InsertGetUpdateDelete<LtTick>(Model(), new SpoKeyValue(9_000_000_000L), "LtTick", t => t.Label, (t, v) => t.Label = v);

    [ConformanceFact]
    public void AnEmptyGuidIsFilledWithAUuidV7AtAddAndASuppliedOneIsKept()
    {
        var model = Model();
        var supplied = Guid.NewGuid();
        Guid filled;
        using (var space = model.OpenObjectSpace(Db))
        {
            var generated = space.CreateObject<LtTag>();
            generated.Label = "generated";
            space.CreateObject<LtTag>(supplied).Label = "supplied";
            filled = generated.Id;
            Assert.NotEqual(Guid.Empty, filled);
            Assert.Equal(7, filled.Version);
            space.CommitChanges();
        }

        using var read = model.OpenObjectSpace(Db);
        Assert.Equal("generated", read.GetObjectByKey<LtTag>(filled)!.Label);
        Assert.Equal("supplied", read.GetObjectByKey<LtTag>(supplied)!.Label);
    }

    [ConformanceFact]
    public void AQueryOnIdWorksForEveryKeyType()
    {
        var model = Model();
        var tag = Guid.NewGuid();
        using (var space = model.OpenObjectSpace(Db))
        {
            space.CreateObject<LtTag>(tag).Label = "x";
            space.CreateObject<LtTag>().Label = "y";
            space.CreateObject<LtCode>("HR").Label = "Croatia";
            space.CreateObject<LtCode>("AT").Label = "Austria";
            space.CreateObject<LtSlot>(1).Label = "one";
            space.CreateObject<LtSlot>(2).Label = "two";
            space.CreateObject<LtTick>(10_000_000_000L).Label = "big";
            space.CreateObject<LtTick>(3L).Label = "small";
            space.CommitChanges();
        }

        using var read = model.OpenObjectSpace(Db);
        Assert.Equal("x", read.Query<LtTag>().Single(t => t.Id == tag).Label);
        Assert.Equal(["AT", "HR"], read.Query<LtCode>().OrderBy(c => c.Id).Select(c => c.Id).ToList());
        Assert.Equal("Croatia", read.Query<LtCode>().Single(c => c.Id == "HR").Label);
        Assert.Equal("two", read.Query<LtSlot>().Single(s => s.Id > 1).Label);
        Assert.Equal("big", read.Query<LtTick>().Single(t => t.Id >= 5_000_000_000L).Label);
        Assert.Equal(2, read.Query<LtTag>().Count(t => t.Id != Guid.Empty));
    }

    // ---- No soft delete, no version, no audit times.

    [ConformanceFact]
    public void IncludeDeletedOnALiteObjectIsNotSupported()
    {
        using var space = Model().OpenObjectSpace(Db);

        var ex = Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<LtCode>().IncludeDeleted().ToList());

        Assert.Equal("SPO1013", ex.Code);
    }

    [ConformanceFact]
    public void AnUpdateHasNoVersionCheckSoTheLastWriterWins()
    {
        var model = Model();
        using (var seed = model.OpenObjectSpace(Db))
        {
            seed.CreateObject<LtCode>("HR").Label = "seed";
            seed.CommitChanges();
        }

        using var first = model.OpenObjectSpace(Db);
        using var second = model.OpenObjectSpace(Db);
        first.GetObjectByKey<LtCode>("HR")!.Label = "first";
        second.GetObjectByKey<LtCode>("HR")!.Label = "second";
        second.CommitChanges();
        first.CommitChanges();

        using var read = model.OpenObjectSpace(Db);
        Assert.Equal("first", read.GetObjectByKey<LtCode>("HR")!.Label);
    }

    [ConformanceFact]
    public void ADeleteOfARowDeletedElsewhereChangesNoRowAndIsAnError()
    {
        var model = Model();
        using (var seed = model.OpenObjectSpace(Db))
        {
            seed.CreateObject<LtSlot>(5).Label = "five";
            seed.CommitChanges();
        }

        using var first = model.OpenObjectSpace(Db);
        using var second = model.OpenObjectSpace(Db);
        first.Delete(first.GetObjectByKey<LtSlot>(5)!);
        second.Delete(second.GetObjectByKey<LtSlot>(5)!);
        second.CommitChanges();

        var ex = Assert.Throws<SpoObjectSpaceException>(() => first.CommitChanges());

        Assert.Equal("SPO1021", ex.Code);
        Assert.Equal(0L, Count("LtSlot"));
    }

    [ConformanceFact]
    public void ALiteTableHasOnlyIdAndItsOwnColumns()
    {
        Model().OpenObjectSpace(Db).Dispose();

        foreach (var table in LiteTables.Where(t => t != "LtMarker"))
        {
            Assert.Equal(["Id", "Label"], Db.ColumnNames(table));
            Assert.Equal("Id", Db.PrimaryKeyColumn(table));
        }
        Assert.Equal(["Id", "Note"], Db.ColumnNames("LtPin")); // the reference is the column
        Assert.Contains("Version", Db.ColumnNames("LtNote")); // the full entity beside them keeps its system columns
    }

    [ConformanceFact]
    public void TheModelSwitchesAndKeepSuppliedAuditTimesDoNotTouchALiteObject()
    {
        foreach (var (softDelete, versioning) in new[] { (true, true), (false, false) })
        {
            var model = Model(b => b.UseSoftDelete(softDelete).UseVersioning(versioning).UseBaseObject(o => o.KeepSuppliedAuditTimes()));

            foreach (var table in LiteTables)
            {
                var columns = model.Schema.Tables.Single(t => t.Name == table).Columns.Select(c => c.Name).ToArray();
                Assert.Equal(2, columns.Length);
                Assert.DoesNotContain(columns, c => SystemColumns.Contains(c));
            }
        }

        var kept = Model(b => b.UseSoftDelete(true).UseVersioning(true).UseBaseObject(o => o.KeepSuppliedAuditTimes()));
        using (var space = kept.OpenObjectSpace(Db))
        {
            space.CreateObject<LtCode>("HR").Label = "a";
            space.CommitChanges();
            space.Delete(space.GetObjectByKey<LtCode>("HR")!);
            space.CommitChanges();
        }
        Assert.Equal(0L, Count("LtCode"));
    }

    [ConformanceFact]
    public void ModelSystemColumnNamesAddNoColumnToALiteObject()
    {
        var model = Model(b => b.UseBaseObject(o => o.Column(SpoBaseColumn.CreatedAt, "created_at").Column(SpoBaseColumn.Version, "row_version")));
        model.OpenObjectSpace(Db).Dispose();

        Assert.Equal(["Id", "Label"], Db.ColumnNames("LtCode"));
        Assert.Contains("created_at", Db.ColumnNames("LtNote"));
    }

    // ---- CheckOnly sees no optional columns.

    [ConformanceFact]
    public void CheckOnlyAcceptsALiteTableWithOnlyIdAndItsOwnColumnsWhateverTheSwitches()
    {
        Db.Execute(Db.Ddl("CREATE TABLE \"LtCode\" (\"Id\" TEXT NOT NULL, \"Label\" TEXT NOT NULL, PRIMARY KEY (\"Id\"))"));

        foreach (var (softDelete, versioning) in new[] { (true, true), (false, false) })
        {
            var model = new SpoModelBuilder().AddModule<LiteCodeModule>().UseSoftDelete(softDelete).UseVersioning(versioning)
                .UseSchemaMode(SpoSchemaMode.CheckOnly).Build(NewProvider());
            using var space = model.OpenObjectSpace(Db);
            space.CreateObject<LtCode>($"{softDelete}").Label = "ok";
            space.CommitChanges();
        }

        Assert.Equal(2L, Count("LtCode"));
    }

    [ConformanceFact]
    public void CheckOnlyNamesASystemColumnOnALiteTableAsExtra()
    {
        Db.Execute(Db.Ddl("CREATE TABLE \"LtCode\" (\"Id\" TEXT NOT NULL, \"IsDeleted\" BOOL NOT NULL, \"Label\" TEXT NOT NULL, PRIMARY KEY (\"Id\"))"));
        var model = new SpoModelBuilder().AddModule<LiteCodeModule>().UseSchemaMode(SpoSchemaMode.CheckOnly).Build(NewProvider());

        var ex = Assert.Throws<SpoSchemaMismatchException>(() => model.OpenObjectSpace(Db));

        Assert.Equal((SpoSchemaMismatchKind.ExtraColumn, "LtCode", "IsDeleted"), (ex.Kind, ex.Table, ex.Column));
    }

    // ---- References between lite and full entities.

    [ConformanceFact]
    public void ReferencesRunFromAFullToALiteObjectAndBackAndLoadThroughInclude()
    {
        var model = Model();
        long pinId;
        using (var space = model.OpenObjectSpace(Db))
        {
            // Referrers first; the save writes the targets first (A-08).
            var pin = space.CreateObject<LtPin>(1L);
            var note = space.CreateObject<LtNote>();
            note.Text = "hello";
            var tag = space.CreateObject<LtTag>();
            tag.Label = "urgent";
            var code = space.CreateObject<LtCode>("HR");
            code.Label = "Croatia";
            note.Tag = tag;
            note.Code = code;
            pin.Note = note;
            Assert.Equal((tag.Id, "HR", note.Id), (note.TagId, note.CodeId, pin.NoteId)); // the setter writes value.Id
            pinId = pin.Id;
            space.CommitChanges();
        }

        using var read = model.OpenObjectSpace(Db);
        var loadedNote = read.Query<LtNote>().Include(n => n.Tag).Include(n => n.Code).Single();
        Assert.Equal("urgent", loadedNote.Tag!.Label);
        Assert.Equal("Croatia", loadedNote.Code!.Label);
        var loadedPin = read.Query<LtPin>().Include(p => p.Note).Single(p => p.Id == pinId);
        Assert.Same(loadedNote, loadedPin.Note);
    }

    [ConformanceFact]
    public void AForeignKeyToAMissingLiteObjectViolatesTheConstraint()
    {
        using var space = Model().OpenObjectSpace(Db);
        var ltNote = space.CreateObject<LtNote>();
        ltNote.Text = "dangling";
        ReferenceKey.Set(ltNote, "Code", "XX");

        Assert.Throws<SpoForeignKeyViolationException>(() => space.CommitChanges());
    }

    [ConformanceFact]
    public void DeletingALiteObjectThatIsStillReferencedIsRefusedByTheGuard()
    {
        var model = Model();
        using (var space = model.OpenObjectSpace(Db))
        {
            var note = space.CreateObject<LtNote>();
            note.Text = "n";
            var ltCode = space.CreateObject<LtCode>("HR");
            ltCode.Label = "Croatia";
            note.Code = ltCode;
            space.CommitChanges();
        }

        using var other = model.OpenObjectSpace(Db);
        other.Delete(other.GetObjectByKey<LtCode>("HR")!);

        // The guard in front of a real delete (D-83) names the referring class before the database has to refuse the statement.
        var error = Assert.Throws<SpoReferencedObjectException>(() => other.CommitChanges());
        Assert.EndsWith("LtNote", Assert.Single(error.Referrers).Entity, StringComparison.Ordinal);
        Assert.Equal(1L, Count("LtCode")); // rolled back
    }

    // ---- IdColumn on a lite entity.

    [ConformanceFact]
    public void IdColumnRenamesTheKeyColumnOfALiteObject()
    {
        var model = Model();
        using (var space = model.OpenObjectSpace(Db))
        {
            space.CreateObject<LtMarker>(7).Label = "seven";
            space.CreateObject<LtMarker>(8).Label = "eight";
            space.CommitChanges();
        }

        Assert.Equal(["lt_marker_id", "Label"], Db.ColumnNames("LtMarker"));
        Assert.Equal("lt_marker_id", Db.PrimaryKeyColumn("LtMarker"));

        using (var space = model.OpenObjectSpace(Db))
        {
            Assert.Equal("seven", space.GetObjectByKey<LtMarker>(7)!.Label);
            Assert.Equal("eight", space.Query<LtMarker>().Single(m => m.Id == 8).Label);
            space.GetObjectByKey<LtMarker>(7)!.Label = "changed";
            space.Delete(space.GetObjectByKey<LtMarker>(8)!);
            space.CommitChanges();
        }

        using var read = model.OpenObjectSpace(Db);
        Assert.Equal("changed", read.GetObjectByKey<LtMarker>(7)!.Label);
        Assert.Null(read.GetObjectByKey<LtMarker>(8));
        Assert.Equal(1L, Count("LtMarker"));
    }

    [ConformanceFact]
    public void AModelIdColumnNameAppliesToALiteObject()
    {
        var model = Model(b => b.UseBaseObject(o => o.Column(SpoBaseColumn.Id, "code_key")));
        using (var space = model.OpenObjectSpace(Db))
        {
            space.CreateObject<LtCode>("HR").Label = "Croatia";
            space.CommitChanges();
        }

        Assert.Equal(["code_key", "Label"], Db.ColumnNames("LtCode"));
        Assert.Equal(["lt_marker_id", "Label"], Db.ColumnNames("LtMarker")); // the entity's own name wins
        using var read = model.OpenObjectSpace(Db);
        Assert.Equal("Croatia", read.GetObjectByKey<LtCode>("HR")!.Label);
    }
}
