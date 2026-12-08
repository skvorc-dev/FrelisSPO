using System.Globalization;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>The root of the save tests' hierarchy: a full object (audit times, soft delete, version) whose number is unique across every class of its table.</summary>
[SpoEntity("4a7b8c10-2d3e-4f50-8a61-b2c3d4e5f801"), SpoIndex(nameof(Number), Unique = true, Name = "ux_hs_document_number")]
public abstract partial class HsDocument : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(40)] public string Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); } = "";
}

/// <summary>A parent-table class with a required text: its column in the root table is nullable, so the save checks it.</summary>
[SpoEntity("4a7b8c10-2d3e-4f50-8a61-b2c3d4e5f802"), SpoMapInheritance(SpoInheritance.ParentTable)]
public sealed partial class HsInvoice : HsDocument
{
    [SpoField(2)] public int Total { get => field; set => SetPropertyValue(nameof(Total), ref field, value); }

    [SpoField(5), SpoMaxLength(40)] public string Customer { get => field; set => SetPropertyValue(nameof(Customer), ref field, value); } = "";
}

/// <summary>A second parent-table class of the root table: with the root and the invoice, three classes share it.</summary>
[SpoEntity("4a7b8c10-2d3e-4f50-8a61-b2c3d4e5f803"), SpoMapInheritance(SpoInheritance.ParentTable)]
public sealed partial class HsReceipt : HsDocument
{
    [SpoField(6)] public int Amount { get => field; set => SetPropertyValue(nameof(Amount), ref field, value); }
}

/// <summary>A class with its own table, joined to the root row by its id.</summary>
[SpoEntity("4a7b8c10-2d3e-4f50-8a61-b2c3d4e5f804"), SpoMapInheritance(SpoInheritance.OwnTable)]
public partial class HsCreditNote : HsDocument
{
    [SpoField(3), SpoMaxLength(40)] public string Reason { get => field; set => SetPropertyValue(nameof(Reason), ref field, value); } = "";
}

/// <summary>A parent-table class under the own-table class: its column joins the credit note's table, the nearest that has one.</summary>
[SpoEntity("4a7b8c10-2d3e-4f50-8a61-b2c3d4e5f805"), SpoMapInheritance(SpoInheritance.ParentTable)]
public sealed partial class HsPartialCredit : HsCreditNote
{
    [SpoField(4)] public int Share { get => field; set => SetPropertyValue(nameof(Share), ref field, value); }
}

/// <summary>A lite root (no version, no soft delete): its delete removes the rows at once.</summary>
[SpoEntity("4a7b8c10-2d3e-4f50-8a61-b2c3d4e5f806")]
public abstract partial class HsTask : SPOLiteObject<Guid>
{
    [SpoField(1), SpoMaxLength(40)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";
}

/// <summary>An own-table class of the lite root.</summary>
[SpoEntity("4a7b8c10-2d3e-4f50-8a61-b2c3d4e5f807"), SpoMapInheritance(SpoInheritance.OwnTable)]
public sealed partial class HsReview : HsTask
{
    [SpoField(2)] public int Score { get => field; set => SetPropertyValue(nameof(Score), ref field, value); }
}

public sealed class HierarchySaveModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
        [HsDocument.SpoMetadata, HsInvoice.SpoMetadata, HsReceipt.SpoMetadata, HsCreditNote.SpoMetadata, HsPartialCredit.SpoMetadata,
         HsTask.SpoMetadata, HsReview.SpoMetadata];
}

/// <summary>
/// The save of an object of a hierarchy across its tables (card P1.F2b.4, D-84): the root row first with the type Core writes, then the own
/// tables down the chain; an update writes the root row first (version, stamp) and then the own tables with a change; a hard delete goes
/// bottom-up with the root's version check last; a soft delete touches the root row only. The tests check the rows with SQL of their own.
/// </summary>
public abstract class HierarchySaveTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly RecordingTrace trace = new();

    private SpoModel Model() => new SpoModelBuilder().AddModule<HierarchySaveModule>().UseTrace(trace).Build(NewProvider());

    private const string Document = "HsDocument";
    private const string CreditNote = "HsCreditNote";
    private const string Task = "HsTask";
    private const string Review = "HsReview";

    private long Count(string table, Guid id) =>
        Convert.ToInt64(Db.Scalar($"SELECT count(*) FROM \"{table}\" WHERE \"Id\" = {Db.GuidLiteral(id)}"), CultureInfo.InvariantCulture);

    private object? Value(string table, string column, Guid id) =>
        Db.Scalar($"SELECT \"{column}\" FROM \"{table}\" WHERE \"Id\" = {Db.GuidLiteral(id)}");

    private long Number(string table, string column, Guid id) => Convert.ToInt64(Value(table, column, id), CultureInfo.InvariantCulture);

    private Guid TypeOf(Guid id) => Db.ToGuid(Value(Document, "spo_type", id)!);

    // The verb and the hierarchy table of each write statement since the last Clear, in order. The table is found by its name in the text,
    // which every provider quotes its own way; the statements' exact text is pinned by the golden files.
    private List<(string Verb, string Table)> Writes()
    {
        string[] tables = [CreditNote, Document, Review, Task];
        return [.. trace.Entries
            .Where(e => e.Id == SpoTraceEvent.CommandStart && e.Command is { Operation: SpoTraceOperation.Insert or SpoTraceOperation.Update or SpoTraceOperation.Delete })
            .Select(e => (Verb: e.Command!.Sql.TrimStart().Split(' ', 2)[0].ToUpperInvariant(),
                Table: tables.FirstOrDefault(t => e.Command.Sql.Contains(t, StringComparison.OrdinalIgnoreCase)) ?? "?"))];
    }

    [ConformanceFact]
    public void AnInsertWritesTheRootRowWithTheConcreteTypeAndThenEachOwnTable()
    {
        var model = Model();
        Guid document, credit, partial;
        using (var space = Open(model))
        {
            var invoice = space.CreateObject<HsInvoice>();
            (invoice.Number, invoice.Total, invoice.Customer) = ("I-1", 120, "Ada");
            var note = space.CreateObject<HsCreditNote>();
            (note.Number, note.Reason) = ("C-1", "damaged");
            var part = space.CreateObject<HsPartialCredit>();
            (part.Number, part.Reason, part.Share) = ("P-1", "late", 40);
            (document, credit, partial) = (invoice.Id, note.Id, part.Id);
            trace.Clear();
            space.CommitChanges();
        }

        // spo_type holds the concrete class's entity id on every level of the mixed chain.
        Assert.Equal(HsInvoice.SpoMetadata.Id.Value, TypeOf(document));
        Assert.Equal(HsCreditNote.SpoMetadata.Id.Value, TypeOf(credit));
        Assert.Equal(HsPartialCredit.SpoMetadata.Id.Value, TypeOf(partial));
        Assert.Equal(120L, Number(Document, "Total", document));
        Assert.Equal("Ada", Value(Document, "Customer", document));
        Assert.Equal(0L, Count(CreditNote, document));
        Assert.Equal("damaged", Value(CreditNote, "Reason", credit));
        Assert.Equal("late", Value(CreditNote, "Reason", partial));
        Assert.Equal(40L, Number(CreditNote, "Share", partial));
        // The partial credit's root row has no invoice values, and its version starts at 1.
        Assert.True(Value(Document, "Total", partial) is null or DBNull);
        Assert.Equal(1L, Number(Document, "Version", partial));

        var writes = Writes();
        Assert.Equal(5, writes.Count);
        Assert.All(writes, w => Assert.Equal("INSERT", w.Verb));
        // Each object's root row comes before its own table's row.
        Assert.True(writes.FindIndex(w => w.Table == CreditNote) > writes.FindIndex(w => w.Table == Document));
        Assert.Equal(3, writes.Count(w => w.Table == Document));
    }

    [ConformanceFact]
    public void AnUpdateOfAnOwnTableColumnWritesTheRootRowFirst()
    {
        var model = Model();
        using var space = Open(model);
        var part = space.CreateObject<HsPartialCredit>();
        (part.Number, part.Reason, part.Share) = ("P-2", "late", 10);
        space.CommitChanges();
        var modified = Value(Document, "ModifiedAt", part.Id);

        part.Share = 25;
        trace.Clear();
        space.CommitChanges();

        Assert.Equal([("UPDATE", Document), ("UPDATE", CreditNote)], Writes());
        Assert.Equal(2L, Number(Document, "Version", part.Id));
        Assert.Equal(2L, part.Version);
        Assert.NotEqual(modified, Value(Document, "ModifiedAt", part.Id));
        Assert.Equal(25L, Number(CreditNote, "Share", part.Id));
        Assert.Equal(HsPartialCredit.SpoMetadata.Id.Value, TypeOf(part.Id));
    }

    [ConformanceFact]
    public void AnUpdateOfARootColumnWritesOnlyTheRootRow()
    {
        var model = Model();
        using var space = Open(model);
        var note = space.CreateObject<HsCreditNote>();
        (note.Number, note.Reason) = ("C-2", "x");
        space.CommitChanges();

        note.Number = "C-2b";
        trace.Clear();
        space.CommitChanges();

        Assert.Equal([("UPDATE", Document)], Writes());
        Assert.Equal("C-2b", Value(Document, "Number", note.Id));
    }

    [ConformanceFact]
    public void AVersionConflictOnTheRootRowWritesNothing()
    {
        var model = Model();
        using var space = Open(model);
        var part = space.CreateObject<HsPartialCredit>();
        (part.Number, part.Reason, part.Share) = ("P-3", "late", 10);
        space.CommitChanges();
        Db.Execute($"UPDATE \"{Document}\" SET \"Version\" = 7 WHERE \"Id\" = {Db.GuidLiteral(part.Id)}");

        part.Share = 99;
        part.Reason = "changed";
        Assert.Throws<SpoConcurrencyException>(() => space.CommitChanges());

        Assert.Equal(10L, Number(CreditNote, "Share", part.Id));
        Assert.Equal("late", Value(CreditNote, "Reason", part.Id));
        Assert.Equal(7L, Number(Document, "Version", part.Id));
        // The object keeps its changes for another try.
        Assert.Equal(99, part.Share);
    }

    [ConformanceFact]
    public void ASoftDeleteWritesTheRootRowOnly()
    {
        var model = Model();
        using var space = Open(model);
        var note = space.CreateObject<HsCreditNote>();
        (note.Number, note.Reason) = ("C-3", "x");
        space.CommitChanges();

        space.Delete(note);
        trace.Clear();
        space.CommitChanges();

        Assert.Equal([("UPDATE", Document)], Writes());
        Assert.True(Db.ToBoolean(Value(Document, "IsDeleted", note.Id)!));
        Assert.Equal(1L, Count(CreditNote, note.Id));
    }

    [ConformanceFact]
    public void APurgeDeletesTheOwnTablesFirstAndTheRootRowLast()
    {
        var model = Model();
        using var space = Open(model);
        var part = space.CreateObject<HsPartialCredit>();
        (part.Number, part.Reason) = ("P-4", "x");
        space.CommitChanges();

        space.Delete(part);
        space.Purge(part);
        trace.Clear();
        var result = space.CommitChanges();

        Assert.Equal([("DELETE", CreditNote), ("DELETE", Document)], Writes());
        Assert.Equal(0L, Count(CreditNote, part.Id));
        Assert.Equal(0L, Count(Document, part.Id));
        Assert.Same(part, Assert.Single(result.Purged));
    }

    [ConformanceFact]
    public void AConflictInAHardDeleteRollsBackTheOwnTableDeletes()
    {
        var model = Model();
        using var space = Open(model);
        var note = space.CreateObject<HsCreditNote>();
        (note.Number, note.Reason) = ("C-5", "kept");
        space.CommitChanges();
        Db.Execute($"UPDATE \"{Document}\" SET \"Version\" = 9 WHERE \"Id\" = {Db.GuidLiteral(note.Id)}");

        space.Delete(note);
        space.Purge(note);
        Assert.Throws<SpoConcurrencyException>(() => space.CommitChanges());

        Assert.Equal(1L, Count(CreditNote, note.Id));
        Assert.Equal("kept", Value(CreditNote, "Reason", note.Id));
        Assert.Equal(1L, Count(Document, note.Id));
    }

    [ConformanceFact]
    public void ALiteHierarchyDeletesBottomUpWithoutAVersion()
    {
        var model = Model();
        using var space = Open(model);
        var review = space.CreateObject<HsReview>();
        (review.Title, review.Score) = ("check", 3);
        space.CommitChanges();
        Assert.Equal(HsReview.SpoMetadata.Id.Value, Db.ToGuid(Value(Task, "spo_type", review.Id)!));

        // Only the own table changed, and a lite root has no version or stamp: the own table's row alone is written.
        review.Score = 4;
        trace.Clear();
        space.CommitChanges();
        Assert.Equal([("UPDATE", Review)], Writes());
        Assert.Equal(4L, Number(Review, "Score", review.Id));

        space.Delete(review);
        trace.Clear();
        space.CommitChanges();
        Assert.Equal([("DELETE", Review), ("DELETE", Task)], Writes());
        Assert.Equal(0L, Count(Task, review.Id));
    }

    [ConformanceFact]
    public void ANullInARequiredDerivedPropertyIsTheTypedErrorAndWritesNothing()
    {
        var model = Model();
        using var space = Open(model);
        var invoice = space.CreateObject<HsInvoice>();
        invoice.Number = "I-9";
        invoice.Customer = null!; // the case under test: a non-nullable property holding null, which the column (nullable) would take

        trace.Clear();
        var error = Assert.Throws<SpoValueException>(() => space.CommitChanges());

        Assert.Equal(SpoValueException.RequiredValueNullCode, error.Code);
        Assert.Equal(Document, error.Table);
        Assert.Equal("Customer", error.Column);
        Assert.Contains(HsInvoice.SpoMetadata.ClrName, error.Message, StringComparison.Ordinal);
        Assert.Empty(Writes());
        Assert.Equal(0L, Count(Document, invoice.Id));
    }

    [ConformanceFact]
    public void ANullSetOnASavedObjectIsRefusedAsWell()
    {
        var model = Model();
        using var space = Open(model);
        var invoice = space.CreateObject<HsInvoice>();
        (invoice.Number, invoice.Customer) = ("I-10", "Ada");
        space.CommitChanges();

        invoice.Customer = null!; // the case under test
        var error = Assert.Throws<SpoValueException>(() => space.CommitChanges());

        Assert.Equal(SpoValueException.RequiredValueNullCode, error.Code);
        Assert.Equal("Ada", Value(Document, "Customer", invoice.Id));
    }

    [ConformanceFact]
    public void AUniqueViolationOnASharedTableNamesTheClassOfTheSavedObject()
    {
        var model = Model();
        using (var space = Open(model))
        {
            var invoice = space.CreateObject<HsInvoice>();
            (invoice.Number, invoice.Customer) = ("X-1", "Ada");
            space.CommitChanges();
        }

        using (var space = Open(model))
        {
            var receipt = space.CreateObject<HsReceipt>();
            receipt.Number = "X-1";
            var violation = Assert.Throws<SpoUniqueViolationException>(() => space.CommitChanges());
            Assert.Equal(HsReceipt.SpoMetadata.ClrName, violation.Entity);
            Assert.Equal("ux_hs_document_number", violation.Constraint);
        }

        using (var space = Open(model))
        {
            var note = space.CreateObject<HsCreditNote>();
            (note.Number, note.Reason) = ("X-1", "dup");
            var violation = Assert.Throws<SpoUniqueViolationException>(() => space.CommitChanges());
            Assert.Equal(HsCreditNote.SpoMetadata.ClrName, violation.Entity);
            Assert.Equal(0L, Convert.ToInt64(Db.Scalar($"SELECT count(*) FROM \"{CreditNote}\""), CultureInfo.InvariantCulture));
        }
    }

    [ConformanceFact]
    public void TheCommitResultListsEachDerivedObjectOnce()
    {
        var model = Model();
        using var space = Open(model);
        var part = space.CreateObject<HsPartialCredit>();
        (part.Number, part.Reason) = ("P-6", "x");
        var invoice = space.CreateObject<HsInvoice>();
        (invoice.Number, invoice.Customer) = ("I-6", "Ada");

        var inserted = space.CommitChanges();
        Assert.Equal(2, inserted.Inserted.Count);
        Assert.Contains(part, inserted.Inserted);
        Assert.Contains(invoice, inserted.Inserted);

        part.Share = 5;
        part.Number = "P-6b";
        var updated = space.CommitChanges();
        Assert.Same(part, Assert.Single(updated.Updated));
        Assert.Equal(1, updated.Count);
    }

    [ConformanceFact]
    public void ASavedObjectWithOwnTablesLoadsBackAsItsClass()
    {
        var model = Model();
        Guid id;
        using (var space = Open(model))
        {
            var part = space.CreateObject<HsPartialCredit>();
            (part.Number, part.Reason, part.Share) = ("P-9", "late", 40);
            id = part.Id;
            space.CommitChanges();
        }

        using var again = Open(model);
        var loaded = Assert.IsType<HsPartialCredit>(again.GetObjectByKey<HsDocument>(new Frelis.SPO.Abstractions.Entities.SpoKeyValue(id)));
        Assert.Equal(("P-9", "late", 40), (loaded.Number, loaded.Reason, loaded.Share));
    }
}
