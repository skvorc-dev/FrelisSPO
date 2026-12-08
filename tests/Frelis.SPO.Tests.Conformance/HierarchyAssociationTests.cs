using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("af1eb958-6a00-4dfc-836d-5463a24cf736")]
public partial class HaCustomer : SPOLiteObject<Guid>
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoAssociation("HaDocument-Customer")] public partial SpoCollection<HaDocument> Documents { get; }
}

[SpoEntity("1af56563-f0d9-4449-8a24-a3d5133408c7")]
public partial class HaFolder : SPOLiteObject<Guid>
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoAssociation("HaDocument-Folder"), SpoAggregated] public partial SpoCollection<HaDocument> Items { get; }
}

/// <summary>The root: its references and its collection are fields of every class below it.</summary>
[SpoEntity("49aff22c-9b0a-441a-bb71-da1df9ec5c53")]
public abstract partial class HaDocument : SPOLiteObject<Guid>
{
    [SpoField(1), SpoMaxLength(40)] public string Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); } = "";

    [SpoField(2), SpoAssociation("HaDocument-Customer")] public partial HaCustomer? Customer { get; set; }

    [SpoField(3), SpoAssociation("HaDocument-Folder")] public partial HaFolder? Folder { get; set; }

    [SpoAssociation("HaLine-Document")] public partial SpoCollection<HaLine> Lines { get; }

    [SpoAssociation("HaDocument-Tags")] public partial SpoCollection<HaTag> Tags { get; }
}

[SpoEntity("341c4954-b3a3-49ab-b5c0-1f9fec867b6f")]
public partial class HaTag : SPOLiteObject<Guid>
{
    [SpoField(1), SpoMaxLength(40)] public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = "";

    [SpoAssociation("HaDocument-Tags")] public partial SpoCollection<HaDocument> Documents { get; }
}

/// <summary>A parent-table class with a collection of a sibling class.</summary>
[SpoEntity("9fc21f17-ae4e-4a0b-ba7e-51a9d8e1ca69"), SpoMapInheritance(SpoInheritance.ParentTable)]
public partial class HaInvoice : HaDocument
{
    [SpoField(4)] public int Total { get => field; set => SetPropertyValue(nameof(Total), ref field, value); }

    [SpoAssociation("HaCreditNote-Original")] public partial SpoCollection<HaCreditNote> Credits { get; }
}

/// <summary>An own-table class whose own reference is typed to a derived class and stored in its own table.</summary>
[SpoEntity("3af75dba-bdf4-4f6b-85c0-0b7fe30edb53"), SpoMapInheritance(SpoInheritance.OwnTable)]
public partial class HaCreditNote : HaDocument
{
    [SpoField(5), SpoMaxLength(40)] public string Reason { get => GetPropertyValue(nameof(Reason), ref field); set => SetPropertyValue(nameof(Reason), ref field, value); } = "";

    [SpoField(6), SpoAssociation("HaCreditNote-Original")] public partial HaInvoice? Original { get; set; }
}

[SpoEntity("4fefc907-dabb-462a-b023-a0cb2a6fa961")]
public partial class HaLine : SPOLiteObject<Guid>
{
    [SpoField(1)] public int Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }

    [SpoField(2), SpoAssociation("HaLine-Document")] public partial HaDocument? Document { get; set; }
}

public sealed class HierarchyAssociationModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
        [HaCustomer.SpoMetadata, HaFolder.SpoMetadata, HaDocument.SpoMetadata, HaInvoice.SpoMetadata, HaCreditNote.SpoMetadata, HaLine.SpoMetadata, HaTag.SpoMetadata];
}

/// <summary>
/// Associations over a hierarchy (card P1.F2b.8, D-84): references and collections typed to a base class hold objects of every class
/// below it, a parent's associations are the derived classes' too, a reference typed to a derived class refuses a row of another class,
/// and cascades and the delete guard work by the hierarchy's one key space.
/// </summary>
public abstract class HierarchyAssociationTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly List<SpoQuery> _statements = [];

    private SpoModel Model() =>
        new SpoModelBuilder().AddModule<HierarchyAssociationModule>().Build(CommitFaultProvider.Wrap(NewProvider(), onQuery: _statements.Add));

    private sealed record Seed(Guid Customer, Guid Folder, Guid Invoice, Guid Credit);

    // A customer and a folder with invoice I-1 and credit note C-1 (of I-1); line 1 on the invoice, line 2 on the credit note.
    private Seed Write(SpoModel model)
    {
        using var space = Open(model);
        var customer = space.CreateObject<HaCustomer>();
        customer.Name = "Ann";
        var folder = space.CreateObject<HaFolder>();
        folder.Name = "2026";
        var invoice = space.CreateObject<HaInvoice>();
        (invoice.Number, invoice.Total, invoice.Customer, invoice.Folder) = ("I-1", 100, customer, folder);
        var credit = space.CreateObject<HaCreditNote>();
        (credit.Number, credit.Reason, credit.Original, credit.Customer, credit.Folder) = ("C-1", "damaged", invoice, customer, folder);
        var first = space.CreateObject<HaLine>();
        (first.Number, first.Document) = (1, invoice);
        var second = space.CreateObject<HaLine>();
        (second.Number, second.Document) = (2, credit);
        space.CommitChanges();
        _statements.Clear();
        return new(customer.Id, folder.Id, invoice.Id, credit.Id);
    }

    [ConformanceFact]
    public void ABaseTypedReferenceLoadsTheDerivedInstancesLazily()
    {
        var model = Model();
        var seed = Write(model);
        using var space = Open(model);
        var lines = space.Query<HaLine>().OrderBy(l => l.Number).ToList();
        _statements.Clear();

        var invoice = Assert.IsType<HaInvoice>(lines[0].Document);
        var credit = Assert.IsType<HaCreditNote>(lines[1].Document);

        // The first read loads its own object, the second the rest of the group (step F5c): one keyed statement each, over the root.
        Assert.Equal(["HaDocument", "HaDocument"], _statements.Select(q => q.Table.Name));
        Assert.Equal(seed.Invoice, invoice.Id);
        Assert.Equal(100, invoice.Total);
        Assert.Equal("damaged", credit.Reason);
    }

    [ConformanceFact]
    public void IncludeAndLoadOfABaseTypedReferenceReturnTheDerivedInstances()
    {
        var model = Model();
        Write(model);
        using (var space = Open(model))
        {
            _statements.Clear();
            var lines = space.Query<HaLine>().OrderBy(l => l.Number).Include(l => l.Document).ToList();
            Assert.Equal(["HaLine", "HaDocument"], _statements.Select(q => q.Table.Name));
            Assert.IsType<HaInvoice>(lines[0].Document);
            Assert.IsType<HaCreditNote>(lines[1].Document);
            Assert.Equal(2, _statements.Count); // reading the navigations ran nothing
        }
        using (var space = Open(model))
        {
            var lines = space.Query<HaLine>().OrderBy(l => l.Number).ToList();
            _statements.Clear();
            space.Load(lines, l => l.Document);
            Assert.Single(_statements);
            Assert.Equal(["HaInvoice", "HaCreditNote"], lines.Select(l => l.Document!.GetType().Name));
        }
    }

    [ConformanceFact]
    public void ABaseTypedCollectionLoadsEveryClassInOneStatement()
    {
        var model = Model();
        var seed = Write(model);
        using var space = Open(model);
        var customer = space.GetObjectByKey<HaCustomer>(seed.Customer)!;
        var folder = space.GetObjectByKey<HaFolder>(seed.Folder)!;
        _statements.Clear();

        Assert.Equal(["C-1:HaCreditNote", "I-1:HaInvoice"], customer.Documents.Select(d => d.Number + ":" + d.GetType().Name).Order());
        Assert.Single(_statements);
        Assert.Equal(2, folder.Items.Count);
        Assert.Equal(2, _statements.Count);
        // A collection typed to a derived class reads that class's rows.
        var invoice = Assert.IsType<HaInvoice>(folder.Items.Single(d => d.Number == "I-1"));
        Assert.Equal(seed.Credit, Assert.Single(invoice.Credits).Id);
    }

    [ConformanceFact]
    public void AParentsReferenceIsAFieldOfTheDerivedClass()
    {
        var model = Model();
        var seed = Write(model);
        using (var space = Open(model))
        {
            var credit = space.GetObjectByKey<HaCreditNote>(seed.Credit)!;
            Assert.Equal(seed.Customer, credit.Customer!.Id);
            var other = space.CreateObject<HaCustomer>();
            other.Name = "Bob";
            credit.Customer = other;
            space.CommitChanges();
        }
        using (var space = Open(model))
        {
            var bob = space.Query<HaCustomer>().Single(c => c.Name == "Bob");
            var credits = space.Query<HaCreditNote>().Where(c => c.Customer!.Id == bob.Id).Include(c => c.Customer).ToList();
            Assert.Equal("Bob", Assert.Single(credits).Customer!.Name);
            Assert.Equal(["I-1"], space.GetObjectByKey<HaCustomer>(seed.Customer)!.Documents.Select(d => d.Number));
        }
    }

    [ConformanceFact]
    public void ANewObjectOfADerivedClassJoinsACollectionOfItsBaseClass()
    {
        var model = Model();
        var seed = Write(model);
        using var space = Open(model);
        var customer = space.GetObjectByKey<HaCustomer>(seed.Customer)!;
        // Not loaded yet: the load asks the unsaved reference changes.
        var credit = space.CreateObject<HaCreditNote>();
        (credit.Number, credit.Reason, credit.Customer) = ("C-2", "late", customer);
        Assert.Equal(["C-1", "C-2", "I-1"], customer.Documents.Select(d => d.Number).Order());
        // Loaded: the reference setter adds it.
        var invoice = space.CreateObject<HaInvoice>();
        (invoice.Number, invoice.Customer) = ("I-2", customer);
        Assert.Contains(invoice, customer.Documents);
        space.CommitChanges();
    }

    [ConformanceFact]
    public void ADerivedTypedReferenceToARowOfAnotherClassIsTheTypedError()
    {
        var model = Model();
        var seed = Write(model);
        Guid other;
        using (var space = Open(model))
        {
            var credit = space.CreateObject<HaCreditNote>();
            (credit.Number, credit.Reason) = ("C-2", "other");
            space.CommitChanges();
            other = credit.Id;
        }
        // The foreign key points at the root table, so the database accepts the key of a credit note where an invoice belongs.
        Db.Execute($"UPDATE \"HaCreditNote\" SET \"Original\" = {Db.GuidLiteral(other)} WHERE \"Id\" = {Db.GuidLiteral(seed.Credit)}");

        using (var space = Open(model))
        {
            var credit = space.GetObjectByKey<HaCreditNote>(seed.Credit)!;
            var error = Assert.Throws<SpoObjectSpaceException>(() => credit.Original);
            Assert.Equal(SpoObjectSpaceException.ReferenceTypeMismatch, error.Code);
            Assert.Equal(other, error.Key!.ValueAt(0));
            Assert.Contains("HaInvoice", error.Message, StringComparison.Ordinal);
            Assert.Contains("HaCreditNote", error.Message, StringComparison.Ordinal);
        }
        using (var space = Open(model))
        {
            var error = Assert.Throws<SpoObjectSpaceException>(() => space.Query<HaCreditNote>().Include(c => c.Original).ToList());
            Assert.Equal(SpoObjectSpaceException.ReferenceTypeMismatch, error.Code);
        }
    }

    [ConformanceFact]
    public void DeletingAnOwnerCascadesToItsChildrenOfEveryClass()
    {
        var model = Model();
        var seed = Write(model);
        using (var space = Open(model))
        {
            foreach (var line in space.Query<HaLine>().ToList())
                space.Delete(line);
            space.CommitChanges();
        }
        using (var space = Open(model))
        {
            space.Delete(space.GetObjectByKey<HaFolder>(seed.Folder)!);
            space.CommitChanges();
        }
        using (var space = Open(model))
        {
            Assert.Empty(space.Query<HaDocument>().ToList());
            Assert.Null(space.GetObjectByKey<HaFolder>(seed.Folder));
        }
    }

    [ConformanceFact]
    public void TheDeleteGuardFindsAReferrerStoredInAnOwnTable()
    {
        var model = Model();
        var seed = Write(model);
        // The credit note is not loaded: the statement in front of the DELETE finds it.
        using (var space = Open(model))
        {
            var invoice = space.GetObjectByKey<HaInvoice>(seed.Invoice)!;
            foreach (var line in invoice.Lines.ToList())
                space.Delete(line);
            space.Delete(invoice);
            var error = Assert.Throws<SpoReferencedObjectException>(space.CommitChanges);
            Assert.Contains(error.Referrers, c => c.Entity.EndsWith("HaCreditNote", StringComparison.Ordinal));
        }
        // The credit note is loaded: the check in memory finds it.
        using (var space = Open(model))
        {
            var credit = space.GetObjectByKey<HaCreditNote>(seed.Credit)!;
            var invoice = credit.Original!;
            foreach (var line in invoice.Lines.ToList())
                space.Delete(line);
            space.Delete(invoice);
            Assert.Throws<SpoReferencedObjectException>(space.CommitChanges);
        }
    }

    [ConformanceFact]
    public void TheDeleteGuardFindsAReferrerThroughAParentsReference()
    {
        var model = Model();
        var seed = Write(model);
        using (var space = Open(model))
        {
            space.Delete(space.GetObjectByKey<HaCustomer>(seed.Customer)!);
            var error = Assert.Throws<SpoReferencedObjectException>(space.CommitChanges);
            Assert.Single(error.Referrers);
        }
        using (var space = Open(model))
        {
            var customer = space.GetObjectByKey<HaCustomer>(seed.Customer)!;
            _ = customer.Documents.Count; // loads the derived objects that refer to it
            space.Delete(customer);
            Assert.Throws<SpoReferencedObjectException>(space.CommitChanges);
        }
    }

    [ConformanceFact]
    public void AManyToManyAssociationOfTheRootLinksObjectsOfEveryClass()
    {
        var model = Model();
        var seed = Write(model);
        Guid tagId;
        using (var space = Open(model))
        {
            var tag = space.CreateObject<HaTag>();
            tag.Label = "urgent";
            space.GetObjectByKey<HaInvoice>(seed.Invoice)!.Tags.Add(tag);
            space.GetObjectByKey<HaCreditNote>(seed.Credit)!.Tags.Add(tag);
            space.CommitChanges();
            tagId = tag.Id;
        }
        using (var space = Open(model))
        {
            Assert.Equal("urgent", Assert.Single(space.GetObjectByKey<HaInvoice>(seed.Invoice)!.Tags).Label);
            var tag = space.GetObjectByKey<HaTag>(tagId)!;
            Assert.Equal(["HaCreditNote", "HaInvoice"], tag.Documents.Select(d => d.GetType().Name).Order());
            Assert.Equal("urgent", Assert.Single(space.GetObjectByKey<HaCreditNote>(seed.Credit)!.Tags).Label);
            // The credit note's row goes, and its link row with it.
            var credit = space.GetObjectByKey<HaCreditNote>(seed.Credit)!;
            foreach (var line in credit.Lines.ToList())
                space.Delete(line);
            space.Delete(credit);
            space.CommitChanges();
        }
        using (var space = Open(model))
            Assert.Equal(["I-1"], space.GetObjectByKey<HaTag>(tagId)!.Documents.Select(d => d.Number));
    }
}
