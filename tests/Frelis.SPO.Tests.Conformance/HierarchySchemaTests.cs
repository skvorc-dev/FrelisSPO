using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>A class of the mixed chain's hierarchy whose fields live as nullable columns of the root's table.</summary>
[SpoEntity("4a7b8c10-2d3e-4f50-8a61-b2c3d4e5f604"), SpoMapInheritance(SpoInheritance.ParentTable)]
public sealed partial class HdInvoice : HdDocument
{
    [SpoField(2)] public int Total { get => field; set => SetPropertyValue(nameof(Total), ref field, value); }
}

/// <summary>A second parent-table class whose property takes the column name of <see cref="HdInvoice.Total"/>: the collision case.</summary>
[SpoEntity("4a7b8c10-2d3e-4f50-8a61-b2c3d4e5f605"), SpoMapInheritance(SpoInheritance.ParentTable)]
public sealed partial class HdReceipt : HdDocument
{
    [SpoField(5), SpoColumn("Total")] public int Amount { get => field; set => SetPropertyValue(nameof(Amount), ref field, value); }
}

/// <summary>A root without derived classes: its schema must be what it was before inheritance existed.</summary>
[SpoEntity("4a7b8c10-2d3e-4f50-8a61-b2c3d4e5f606")]
public partial class HdMemo : SPOLiteObject<Guid>
{
    [SpoField(1), SpoMaxLength(40)] public string Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); } = "";
}

public sealed class HierarchySchemaModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
        [HdDocument.SpoMetadata, HdInvoice.SpoMetadata, HdCreditNote.SpoMetadata, HdPartialCredit.SpoMetadata, HdMemo.SpoMetadata];
}

public sealed class HierarchyRootOnlyModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [HdDocument.SpoMetadata, HdMemo.SpoMetadata];
}

/// <summary>The classes of a hierarchy that has no own table.</summary>
public sealed class HierarchyParentTableModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [HdDocument.SpoMetadata, HdInvoice.SpoMetadata];
}

public sealed class HierarchyCollisionModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [HdDocument.SpoMetadata, HdInvoice.SpoMetadata, HdReceipt.SpoMetadata];
}

/// <summary>The classes that make up the hierarchy, split over two modules for the subset checks.</summary>
public sealed class HierarchyBaseModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [HdDocument.SpoMetadata, HdCreditNote.SpoMetadata];
}

public sealed class HierarchyDerivedModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [HdInvoice.SpoMetadata];
}

/// <summary>
/// The schema of a hierarchy (card P1.F2b.2, D-84): the type column on the root table, the columns of a parent-table class beside its
/// ancestors', an own table joined by its id, the activation checks and what <c>CheckOnly</c> reports. The mixed chain is
/// document (root) → credit note (own table) → partial credit (parent table of the credit note), and invoice (parent table of the document).
/// </summary>
public abstract class HierarchySchemaTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private SpoModel Model<TModule>() where TModule : ISpoModule, new() => new SpoModelBuilder().AddModule<TModule>().Build(NewProvider());

    private static SchemaTable Table(SpoModel model, string name) => model.Schema.Tables.Single(t => t.Name == name);

    [ConformanceFact]
    public void TheRootTableHasTheTypeColumnAndTheColumnsOfItsParentTableClasses()
    {
        var document = Table(Model<HierarchySchemaModule>(), "HdDocument");

        var type = document.Columns.Single(c => c.Name == "spo_type");
        Assert.Equal(SpoStorageType.Guid, type.StorageType);
        Assert.False(type.IsNullable);
        // After the system columns, before the root's own fields.
        Assert.Equal(["Id", "CreatedAt", "ModifiedAt", "IsDeleted", "DeletedAt", "Version", "CreatedBy", "ModifiedBy", "DeletedBy", "spo_type", "Number", "Total"],
            document.Columns.Select(c => c.Name));
        Assert.False(document.Columns.Single(c => c.Name == "Number").IsNullable);
        Assert.True(document.Columns.Single(c => c.Name == "Total").IsNullable); // a required property of a class of another type
        Assert.Contains(document.Indexes, index => index.Columns.SequenceEqual(["spo_type"]) && !index.IsUnique);
    }

    [ConformanceFact]
    public void AnOwnTableHasItsKeyAndItsColumnsAndAForeignKeyToTheNearestTable()
    {
        var model = Model<HierarchySchemaModule>();
        var note = Table(model, "HdCreditNote");

        Assert.Equal(["Id", "Reason", "Share"], note.Columns.Select(c => c.Name)); // no system columns, no type column
        Assert.Equal(["Id"], note.PrimaryKey);
        Assert.False(note.Columns.Single(c => c.Name == "Reason").IsNullable);
        Assert.True(note.Columns.Single(c => c.Name == "Share").IsNullable); // partial credit shares the credit note's table
        var key = Assert.Single(note.ForeignKeys);
        Assert.Equal(["Id"], key.Columns);
        Assert.Equal("HdDocument", key.ReferencedTable);
        Assert.Equal(["Id"], key.ReferencedColumns);
        Assert.Equal(40, note.Columns.Single(c => c.Name == "Reason").MaxLength);
        // One table per root and own-table class: the parent-table classes have none.
        Assert.Equal(["HdDocument", "HdCreditNote", "HdMemo", "spo_types"], model.Schema.Tables.Select(t => t.Name)); // the type table behind the entity tables
    }

    [ConformanceFact]
    public void ARootWithoutDerivedClassesHasNoTypeColumn()
    {
        var memo = Table(Model<HierarchySchemaModule>(), "HdMemo");
        Assert.Equal(["Id", "Text"], memo.Columns.Select(c => c.Name));
        Assert.Empty(memo.ForeignKeys);

        var document = Table(Model<HierarchyRootOnlyModule>(), "HdDocument");
        Assert.DoesNotContain(document.Columns, c => c.Name == "spo_type");
        Assert.Empty(document.Indexes);
    }

    [ConformanceFact]
    public void TheSchemaIsCreatedAndPassesCheckOnly()
    {
        var model = Model<HierarchySchemaModule>();
        using (var connection = OpenConnection())
            connection.EnsureSchema(model.Schema, SpoSchemaMode.CreateOrCheck);

        using var check = OpenConnection();
        check.EnsureSchema(model.Schema, SpoSchemaMode.CheckOnly);
    }

    [ConformanceFact]
    public void CheckOnlyNamesTheMissingTypeColumnDerivedColumnAndOwnTable()
    {
        // The database of the model before the first derived class existed: the root and the plain class only.
        using (var connection = OpenConnection())
            connection.EnsureSchema(Model<HierarchyRootOnlyModule>().Schema, SpoSchemaMode.CreateOrCheck);

        using var check = OpenConnection();
        var error = Assert.Throws<SpoSchemaMismatchException>(() => check.EnsureSchema(Model<HierarchySchemaModule>().Schema, SpoSchemaMode.CheckOnly));
        Assert.Contains(new SpoSchemaDifference(SpoSchemaMismatchKind.MissingColumn, "HdDocument", "spo_type"), error.Differences);
        Assert.Contains(new SpoSchemaDifference(SpoSchemaMismatchKind.MissingColumn, "HdDocument", "Total"), error.Differences);
        Assert.Contains(new SpoSchemaDifference(SpoSchemaMismatchKind.MissingTable, "HdCreditNote", null), error.Differences);
    }

    [ConformanceFact]
    public void TwoClassesThatMapOneColumnNameInAParentTableAreRefused()
    {
        var error = Assert.Throws<SpoModelException>(() => Model<HierarchyCollisionModule>());

        Assert.Equal(SpoModelException.DuplicateColumnName, error.Code);
        Assert.Contains("Total", error.Message, StringComparison.Ordinal);
    }

    // A derived class generated against another build of its parent: the recorded slot end or field numbers differ.
    private static EntityMetadata Stale(EntityMetadata derived, int parentSlotEnd, IEnumerable<int> parentFieldNumbers)
    {
        var old = derived.Hierarchy!;
        return new EntityMetadata(derived.Id, derived.ClrName, derived.Properties, derived.CreateInstance, derived.TableName, derived.BaseObject, derived.TablePrefix)
        {
            Associations = derived.Associations,
            Indexes = derived.Indexes,
            Rows = derived.Rows,
            Hierarchy = new HierarchyMetadata(old.RootId, old.ParentId, old.Mode, old.TableId, parentSlotEnd, parentFieldNumbers, old.TypeName),
        };
    }

    private sealed class StaleSlotEndModule : ISpoModule
    {
        public IEnumerable<EntityMetadata> Entities =>
            [HdDocument.SpoMetadata, Stale(HdInvoice.SpoMetadata, HdInvoice.SpoMetadata.Hierarchy!.ParentSlotEnd + 1, HdInvoice.SpoMetadata.Hierarchy!.ParentFieldNumbers)];
    }

    private sealed class StaleNumbersModule : ISpoModule
    {
        public IEnumerable<EntityMetadata> Entities =>
            [HdDocument.SpoMetadata, Stale(HdInvoice.SpoMetadata, HdInvoice.SpoMetadata.Hierarchy!.ParentSlotEnd, [.. HdInvoice.SpoMetadata.Hierarchy!.ParentFieldNumbers, 77])];
    }

    [ConformanceFact]
    public void ADerivedClassGeneratedAgainstAnotherParentBuildIsRefused()
    {
        foreach (var error in new[]
        {
            Assert.Throws<SpoModelException>(() => Model<StaleSlotEndModule>()),
            Assert.Throws<SpoModelException>(() => Model<StaleNumbersModule>()),
        })
        {
            Assert.Equal(SpoModelException.HierarchyParentChanged, error.Code);
            Assert.Contains("HdInvoice", error.Message, StringComparison.Ordinal);
            Assert.Contains("HdDocument", error.Message, StringComparison.Ordinal);
        }
    }

    private sealed class OrphanModule : ISpoModule
    {
        public IEnumerable<EntityMetadata> Entities => [HdInvoice.SpoMetadata];
    }

    [ConformanceFact]
    public void ADerivedClassWithoutItsParentIsRefused()
    {
        var error = Assert.Throws<SpoModelException>(() => Model<OrphanModule>());

        Assert.Equal(SpoModelException.HierarchyIncomplete, error.Code);
        Assert.Contains("HdInvoice", error.Message, StringComparison.Ordinal);
    }

    [ConformanceFact]
    public void ASubsetHoldsAWholeHierarchyOrNone()
    {
        var definition = new SpoModelBuilder().AddModule<HierarchyBaseModule>().AddModule<HierarchyDerivedModule>().Define();

        // The root without a derived class of the definition, and a derived class without its ancestors.
        var withoutDerived = Assert.Throws<SpoModelException>(() => definition.Subset<HierarchyBaseModule>());
        Assert.Equal(SpoModelException.HierarchyIncomplete, withoutDerived.Code);
        Assert.Contains("HdInvoice", withoutDerived.Message, StringComparison.Ordinal);
        var withoutRoot = Assert.Throws<SpoModelException>(() => definition.Subset<HierarchyDerivedModule>());
        Assert.Equal(SpoModelException.HierarchyIncomplete, withoutRoot.Code);

        Assert.NotNull(definition.Subset(typeof(HierarchyBaseModule), typeof(HierarchyDerivedModule)));
    }

    [ConformanceFact]
    public void AnObjectSpaceOpensOnAHierarchyWithOwnTables()
    {
        var model = new SpoModelBuilder().AddModule<HierarchySchemaModule>().UseSchemaMode(SpoSchemaMode.CreateOrCheck).Build(NewProvider());

        using var space = model.OpenObjectSpace(Db);

        Assert.Empty(space.Query<HdDocument>().ToList());
    }

    [ConformanceFact]
    public void AnOwnTableInTenantModeLeadsItsKeyAndItsParentReferenceWithTheTenant()
    {
        // Card P1.F2b.10: an own table carries the hidden tenant column, its key is (tenant, id) and it refers to its parent on both.
        var tables = new SpoModelBuilder().AddModule<HierarchySchemaModule>().UseTenantMode().Build(NewProvider()).Schema.Tables;

        var credit = tables.Single(t => t.Name == "HdCreditNote");
        Assert.Equal(["TenantId", "Id", "Reason", "Share"], credit.Columns.Select(c => c.Name));
        Assert.Equal(["TenantId", "Id"], credit.PrimaryKey);
        var parent = Assert.Single(credit.ForeignKeys);
        Assert.Equal("HdDocument", parent.ReferencedTable);
        Assert.Equal(["TenantId", "Id"], parent.Columns);
        Assert.Equal(["TenantId", "Id"], parent.ReferencedColumns);
    }

    private static EntityMetadata Owned(EntityMetadata entity, bool companyOwned) =>
        new(entity.Id, entity.ClrName, entity.Properties, entity.CreateInstance, entity.TableName, entity.BaseObject, entity.TablePrefix)
        {
            Associations = entity.Associations,
            Indexes = entity.Indexes,
            Rows = entity.Rows,
            Hierarchy = entity.Hierarchy,
            CompanyOwned = companyOwned,
        };

    private sealed class CompanyOwnedDerivedModule : ISpoModule
    {
        public IEnumerable<EntityMetadata> Entities => [HdDocument.SpoMetadata, Owned(HdCreditNote.SpoMetadata, companyOwned: true)];
    }

    [ConformanceFact]
    public void AClassWhoseCompanyOwnershipDiffersFromItsRootsIsRefused()
    {
        var error = Assert.Throws<SpoModelException>(() => new SpoModelBuilder().AddModule<CompanyOwnedDerivedModule>().UseCompanyMode().Build(NewProvider()));

        Assert.Equal(SpoModelException.HierarchyCompanyOwnedDiffers, error.Code);
        Assert.Contains("HdCreditNote", error.Message, StringComparison.Ordinal);
        Assert.Contains("HdDocument", error.Message, StringComparison.Ordinal);
    }

}
