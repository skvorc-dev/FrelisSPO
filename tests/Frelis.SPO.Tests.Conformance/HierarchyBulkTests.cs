using System.Globalization;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// <c>ExecuteUpdate</c> and <c>ExecuteDelete</c> on a class of a hierarchy (card P1.F2b.10, D-84, D-137): the statement keeps to the rows of
/// the class and its descendants by their type, writes each table that holds a changed field (the root's with the version and the stamps),
/// deletes the own tables' rows before the root's, and refuses with SPO1190 a shape whose statements would select different rows.
/// </summary>
public abstract class HierarchyBulkTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly Guid TenantA = new("0b1c2d3e-0000-4000-8000-00000000000a");
    private static readonly Guid TenantB = new("0b1c2d3e-0000-4000-8000-00000000000b");

    private readonly RecordingTrace trace = new();

    private SpoModel Parent(bool tenants = false)
    {
        var builder = new SpoModelBuilder().AddModule<HierarchyLoadModule>().UseTrace(trace);
        return (tenants ? builder.UseTenantMode() : builder).Build(NewProvider());
    }

    private SpoModel Own() => new SpoModelBuilder().AddModule<HierarchySaveModule>().UseTrace(trace).Build(NewProvider());

    private object? Value(string table, string column, Guid id) => Db.Scalar($"SELECT \"{column}\" FROM \"{table}\" WHERE \"Id\" = {Db.GuidLiteral(id)}");

    private long Number(string table, string column, Guid id) => Convert.ToInt64(Value(table, column, id), CultureInfo.InvariantCulture);

    private long Count(string table, Guid id) =>
        Convert.ToInt64(Db.Scalar($"SELECT count(*) FROM \"{table}\" WHERE \"Id\" = {Db.GuidLiteral(id)}"), CultureInfo.InvariantCulture);

    private static bool Deleted(object? stored) => Convert.ToInt64(stored, CultureInfo.InvariantCulture) != 0;

    // The verb and the table of each write statement since the last Clear, in order; the exact text is pinned by the golden files.
    private List<(string Verb, string Table)> Writes(params string[] tables) =>
        [.. trace.Entries
            .Where(e => e.Id == SpoTraceEvent.CommandStart && e.Command is { Operation: SpoTraceOperation.Update or SpoTraceOperation.Delete })
            .Select(e => (Verb: e.Command!.Sql.TrimStart().Split(' ', 2)[0].ToUpperInvariant(),
                Table: tables.FirstOrDefault(t => e.Command.Sql.TrimStart().Split(' ', 4)[e.Command.Sql.TrimStart().StartsWith("DELETE", StringComparison.OrdinalIgnoreCase) ? 2 : 1]
                    .Contains(t, StringComparison.OrdinalIgnoreCase)) ?? "?"))];

    private sealed record ParentSeed(Guid Invoice, Guid Correction, Guid Receipt);

    private ParentSeed WriteParent(SpoModel model, Guid? tenant = null, string prefix = "")
    {
        using var space = tenant is { } t ? Db.OpenObjectSpace(model, SpoExecutionContext.Create(b => b.TenantId = t)) : Open(model);
        var invoice = space.CreateObject<HlInvoice>();
        (invoice.Number, invoice.Total, invoice.Customer) = (prefix + "I-1", 120, "Ada");
        var correction = space.CreateObject<HlCorrection>();
        (correction.Number, correction.Total, correction.Customer, correction.Delta) = (prefix + "K-1", 100, "Bob", -20);
        var receipt = space.CreateObject<HlReceipt>();
        (receipt.Number, receipt.Amount) = (prefix + "R-1", 50);
        space.CommitChanges();
        return new(invoice.Id, correction.Id, receipt.Id);
    }

    private sealed record OwnSeed(Guid Invoice, Guid Credit, Guid Partial, Guid Task, Guid Review);

    private OwnSeed WriteOwn(SpoModel model)
    {
        using var space = Open(model);
        var invoice = space.CreateObject<HsInvoice>();
        (invoice.Number, invoice.Total, invoice.Customer) = ("I-1", 120, "Ada");
        var credit = space.CreateObject<HsCreditNote>();
        (credit.Number, credit.Reason) = ("C-1", "damaged");
        var partial = space.CreateObject<HsPartialCredit>();
        (partial.Number, partial.Reason, partial.Share) = ("P-1", "late", 40);
        var task = space.CreateObject<HsReview>();
        (task.Title, task.Score) = ("other", 1);
        var review = space.CreateObject<HsReview>();
        (review.Title, review.Score) = ("check", 3);
        space.CommitChanges();
        return new(invoice.Id, credit.Id, partial.Id, task.Id, review.Id);
    }

    [ConformanceFact]
    public void AnUpdateOfAParentTableClassChangesOnlyTheRowsOfItsTypes()
    {
        var model = Parent();
        var seed = WriteParent(model);
        using var space = Open(model);
        trace.Clear();

        Assert.Equal(2, space.Query<HlInvoice>().ExecuteUpdate(s => s.Set(x => x.Total, x => x.Total + 1)));
        Assert.Equal(1, space.Query<HlCorrection>().Where(x => x.Delta < 0).ExecuteUpdate(s => s.Set(x => x.Customer, "Cy")));

        Assert.Equal([("UPDATE", "HlDocument"), ("UPDATE", "HlDocument")], Writes("HlDocument"));
        Assert.Equal((121L, 101L), (Number("HlDocument", "Total", seed.Invoice), Number("HlDocument", "Total", seed.Correction)));
        Assert.Equal(("Ada", "Cy"), ((string)Value("HlDocument", "Customer", seed.Invoice)!, (string)Value("HlDocument", "Customer", seed.Correction)!));
        Assert.Equal((2L, 3L, 1L), (Number("HlDocument", "Version", seed.Invoice), Number("HlDocument", "Version", seed.Correction), Number("HlDocument", "Version", seed.Receipt)));
    }

    [ConformanceFact]
    public void ADeleteOfAParentTableClassMarksItsRowsAndAPurgeRemovesOnlyThose()
    {
        var model = Parent();
        var seed = WriteParent(model);
        using var space = Open(model);

        Assert.Equal(1, space.Query<HlInvoice>().Where(x => x.Customer == "Bob").ExecuteDelete());
        Assert.True(Deleted(Value("HlDocument", "IsDeleted", seed.Correction)));
        Assert.False(Deleted(Value("HlDocument", "IsDeleted", seed.Invoice)));
        Assert.Equal(1, space.Query<HlReceipt>().ExecuteDelete());

        // Only the correction is an invoice among the marked rows: the receipt stays marked.
        Assert.Equal(1, space.Query<HlInvoice>().OnlyDeleted().ExecuteDelete(purge: true));
        Assert.Equal((1L, 0L, 1L), (Count("HlDocument", seed.Invoice), Count("HlDocument", seed.Correction), Count("HlDocument", seed.Receipt)));
        Assert.Equal(1, space.Query<HlDocument>().OnlyDeleted().ExecuteDelete(purge: true));
        Assert.Equal(0L, Count("HlDocument", seed.Receipt));
    }

    [ConformanceFact]
    public void ABulkStatementOnAHierarchyKeepsToTheTenant()
    {
        var model = Parent(tenants: true);
        var a = WriteParent(model, TenantA, "a");
        var b = WriteParent(model, TenantB, "b");
        using var space = Db.OpenObjectSpace(model, SpoExecutionContext.Create(c => c.TenantId = TenantA));

        Assert.Equal(2, space.Query<HlInvoice>().ExecuteUpdate(s => s.Set(x => x.Customer, "A")));
        Assert.Equal(1, space.Query<HlReceipt>().ExecuteDelete());

        Assert.Equal(("A", "Ada"), ((string)Value("HlDocument", "Customer", a.Invoice)!, (string)Value("HlDocument", "Customer", b.Invoice)!));
        Assert.True(Deleted(Value("HlDocument", "IsDeleted", a.Receipt)));
        Assert.False(Deleted(Value("HlDocument", "IsDeleted", b.Receipt)));
    }

    [ConformanceFact]
    public void AnUpdateAcrossOwnTablesWritesEachTableForTheSameRows()
    {
        var model = Own();
        var seed = WriteOwn(model);
        using var space = Open(model);
        trace.Clear();

        // Reason and Share are in the credit note's table, Number in the root's: the root row also gets its version and stamp.
        Assert.Equal(1, space.Query<HsPartialCredit>().Where(x => x.Reason == "late").ExecuteUpdate(s => s.Set(x => x.Share, 41).Set(x => x.Number, "P-2")));

        Assert.Equal([("UPDATE", "HsCreditNote"), ("UPDATE", "HsDocument")], Writes("HsCreditNote", "HsDocument"));
        Assert.Equal((41L, "P-2", 2L), (Number("HsCreditNote", "Share", seed.Partial), (string)Value("HsDocument", "Number", seed.Partial)!,
            Number("HsDocument", "Version", seed.Partial)));
        Assert.Equal(("C-1", 1L), ((string)Value("HsDocument", "Number", seed.Credit)!, Number("HsDocument", "Version", seed.Credit)));
        Assert.Equal(1L, Number("HsDocument", "Version", seed.Invoice));
    }

    [ConformanceFact]
    public void AnUpdateOfTheFieldItFiltersOnWritesThatTableLast()
    {
        var model = Own();
        var seed = WriteOwn(model);
        using var space = Open(model);
        trace.Clear();

        Assert.Equal(1, space.Query<HsCreditNote>().Where(x => x.Reason == "damaged").ExecuteUpdate(s => s.Set(x => x.Reason, "fixed")));

        // The root row (version, stamp) is selected while the reason is still the old one.
        Assert.Equal([("UPDATE", "HsDocument"), ("UPDATE", "HsCreditNote")], Writes("HsCreditNote", "HsDocument"));
        Assert.Equal(("fixed", 2L), ((string)Value("HsCreditNote", "Reason", seed.Credit)!, Number("HsDocument", "Version", seed.Credit)));
        Assert.Equal(("late", 1L), ((string)Value("HsCreditNote", "Reason", seed.Partial)!, Number("HsDocument", "Version", seed.Partial)));
    }

    [ConformanceFact]
    public void AHardDeleteRemovesTheOwnTableRowsBeforeTheRootRows()
    {
        var model = Own();
        var seed = WriteOwn(model);
        using var space = Open(model);
        trace.Clear();

        Assert.Equal(1, space.Query<HsReview>().Where(x => x.Title == "check").ExecuteDelete());
        Assert.Equal([("DELETE", "HsReview"), ("DELETE", "HsTask")], Writes("HsReview", "HsTask"));
        Assert.Equal((0L, 0L), (Count("HsReview", seed.Review), Count("HsTask", seed.Review)));
        Assert.Equal((1L, 1L), (Count("HsReview", seed.Task), Count("HsTask", seed.Task)));
    }

    [ConformanceFact]
    public void APurgeOfTheRootRemovesTheDescendantsOwnTableRowsFirst()
    {
        var model = Own();
        var seed = WriteOwn(model);
        using var space = Open(model);

        Assert.Equal(2, space.Query<HsCreditNote>().ExecuteDelete());
        Assert.Equal(1L, Count("HsCreditNote", seed.Credit)); // a soft delete leaves the own table's row
        trace.Clear();
        Assert.Equal(2, space.Query<HsDocument>().OnlyDeleted().ExecuteDelete(purge: true));

        Assert.Equal([("DELETE", "HsCreditNote"), ("DELETE", "HsDocument")], Writes("HsCreditNote", "HsDocument"));
        Assert.Equal((0L, 0L, 0L, 0L), (Count("HsCreditNote", seed.Credit), Count("HsDocument", seed.Credit), Count("HsCreditNote", seed.Partial), Count("HsDocument", seed.Partial)));
        Assert.Equal(1L, Count("HsDocument", seed.Invoice));
    }

    [ConformanceFact]
    public void StatementsThatWouldSelectOtherRowsOnALaterTableAreRefused()
    {
        var model = Own();
        var seed = WriteOwn(model);
        using var space = Open(model);
        trace.Clear();

        // A SET that reads another table's field; changes to filtered fields in two tables; a hard delete filtered on an own table's field.
        var across = Assert.Throws<SpoObjectSpaceException>(() => space.Query<HsCreditNote>().ExecuteUpdate(s => s.Set(x => x.Number, x => x.Reason)));
        Assert.Equal(SpoObjectSpaceException.BulkOnHierarchy, across.Code);
        Assert.Contains("HsCreditNote", across.Message, StringComparison.Ordinal);
        Assert.Equal(SpoObjectSpaceException.BulkOnHierarchy, Assert.Throws<SpoObjectSpaceException>(() => space.Query<HsCreditNote>()
            .Where(x => x.Number == "C-1" && x.Reason == "damaged").ExecuteUpdate(s => s.Set(x => x.Number, "C-2").Set(x => x.Reason, "x"))).Code);
        Assert.Equal(SpoObjectSpaceException.BulkOnHierarchy, Assert.Throws<SpoObjectSpaceException>(() => space.Query<HsReview>()
            .Where(x => x.Score > 1).ExecuteDelete()).Code);

        Assert.Empty(Writes("HsCreditNote", "HsDocument", "HsReview", "HsTask"));
        Assert.Equal((1L, "damaged"), (Count("HsReview", seed.Review), (string)Value("HsCreditNote", "Reason", seed.Credit)!));
    }

    [ConformanceFact]
    public void AHardDeleteRemovesTheLinkRowsOfAnAncestorsAssociation()
    {
        var model = new SpoModelBuilder().AddModule<HierarchyAssociationModule>().Build(NewProvider());
        Guid invoice, credit, tag;
        using (var space = Open(model))
        {
            var first = space.CreateObject<HaInvoice>();
            (first.Number, first.Total) = ("I-1", 100);
            var second = space.CreateObject<HaCreditNote>();
            (second.Number, second.Reason) = ("C-1", "damaged");
            var label = space.CreateObject<HaTag>();
            label.Label = "both";
            label.Documents.Add(first);
            label.Documents.Add(second);
            space.CommitChanges();
            (invoice, credit, tag) = (first.Id, second.Id, label.Id);
        }
        using (var space = Open(model))
        {
            // The association is the root's; the delete of credit notes removes their link rows first.
            Assert.Equal(1, space.Query<HaInvoice>().ExecuteUpdate(s => s.Set(x => x.Total, 7)));
            Assert.Equal(1, space.Query<HaCreditNote>().Where(c => c.Number == "C-1").ExecuteDelete());
        }
        using (var space = Open(model))
        {
            Assert.Equal(7, space.GetObjectByKey<HaInvoice>(invoice)!.Total);
            Assert.Null(space.GetObjectByKey<HaDocument>(credit));
            Assert.Equal(["I-1"], space.GetObjectByKey<HaTag>(tag)!.Documents.Select(d => d.Number));
        }
    }
}
