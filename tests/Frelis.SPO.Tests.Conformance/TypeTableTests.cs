using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Schema;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// The type table <c>spo_types</c> (card P1.F2b.3, D-84): a row per class of a hierarchy, written by the modes that create or migrate,
/// upsert only, compared by <c>CheckOnly</c>.
/// </summary>
public abstract class TypeTableTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private SpoModel Model<TModule>(SpoSchemaMode mode, string? prefix = null) where TModule : ISpoModule, new()
    {
        var builder = new SpoModelBuilder().AddModule<TModule>().UseSchemaMode(mode);
        return (prefix is null ? builder : builder.UseTablePrefix(prefix)).Build(NewProvider());
    }

    // What opening a layer does to the schema: the check or creation, then the rows of the type table.
    private void Prepare(SpoModel model)
    {
        using var connection = OpenConnection();
        model.PrepareLayerConnection(connection);
    }

    private Dictionary<Guid, (string Name, string Class, string Root)> Rows(string table = "spo_types") =>
        Db.Rows($"SELECT \"type_id\", \"name\", \"class\", \"root\" FROM \"{table}\"")
            .ToDictionary(row => Db.ToGuid(row[0]!), row => ((string)row[1]!, (string)row[2]!, (string)row[3]!));

    [ConformanceFact]
    public void CreateOrCheckCreatesTheTableWithARowForEveryClassOfTheHierarchy()
    {
        Prepare(Model<HierarchySchemaModule>(SpoSchemaMode.CreateOrCheck));

        var rows = Rows();
        Assert.Equal(4, rows.Count); // the plain class HdMemo has none
        Assert.Equal(("Business document", typeof(HdDocument).FullName!, "HdDocument"), rows[HdDocument.SpoMetadata.Id.Value]); // the root's [SpoTypeName]
        Assert.Equal(("HdInvoice", typeof(HdInvoice).FullName!, "HdDocument"), rows[HdInvoice.SpoMetadata.Id.Value]);
        Assert.Equal(("Credit note", typeof(HdCreditNote).FullName!, "HdDocument"), rows[HdCreditNote.SpoMetadata.Id.Value]); // [SpoTypeName]
        Assert.Equal(("HdPartialCredit", typeof(HdPartialCredit).FullName!, "HdDocument"), rows[HdPartialCredit.SpoMetadata.Id.Value]);
    }

    [ConformanceFact]
    public void TheTableTakesTheModelsTablePrefix()
    {
        Prepare(Model<HierarchySchemaModule>(SpoSchemaMode.CreateOrCheck, "app_"));

        Assert.Equal(4, Rows("app_spo_types").Count);
    }

    [ConformanceFact]
    public void ASecondRunChangesNothingAndARowThatWasEditedIsWrittenBack()
    {
        Prepare(Model<HierarchySchemaModule>(SpoSchemaMode.CreateOrCheck));
        Db.Execute($"UPDATE \"spo_types\" SET \"name\" = 'edited' WHERE \"type_id\" = {Db.GuidLiteral(HdInvoice.SpoMetadata.Id.Value)}");

        Prepare(Model<HierarchySchemaModule>(SpoSchemaMode.CreateOrCheck)); // a model checks a database once; another instance runs again

        Assert.Equal("HdInvoice", Rows()[HdInvoice.SpoMetadata.Id.Value].Name);
        Assert.Equal(4, Rows().Count);
    }

    private static EntityMetadata Renamed(EntityMetadata derived, string typeName)
    {
        var old = derived.Hierarchy!;
        return new EntityMetadata(derived.Id, derived.ClrName, derived.Properties, derived.CreateInstance, derived.TableName, derived.BaseObject, derived.TablePrefix)
        {
            Associations = derived.Associations,
            Indexes = derived.Indexes,
            Rows = derived.Rows,
            Hierarchy = new HierarchyMetadata(old.RootId, old.ParentId, old.Mode, old.TableId, old.ParentSlotEnd, old.ParentFieldNumbers, typeName),
        };
    }

    private sealed class RenamedModule : ISpoModule
    {
        public IEnumerable<EntityMetadata> Entities => [HdDocument.SpoMetadata, Renamed(HdInvoice.SpoMetadata, "Sales invoice")];
    }

    [ConformanceFact]
    public void ARenamedTypeUpdatesItsRowAndKeepsTheGuid()
    {
        Prepare(Model<HierarchyParentTableModule>(SpoSchemaMode.CreateOrCheck));
        Assert.Equal("HdInvoice", Rows()[HdInvoice.SpoMetadata.Id.Value].Name);

        Prepare(Model<RenamedModule>(SpoSchemaMode.CreateOrCheck));

        var rows = Rows();
        Assert.Equal(2, rows.Count);
        Assert.Equal("Sales invoice", rows[HdInvoice.SpoMetadata.Id.Value].Name);
    }

    [ConformanceFact]
    public void AClassRemovedFromTheModelKeepsItsRow()
    {
        Prepare(Model<HierarchySchemaModule>(SpoSchemaMode.CreateOrCheck));

        Prepare(Model<HierarchyParentTableModule>(SpoSchemaMode.CreateOrCheck)); // without the credit note classes

        Assert.Equal(4, Rows().Count);
    }

    [ConformanceFact]
    public void TwoModelsThatShareADatabaseKeepEachOthersRows()
    {
        var documents = Model<HierarchySchemaModule>(SpoSchemaMode.CreateOrCheck);
        var notes = Model<HierarchySecondReleaseModule>(SpoSchemaMode.CreateOrCheck);
        Prepare(documents);

        // The second model's tables are its own; what it shares is the type table, which it fills without touching the first model's rows.
        using (var connection = OpenConnection())
            TypeTableSync.Run(connection, notes.TypeTable!, notes.TypeRows, SpoSchemaMode.CreateOrCheck);
        Prepare(Model<HierarchySchemaModule>(SpoSchemaMode.CreateOrCheck));

        var rows = Rows();
        Assert.Equal(6, rows.Count);
        Assert.True(rows.ContainsKey(HmUrgentNote.SpoMetadata.Id.Value));
        Assert.True(rows.ContainsKey(HdCreditNote.SpoMetadata.Id.Value));
    }

    [ConformanceFact]
    public void CheckOnlyNamesMissingRowsAndChangesNothing()
    {
        using (var connection = OpenConnection())
            connection.EnsureSchema(Model<HierarchySchemaModule>(SpoSchemaMode.CreateOrCheck).Schema, SpoSchemaMode.CreateOrCheck); // the tables, no rows
        var before = Db.SchemaFingerprint();

        var error = Assert.Throws<SpoSchemaMismatchException>(() => Prepare(Model<HierarchySchemaModule>(SpoSchemaMode.CheckOnly)));

        Assert.Equal(4, error.Differences.Count(d => d.Kind == SpoSchemaMismatchKind.TypeRowMissing));
        Assert.Contains(new SpoSchemaDifference(SpoSchemaMismatchKind.TypeRowMissing, "spo_types", typeof(HdInvoice).FullName), error.Differences);
        Assert.Empty(Rows());
        Assert.Equal(before, Db.SchemaFingerprint());
    }

    [ConformanceFact]
    public void CheckOnlyNamesADifferingRowAndChangesNothing()
    {
        Prepare(Model<HierarchySchemaModule>(SpoSchemaMode.CreateOrCheck));
        Db.Execute($"UPDATE \"spo_types\" SET \"name\" = 'edited' WHERE \"type_id\" = {Db.GuidLiteral(HdInvoice.SpoMetadata.Id.Value)}");

        var error = Assert.Throws<SpoSchemaMismatchException>(() => Prepare(Model<HierarchySchemaModule>(SpoSchemaMode.CheckOnly)));

        Assert.Equal(new SpoSchemaDifference(SpoSchemaMismatchKind.TypeRowDiffers, "spo_types", typeof(HdInvoice).FullName), Assert.Single(error.Differences));
        Assert.Equal("edited", Rows()[HdInvoice.SpoMetadata.Id.Value].Name);
    }

    [ConformanceFact]
    public void ARowOfATypeTheModelDoesNotKnowIsNotADifference()
    {
        // Another model, or another module subset of this database, shares the table and its prefix: its rows are none of this model's business.
        var documents = Model<HierarchySchemaModule>(SpoSchemaMode.CreateOrCheck);
        var notes = Model<HierarchySecondReleaseModule>(SpoSchemaMode.CreateOrCheck);
        Prepare(documents);
        using (var connection = OpenConnection())
            TypeTableSync.Run(connection, notes.TypeTable!, notes.TypeRows, SpoSchemaMode.CreateOrCheck);
        Db.Execute($"INSERT INTO \"spo_types\" (\"type_id\", \"name\", \"class\", \"root\") VALUES ({Db.GuidLiteral(Guid.Parse("0195f3a0-0000-7000-8000-0000000000a1"))}, 'Gone', 'App.Gone', 'Gone')");

        Prepare(Model<HierarchySchemaModule>(SpoSchemaMode.CheckOnly));

        Assert.Equal(7, Rows().Count);
    }

    [ConformanceFact]
    public void AModelWithoutAHierarchyHasNoTypeTable()
    {
        var model = Model<HierarchyRootOnlyModule>(SpoSchemaMode.CreateOrCheck);

        Assert.DoesNotContain(model.Schema.Tables, t => t.Name == "spo_types");
    }
}
