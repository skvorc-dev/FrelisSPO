using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>The root of a hierarchy with parent-table classes and one own-table class; lines refer to it.</summary>
[SpoEntity("7d3e9a10-5b2c-4e61-9f7a-1c2d3e4f5a01")]
public abstract partial class HfDocument : SPOLiteObject<Guid>
{
    [SpoField(1), SpoMaxLength(40)] public string Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); } = "";

    [SpoAssociation("HfLine-Document")] public partial SpoCollection<HfLine> Lines { get; }
}

[SpoEntity("7d3e9a10-5b2c-4e61-9f7a-1c2d3e4f5a02"), SpoMapInheritance(SpoInheritance.ParentTable)]
public partial class HfInvoice : HfDocument
{
    [SpoField(2)] public int Total { get => field; set => SetPropertyValue(nameof(Total), ref field, value); }
}

[SpoEntity("7d3e9a10-5b2c-4e61-9f7a-1c2d3e4f5a03"), SpoMapInheritance(SpoInheritance.ParentTable)]
public sealed partial class HfCorrection : HfInvoice
{
    [SpoField(3)] public int Delta { get => field; set => SetPropertyValue(nameof(Delta), ref field, value); }
}

/// <summary>A parent-table class with a named global filter of its own.</summary>
[SpoEntity("7d3e9a10-5b2c-4e61-9f7a-1c2d3e4f5a04"), SpoMapInheritance(SpoInheritance.ParentTable)]
public sealed partial class HfReceipt : HfDocument
{
    [SpoField(4)] public int Amount { get => GetPropertyValue(nameof(Amount), ref field); set => SetPropertyValue(nameof(Amount), ref field, value); }

    [SpoGlobalFilter("positive", CanIgnore = true)]
    public static SpoFilter Positive { get; } = SpoFilter.FromLambda<HfReceipt>(x => x.Amount > 0);
}

[SpoEntity("7d3e9a10-5b2c-4e61-9f7a-1c2d3e4f5a05"), SpoMapInheritance(SpoInheritance.OwnTable)]
public sealed partial class HfCredit : HfDocument
{
    [SpoField(5), SpoMaxLength(40)] public string Reason { get => field; set => SetPropertyValue(nameof(Reason), ref field, value); } = "";
}

[SpoEntity("7d3e9a10-5b2c-4e61-9f7a-1c2d3e4f5a06")]
public partial class HfLine : SPOLiteObject<Guid>
{
    [SpoField(1)] public int Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }

    [SpoField(2), SpoAssociation("HfLine-Document")] public partial HfDocument? Document { get; set; }
}

public sealed class HierarchyFilterModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
        [HfDocument.SpoMetadata, HfInvoice.SpoMetadata, HfCorrection.SpoMetadata, HfReceipt.SpoMetadata, HfCredit.SpoMetadata, HfLine.SpoMetadata];
}

/// <summary>The root of a soft-deleting hierarchy; the deleted-row probe reads it.</summary>
[SpoEntity("7d3e9a10-5b2c-4e61-9f7a-1c2d3e4f5b01")]
public abstract partial class HxDocument : SPOObject<Guid>
{
    [SpoField(1), SpoMaxLength(40)] public string Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); } = "";
}

[SpoEntity("7d3e9a10-5b2c-4e61-9f7a-1c2d3e4f5b02"), SpoMapInheritance(SpoInheritance.ParentTable)]
public sealed partial class HxInvoice : HxDocument
{
    [SpoField(2)] public int Total { get => field; set => SetPropertyValue(nameof(Total), ref field, value); }
}

public sealed class HierarchyDeletedProbeModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [HxDocument.SpoMetadata, HxInvoice.SpoMetadata];
}

/// <summary>
/// Query filters over a hierarchy (card P1.F2b.10, D-88, D-128): the filters of a class and of every class above it restrict its rows,
/// and the filter of a derived class restricts only that class's rows, in every read path (queries tracked and read-only, counts,
/// aggregates, reads by key, references loaded lazily or included) and in bulk statements and the write gate. Before the fix, a class
/// whose rows live in its root's table got its root's filters only: its own were not applied (fail open).
/// </summary>
public abstract class HierarchyFilterTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    /// <summary>Numbers starting with "X" are hidden for every document; invoices from 1000 up and "secret" credits are hidden too.</summary>
    public sealed class Rules(params SpoOperation[] operations) : ISpoQueryFilter
    {
        private readonly SpoOperation[] _operations = operations.Length == 0 ? [SpoOperation.Read, SpoOperation.Update, SpoOperation.Delete] : operations;

        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) =>
            !_operations.Contains(operation) ? null : type.ClrName switch
            {
                var n when n == HfDocument.SpoMetadata.ClrName => SpoFilter.FromLambda<HfDocument>(x => !x.Number.StartsWith("X")),
                var n when n == HfInvoice.SpoMetadata.ClrName => SpoFilter.FromLambda<HfInvoice>(x => x.Total < 1000),
                var n when n == HfCredit.SpoMetadata.ClrName => SpoFilter.FromLambda<HfCredit>(x => x.Reason != "secret"),
                _ => null,
            };
    }

    /// <summary>Denies the read of every field named "Amount", a field of the receipts only.</summary>
    private sealed class NoAmountRead : ISpoFieldAccess
    {
        public SpoFieldGrant Grant(EntityMetadata type, PropertyMetadata field, SpoOperation operation, ISpoExecutionContext context) =>
            operation == SpoOperation.Read && field.ClrName == nameof(HfReceipt.Amount) ? SpoFieldGrant.Denied : SpoFieldGrant.Granted;
    }

    private SpoModel Plain() => new SpoModelBuilder().AddModule<HierarchyFilterModule>().Build(NewProvider());

    private SpoModel Filtered(params SpoOperation[] operations) =>
        new SpoModelBuilder().AddModule<HierarchyFilterModule>().UseQueryFilter(new Rules(operations)).Build(NewProvider());

    private sealed record Seed(Guid Invoice, Guid BigInvoice, Guid Correction, Guid BigCorrection, Guid HiddenCorrection, Guid Receipt,
        Guid ZeroReceipt, Guid Credit, Guid SecretCredit, Guid BigLine, Guid Line, Guid SecretLine);

    // Visible to the filters: I-1, K-1, R-1, C-1. Hidden: I-BIG and K-BIG (the invoice rule), X-K and X-R (the document rule), R-0 (the
    // receipt's global filter), C-S (the credit rule). Lines 1, 2 and 3 refer to I-BIG, I-1 and C-S. Written through a model without filters.
    private Seed Write()
    {
        using var space = Open(Plain());
        T Make<T>(string number, Action<T>? set = null) where T : HfDocument
        {
            var made = space.CreateObject<T>();
            made.Number = number;
            set?.Invoke(made);
            return made;
        }
        var invoice = Make<HfInvoice>("I-1", x => x.Total = 100);
        var big = Make<HfInvoice>("I-BIG", x => x.Total = 5000);
        var correction = Make<HfCorrection>("K-1", x => (x.Total, x.Delta) = (100, -5));
        var bigCorrection = Make<HfCorrection>("K-BIG", x => (x.Total, x.Delta) = (5000, -5));
        var hiddenCorrection = Make<HfCorrection>("X-K", x => (x.Total, x.Delta) = (100, -5));
        var receipt = Make<HfReceipt>("R-1", x => x.Amount = 50);
        var zero = Make<HfReceipt>("R-0", x => x.Amount = 0);
        Make<HfReceipt>("X-R", x => x.Amount = 10);
        var credit = Make<HfCredit>("C-1", x => x.Reason = "damaged");
        var secret = Make<HfCredit>("C-S", x => x.Reason = "secret");
        HfLine Line(int number, HfDocument document)
        {
            var line = space.CreateObject<HfLine>();
            (line.Number, line.Document) = (number, document);
            return line;
        }
        var lines = (Line(1, big), Line(2, invoice), Line(3, secret));
        space.CommitChanges();
        return new(invoice.Id, big.Id, correction.Id, bigCorrection.Id, hiddenCorrection.Id, receipt.Id, zero.Id, credit.Id, secret.Id,
            lines.Item1.Id, lines.Item2.Id, lines.Item3.Id);
    }

    private long Amount(Guid id) =>
        Convert.ToInt64(Db.Scalar($"SELECT \"Amount\" FROM \"HfDocument\" WHERE \"Id\" = {Db.GuidLiteral(id)}"), System.Globalization.CultureInfo.InvariantCulture);

    private static List<string> Numbers<T>(IQueryable<T> query) where T : HfDocument => [.. query.OrderBy(x => x.Number).Select(x => x.Number)];

    [ConformanceFact]
    public void AQueryOfADerivedClassAppliesTheFiltersOfTheClassAndOfTheClassesAboveIt()
    {
        Write();
        using var space = Open(Filtered());

        Assert.Equal(["I-1", "K-1"], Numbers(space.Query<HfInvoice>()));
        Assert.Equal(["I-1", "K-1"], space.Query<HfInvoice>().OrderBy(x => x.Number).ToList().Select(x => x.Number));
        Assert.Equal(["I-1", "K-1"], space.Query<HfInvoice>().ReadOnly().OrderBy(x => x.Number).ToList().Select(x => x.Number));
        Assert.Equal(["K-1"], Numbers(space.Query<HfCorrection>()));
        Assert.Equal(["R-1"], Numbers(space.Query<HfReceipt>()));
        Assert.Equal(["C-1"], Numbers(space.Query<HfCredit>()));
        Assert.Equal(2, space.Query<HfInvoice>().Count());
        Assert.False(space.Query<HfInvoice>().Any(x => x.Total >= 1000));
        Assert.Equal(200, space.Query<HfInvoice>().Sum(x => x.Total));
        Assert.Equal(1, space.Query<HfCredit>().Count());
    }

    [ConformanceFact]
    public async Task AnAsyncQueryOfADerivedClassAppliesItsFilters()
    {
        Write();
        using var space = Open(Filtered());

        Assert.Equal(["I-1", "K-1"], (await space.Query<HfInvoice>().OrderBy(x => x.Number).ToListAsync()).Select(x => x.Number));
        Assert.Equal(1, await space.Query<HfCorrection>().CountAsync());
        Assert.False(await space.Query<HfReceipt>().AnyAsync(x => x.Amount <= 0));
    }

    [ConformanceFact]
    public void ABaseQueryAppliesTheFiltersOfEachDerivedClassToItsOwnRowsOnly()
    {
        Write();
        using var space = Open(Filtered());

        // The invoice rule reads Total, which is NULL for a receipt or a credit: they stay, because it applies to invoices only.
        Assert.Equal(["C-1", "I-1", "K-1", "R-1"], Numbers(space.Query<HfDocument>()));
        Assert.Equal(["C-1", "I-1", "K-1", "R-1"], space.Query<HfDocument>().ReadOnly().OrderBy(x => x.Number).ToList().Select(x => x.Number));
        Assert.Equal(4, space.Query<HfDocument>().Count());
        Assert.Equal(["C-1", "I-1", "K-1", "R-1"], space.Query<HfDocument>().OrderBy(x => x.Number).ToList().Select(x => x.Number));
    }

    [ConformanceFact]
    public void IgnoringTheGlobalFilterOfADerivedClassShowsItsRowsAndKeepsTheOthers()
    {
        Write();
        using var space = Open(Filtered());

        Assert.Equal(["R-0", "R-1"], Numbers(space.Query<HfReceipt>().IgnoreFilter("positive")));
        Assert.DoesNotContain("R-0", Numbers(space.Query<HfDocument>()));
    }

    /// <summary>Hides the invoices from 1000 up and every document numbered "X".</summary>
    private sealed class DeletedRules : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) =>
            type.ClrName == HxInvoice.SpoMetadata.ClrName ? SpoFilter.FromLambda<HxInvoice>(x => x.Total < 1000)
            : type.ClrName == HxDocument.SpoMetadata.ClrName ? SpoFilter.FromLambda<HxDocument>(x => !x.Number.StartsWith("X"))
            : null;
    }

    // Card P1.F14.22: SPO1071 names a deleted row only to a caller who may read it, the filters of its class and of the classes above it included.
    // Soft-deleted: a small invoice, a big one (hidden by the invoice rule) and an "X" one (hidden by the root's rule).
    private (Guid Visible, Guid BigHidden, Guid RootHidden) DeletedInvoices()
    {
        var plain = new SpoModelBuilder().AddModule<HierarchyDeletedProbeModule>().Build(NewProvider());
        using var space = Open(plain);
        var visible = space.CreateObject<HxInvoice>();
        (visible.Number, visible.Total) = ("I-1", 10);
        var big = space.CreateObject<HxInvoice>();
        (big.Number, big.Total) = ("I-BIG", 5000);
        var root = space.CreateObject<HxInvoice>();
        (root.Number, root.Total) = ("X-1", 10);
        space.CommitChanges();
        space.Delete(visible);
        space.Delete(big);
        space.Delete(root);
        space.CommitChanges();
        return (visible.Id, big.Id, root.Id);
    }

    private SpoModel DeletedFiltered() =>
        new SpoModelBuilder().AddModule<HierarchyDeletedProbeModule>().UseQueryFilter(new DeletedRules()).Build(NewProvider());

    private static void AssertNothingHidden(SpoUniqueViolationException ex, Guid id)
    {
        Assert.Equal("SPO1028", ex.Code);
        Assert.IsNotType<SpoObjectSpaceException>(ex);
        Assert.DoesNotContain(id.ToString(), ex.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("I-BIG", ex.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("X-1", ex.ToString(), StringComparison.Ordinal);
    }

    [ConformanceFact]
    public void ADeletedRowOfAHierarchyIsNamedBySpo1071OnlyToACallerWhoMayReadIt()
    {
        var (visible, bigHidden, rootHidden) = DeletedInvoices();
        var model = DeletedFiltered();

        using (var space = Open(model))
        {
            space.CreateObject<HxInvoice>(visible).Number = "again";
            var ex = Assert.Throws<SpoObjectSpaceException>(space.CommitChanges);
            Assert.Equal("SPO1071", ex.Code);
            Assert.Equal(new SpoKeyValue(visible), ex.Key);
        }
        foreach (var hidden in new[] { bigHidden, rootHidden })
        {
            using var space = Open(model);
            space.CreateObject<HxInvoice>(hidden).Number = "probe";
            AssertNothingHidden(Assert.Throws<SpoUniqueViolationException>(space.CommitChanges), hidden);
        }
    }

    [ConformanceFact]
    public async Task ADeletedRowOfAHierarchyIsNamedBySpo1071OnlyToACallerWhoMayReadItAsync()
    {
        var (visible, bigHidden, rootHidden) = DeletedInvoices();
        var model = DeletedFiltered();

        using (var space = Open(model))
        {
            space.CreateObject<HxInvoice>(visible).Number = "again";
            var ex = await Assert.ThrowsAsync<SpoObjectSpaceException>(() => space.CommitChangesAsync());
            Assert.Equal("SPO1071", ex.Code);
            Assert.Equal(new SpoKeyValue(visible), ex.Key);
        }
        foreach (var hidden in new[] { bigHidden, rootHidden })
        {
            using var space = Open(model);
            space.CreateObject<HxInvoice>(hidden).Number = "probe";
            AssertNothingHidden(await Assert.ThrowsAsync<SpoUniqueViolationException>(() => space.CommitChangesAsync()), hidden);
        }
    }

    [ConformanceFact]
    public async Task AReadByKeyOfARowAFilterHidesReturnsNull()
    {
        var seed = Write();
        using var space = Open(Filtered());

        Assert.Null(space.GetObjectByKey<HfInvoice>(seed.BigInvoice));
        Assert.Null(space.GetObjectByKey<HfDocument>(seed.BigInvoice));
        Assert.Null(space.GetObjectByKey<HfCorrection>(seed.BigCorrection));
        Assert.Null(space.GetObjectByKey<HfInvoice>(seed.HiddenCorrection));
        Assert.Null(space.GetObjectByKey<HfReceipt>(seed.ZeroReceipt));
        Assert.Null(space.GetObjectByKey<HfDocument>(seed.ZeroReceipt));
        Assert.Null(space.GetObjectByKey<HfDocument>(seed.SecretCredit));
        Assert.Null(await space.GetObjectByKeyAsync<HfDocument>(seed.BigCorrection));
        Assert.IsType<HfCorrection>(space.GetObjectByKey<HfDocument>(seed.Correction));
        Assert.NotNull(space.GetObjectByKey<HfInvoice>(seed.Invoice));
        Assert.NotNull(space.GetObjectByKey<HfCredit>(seed.Credit));
    }

    [ConformanceFact]
    public void AReferenceToARowAFilterHidesLoadsAsNull()
    {
        var seed = Write();
        using (var space = Open(Filtered()))
        {
            Assert.Null(space.GetObjectByKey<HfLine>(seed.BigLine)!.Document);
            Assert.Equal("I-1", space.GetObjectByKey<HfLine>(seed.Line)!.Document!.Number);
            Assert.Null(space.GetObjectByKey<HfLine>(seed.SecretLine)!.Document);
        }
        using (var space = Open(Filtered()))
        {
            var lines = space.Query<HfLine>().OrderBy(l => l.Number).Include(l => l.Document).ToList();
            Assert.Equal([null, "I-1", null], lines.Select(l => l.Document?.Number));
        }
    }

    [ConformanceFact]
    public void ABulkStatementKeepsToTheRowsTheFiltersOfTheClassLetThrough()
    {
        var seed = Write();
        using (var space = Open(Filtered(SpoOperation.Read)))
        {
            Assert.Equal(2, space.Query<HfInvoice>().ExecuteUpdate(s => s.Set(x => x.Total, x => x.Total + 1)));
            Assert.Equal(1, space.Query<HfReceipt>().ExecuteUpdate(s => s.Set(x => x.Amount, x => x.Amount + 1)));
        }
        using var plain = Open(Plain());
        Assert.Equal((101, 5000, 101, 5000), (plain.GetObjectByKey<HfInvoice>(seed.Invoice)!.Total, plain.GetObjectByKey<HfInvoice>(seed.BigInvoice)!.Total,
            plain.GetObjectByKey<HfCorrection>(seed.Correction)!.Total, plain.GetObjectByKey<HfCorrection>(seed.BigCorrection)!.Total));
        // The receipt's global filter belongs to the model, so the zero receipt is read from the table.
        Assert.Equal((51L, 0L), (Amount(seed.Receipt), Amount(seed.ZeroReceipt)));
    }

    [ConformanceFact]
    public void AnUpdateFilterOfAClassAboveRefusesTheUpdateOfADerivedObject()
    {
        var seed = Write();
        using var space = Open(Filtered(SpoOperation.Update));

        var hidden = space.GetObjectByKey<HfCorrection>(seed.HiddenCorrection)!; // the document rule: its number starts with "X"
        hidden.Delta = 7;
        Assert.Throws<SpoAccessDeniedException>(space.CommitChanges);
        space.Rollback();

        var big = space.GetObjectByKey<HfCorrection>(seed.BigCorrection)!; // the invoice rule: its total is 1000 or more
        big.Delta = 7;
        Assert.Throws<SpoAccessDeniedException>(space.CommitChanges);
        space.Rollback();

        var visible = space.GetObjectByKey<HfCorrection>(seed.Correction)!;
        visible.Delta = 7;
        space.CommitChanges();
        using var plain = Open(Plain());
        Assert.Equal((7, -5, -5), (plain.GetObjectByKey<HfCorrection>(seed.Correction)!.Delta, plain.GetObjectByKey<HfCorrection>(seed.HiddenCorrection)!.Delta,
            plain.GetObjectByKey<HfCorrection>(seed.BigCorrection)!.Delta));
    }

    [ConformanceFact]
    public void AFieldADerivedClassWithholdsIsRefusedInFiltersAndNotSelected()
    {
        var seed = Write();
        var trace = new RecordingTrace();
        using var space = Open(new SpoModelBuilder().AddModule<HierarchyFilterModule>().UseFieldAccess(new NoAmountRead()).UseTrace(trace).Build(NewProvider()));

        // Before the fix, the grants of the root class (which has no Amount) were asked, so the probe ran and the column was selected.
        Assert.Throws<SpoFieldNotGrantedException>(() => space.Query<HfReceipt>().Where(x => x.Amount >= 10).ToList());
        Assert.Throws<SpoFieldNotGrantedException>(() => space.Query<HfReceipt>().OrderBy(x => x.Amount).ToList());
        trace.Clear();
        var receipt = space.Query<HfReceipt>().Single(x => x.Number == "R-1");
        Assert.Throws<SpoFieldNotGrantedException>(() => receipt.Amount);
        Assert.Equal(["C-1", "C-S", "I-1", "I-BIG", "K-1", "K-BIG", "R-1", "X-K", "X-R"], space.Query<HfDocument>().ToList().Select(x => x.Number).Order());
        Assert.Null(space.GetObjectByKey<HfDocument>(seed.ZeroReceipt)); // the receipt's global filter still applies
        var selects = trace.Entries.Where(e => e.Id == SpoTraceEvent.CommandStart && e.Command is { Operation: SpoTraceOperation.Query })
            .Select(e => e.Command!.Sql).ToList();
        Assert.NotEmpty(selects);
        // The select lists name no Amount (it is selected as NULL); the receipt's global filter still reads it in the WHERE.
        Assert.All(selects, sql => Assert.DoesNotContain("Amount", sql[..sql.IndexOf(" FROM ", StringComparison.Ordinal)], StringComparison.Ordinal));
    }

    /// <summary>Only the invoices are filtered (from 1000 up hidden); the root class has no filter of its own.</summary>
    private sealed class InvoiceRuleOnly : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) =>
            operation == SpoOperation.Read && type.ClrName == HfInvoice.SpoMetadata.ClrName ? SpoFilter.FromLambda<HfInvoice>(x => x.Total < 1000) : null;
    }

    // A reference declared to the root reaches the rows of every class below it, so a filter of a derived class alone makes the reference checked.
    [ConformanceFact]
    public void AReferenceToTheRootIsCheckedWhenOnlyADerivedClassHasAReadFilter()
    {
        var seed = Write();
        using var space = Open(new SpoModelBuilder().AddModule<HierarchyFilterModule>().UseQueryFilter(new InvoiceRuleOnly()).Build(NewProvider()));
        var invoice = space.GetObjectByKey<HfInvoice>(seed.Invoice)!;
        Db.Execute($"UPDATE \"HfDocument\" SET \"Total\" = 5000 WHERE \"Id\" = {Db.GuidLiteral(seed.Invoice)}");
        var line = space.CreateObject<HfLine>();
        (line.Number, line.Document) = (9, invoice);
        var denied = Assert.Throws<SpoAccessDeniedException>(space.CommitChanges);
        Assert.Equal(SpoAccessDeniedException.ReferenceNotReadable, denied.ReasonCode);
    }

    // A new object of a derived class is judged by its own class's read filters, as a saved one is, when a root-typed reference points at it.
    [ConformanceFact]
    public void ANewDerivedObjectARootReferencePointsAtIsCheckedByItsOwnReadFilters()
    {
        Write();
        using var space = Open(new SpoModelBuilder().AddModule<HierarchyFilterModule>().UseQueryFilter(new InvoiceRuleOnly()).Build(NewProvider()));
        var invoice = space.CreateObject<HfInvoice>();
        (invoice.Number, invoice.Total) = ("I-NEW", 5000);
        var line = space.CreateObject<HfLine>();
        (line.Number, line.Document) = (9, invoice);
        var denied = Assert.Throws<SpoAccessDeniedException>(space.CommitChanges);
        Assert.Equal(SpoAccessDeniedException.ReferenceNotReadable, denied.ReasonCode);

        // Within the filter the same pair commits.
        invoice.Total = 10;
        space.CommitChanges();
    }
}
