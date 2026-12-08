using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>The root of the query tests' hierarchy: three own tables below it, in two chains.</summary>
[SpoEntity("4a7b8c10-2d3e-4f50-8a61-b2c3d4e5fa01")]
public abstract partial class HqDocument : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(40)] public string Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); } = "";
}

/// <summary>A parent-table class of the root.</summary>
[SpoEntity("4a7b8c10-2d3e-4f50-8a61-b2c3d4e5fa02"), SpoMapInheritance(SpoInheritance.ParentTable)]
public sealed partial class HqInvoice : HqDocument
{
    [SpoField(2)] public int Total { get => field; set => SetPropertyValue(nameof(Total), ref field, value); }
}

/// <summary>An own-table class with descendants: a parent-table one in its table and an own-table one below it.</summary>
[SpoEntity("4a7b8c10-2d3e-4f50-8a61-b2c3d4e5fa03"), SpoMapInheritance(SpoInheritance.OwnTable)]
public partial class HqCreditNote : HqDocument
{
    [SpoField(3), SpoMaxLength(40)] public string Reason { get => field; set => SetPropertyValue(nameof(Reason), ref field, value); } = "";
}

/// <summary>A parent-table class under the own-table class: its column is in the credit note's table.</summary>
[SpoEntity("4a7b8c10-2d3e-4f50-8a61-b2c3d4e5fa04"), SpoMapInheritance(SpoInheritance.ParentTable)]
public sealed partial class HqPartialCredit : HqCreditNote
{
    [SpoField(4)] public int Share { get => field; set => SetPropertyValue(nameof(Share), ref field, value); }
}

/// <summary>An own-table class under an own-table class: three tables for each of its objects.</summary>
[SpoEntity("4a7b8c10-2d3e-4f50-8a61-b2c3d4e5fa05"), SpoMapInheritance(SpoInheritance.OwnTable)]
public sealed partial class HqRefund : HqCreditNote
{
    [SpoField(5), SpoMaxLength(40)] public string Bank { get => field; set => SetPropertyValue(nameof(Bank), ref field, value); } = "";
}

/// <summary>A second own-table chain of the root.</summary>
[SpoEntity("4a7b8c10-2d3e-4f50-8a61-b2c3d4e5fa06"), SpoMapInheritance(SpoInheritance.OwnTable)]
public sealed partial class HqTransfer : HqDocument
{
    [SpoField(6), SpoMaxLength(40)] public string Account { get => field; set => SetPropertyValue(nameof(Account), ref field, value); } = "";
}

public sealed class HierarchyQueryModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
        [HqDocument.SpoMetadata, HqInvoice.SpoMetadata, HqCreditNote.SpoMetadata, HqPartialCredit.SpoMetadata, HqRefund.SpoMetadata, HqTransfer.SpoMetadata];
}

/// <summary>
/// Queries over a hierarchy with own tables (card P1.F2b.6, D-84): a read joins the root with the own tables of the class's chain and LEFT
/// JOINs those of its descendants; a statement joins only the tables whose columns it uses; filters, orders, projections, groups, paging
/// and counts work on fields of the class and its ancestors wherever they are stored, with one row per object.
/// </summary>
public abstract class HierarchyQueryTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly RecordingTrace trace = new();

    private SpoModel Model(SpoGuidFormat guid = SpoGuidFormat.BlobBigEndian) => new SpoModelBuilder().AddModule<HierarchyQueryModule>()
        .UseStorageFormats(new SpoStorageFormats { Guid = guid }).UseTrace(trace).Build(NewProvider());

    private sealed record Seed(Guid Invoice, Guid Credit, Guid Partial, Guid Refund, Guid Transfer, Guid Refund2);

    private Seed Write(SpoModel model)
    {
        using var space = Open(model);
        var invoice = space.CreateObject<HqInvoice>();
        (invoice.Number, invoice.Total) = ("A-1", 120);
        var credit = space.CreateObject<HqCreditNote>();
        (credit.Number, credit.Reason) = ("B-1", "damaged");
        var partial = space.CreateObject<HqPartialCredit>();
        (partial.Number, partial.Reason, partial.Share) = ("C-1", "late", 40);
        var refund = space.CreateObject<HqRefund>();
        (refund.Number, refund.Reason, refund.Bank) = ("D-1", "damaged", "North");
        var transfer = space.CreateObject<HqTransfer>();
        (transfer.Number, transfer.Account) = ("E-1", "acc-7");
        var refund2 = space.CreateObject<HqRefund>();
        (refund2.Number, refund2.Reason, refund2.Bank) = ("F-1", "wrong", "East");
        space.CommitChanges();
        return new Seed(invoice.Id, credit.Id, partial.Id, refund.Id, transfer.Id, refund2.Id);
    }

    // The text of each read statement since the last Clear.
    private List<string> Reads() =>
        [.. trace.Entries.Where(e => e.Id == SpoTraceEvent.CommandStart && e.Command is { Operation: SpoTraceOperation.Query or SpoTraceOperation.Get })
            .Select(e => e.Command!.Sql)];

    [ConformanceFact]
    public void ARootQueryReturnsEveryClassWithTheValuesOfItsOwnTables()
    {
        var model = Model();
        Write(model);

        using var space = Open(model);
        var all = space.Query<HqDocument>().OrderBy(d => d.Number).ToList();

        Assert.Equal([typeof(HqInvoice), typeof(HqCreditNote), typeof(HqPartialCredit), typeof(HqRefund), typeof(HqTransfer), typeof(HqRefund)],
            all.Select(d => d.GetType()));
        Assert.Equal(120, ((HqInvoice)all[0]).Total);
        Assert.Equal("damaged", ((HqCreditNote)all[1]).Reason);
        Assert.Equal(("late", 40), (((HqPartialCredit)all[2]).Reason, ((HqPartialCredit)all[2]).Share));
        Assert.Equal(("damaged", "North"), (((HqRefund)all[3]).Reason, ((HqRefund)all[3]).Bank));
        Assert.Equal("acc-7", ((HqTransfer)all[4]).Account);
    }

    [ConformanceFact]
    public void AQueryOfAnOwnTableClassReturnsItsObjectsAndThoseOfItsDescendants()
    {
        var model = Model();
        var seed = Write(model);

        using var space = Open(model);
        var notes = space.Query<HqCreditNote>().OrderBy(c => c.Number).ToList();

        Assert.Equal([seed.Credit, seed.Partial, seed.Refund, seed.Refund2], notes.Select(n => n.Id));
        Assert.Equal(["damaged", "late", "damaged", "wrong"], notes.Select(n => n.Reason));
        Assert.Equal("North", Assert.IsType<HqRefund>(notes[2]).Bank);
        Assert.Equal(seed.Transfer, Assert.Single(space.Query<HqTransfer>().ToList()).Id);
    }

    [ConformanceFact]
    public void AFilterAndASortOnAnAncestorsFieldAndOnAnOwnFieldReturnTheRightRows()
    {
        var model = Model();
        var seed = Write(model);

        using var space = Open(model);
        // Reason is in the credit note's table, Number in the root's, Bank in the refund's own table.
        Assert.Equal([seed.Refund2, seed.Refund], space.Query<HqRefund>().Where(r => r.Number != "x").OrderBy(r => r.Bank).Select(r => r.Id).ToList());
        Assert.Equal([seed.Refund], space.Query<HqRefund>().Where(r => r.Reason == "damaged").Select(r => r.Id).ToList());
        Assert.Equal([seed.Refund2], space.Query<HqRefund>().Where(r => r.Bank.StartsWith("E")).Select(r => r.Id).ToList());
        Assert.Equal([seed.Refund, seed.Credit], space.Query<HqCreditNote>().Where(c => c.Reason == "damaged").OrderByDescending(c => c.Number).Select(c => c.Id).ToList());
        Assert.Equal([seed.Partial], space.Query<HqPartialCredit>().Where(p => p.Share > 10 && p.Reason == "late").Select(p => p.Id).ToList());
    }

    [ConformanceFact]
    public void PagingCountsAndAnyKeepOneRowPerObject()
    {
        var model = Model();
        var seed = Write(model);

        using var space = Open(model);
        Assert.Equal(6, space.Query<HqDocument>().Count());
        Assert.Equal(4, space.Query<HqCreditNote>().Count());
        Assert.Equal(2, space.Query<HqRefund>().Count(r => r.Reason != "late"));
        Assert.True(space.Query<HqRefund>().Any(r => r.Bank == "East"));
        Assert.False(space.Query<HqTransfer>().Any(t => t.Account == "none"));
        Assert.Equal([seed.Partial, seed.Refund], space.Query<HqCreditNote>().OrderBy(c => c.Number).Skip(1).Take(2).Select(c => c.Id).ToList());
        Assert.Equal(2, space.Query<HqDocument>().OrderBy(d => d.Number).Skip(2).Take(2).Count());
    }

    [ConformanceFact]
    public void AProjectionJoinsOnlyTheTablesItNeeds()
    {
        var model = Model();
        Write(model);

        using var space = Open(model);
        trace.Clear();
        var rows = space.Query<HqRefund>().OrderBy(r => r.Number).Select(r => new { r.Number, r.Bank }).ToList();

        Assert.Equal([("D-1", "North"), ("F-1", "East")], rows.Select(r => (r.Number, r.Bank)));
        var sql = Assert.Single(Reads());
        Assert.Contains("HqRefund", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("HqCreditNote", sql, StringComparison.Ordinal); // no column of the credit note's table is used
        Assert.DoesNotContain("HqTransfer", sql, StringComparison.Ordinal);

        trace.Clear();
        Assert.Equal(4, space.Query<HqCreditNote>().Count());
        Assert.DoesNotContain("JOIN", Assert.Single(Reads()), StringComparison.OrdinalIgnoreCase); // the type condition alone counts them
    }

    [ConformanceFact]
    public void GroupingAndAggregatesUseFieldsWhereverTheyAreStored()
    {
        var model = Model();
        Write(model);

        using var space = Open(model);
        var byReason = space.Query<HqCreditNote>().GroupBy(c => c.Reason).Select(g => new { g.Key, Count = g.Count() }).OrderBy(g => g.Key).ToList();
        Assert.Equal([("damaged", 2), ("late", 1), ("wrong", 1)], byReason.Select(g => (g.Key, g.Count)));
        Assert.Equal(40, space.Query<HqPartialCredit>().Sum(p => p.Share));
        Assert.Equal(40, space.Query<HqPartialCredit>().Where(p => p.Reason == "late").Max(p => p.Share));
        Assert.Equal(120, space.Query<HqInvoice>().Min(i => i.Total));
    }

    [ConformanceFact]
    public void ReadsByKeyReloadAndLockedReadsUseTheJoinedShape()
    {
        var model = Model();
        var seed = Write(model);

        using var space = Open(model);
        var refund = Assert.IsType<HqRefund>(space.GetObjectByKey<HqDocument>(new SpoKeyValue(seed.Refund)));
        Assert.Equal(("D-1", "damaged", "North"), (refund.Number, refund.Reason, refund.Bank));
        Assert.Null(space.GetObjectByKey<HqTransfer>(new SpoKeyValue(seed.Refund)));
        Assert.Null(space.GetObjectByKey<HqInvoice>(new SpoKeyValue(seed.Refund)));

        refund.Bank = "changed";
        space.ReloadObject(refund);
        Assert.Equal("North", refund.Bank);

        using (var other = Open(model))
        {
            var transfer = Assert.IsType<HqTransfer>(other.GetObjectByKey<HqDocument>(new SpoKeyValue(seed.Transfer)));
            transfer.Account = "acc-8";
            other.CommitChanges();
        }
        space.Refresh();
        Assert.Equal("acc-8", Assert.IsType<HqTransfer>(space.GetObjectByKey<HqDocument>(new SpoKeyValue(seed.Transfer))).Account);

        using var locking = Open(model);
        locking.ExecuteInTransaction(_ =>
        {
            var locked = Assert.IsType<HqRefund>(locking.GetForUpdate<HqCreditNote>(new SpoKeyValue(seed.Refund2), SpoLockMode.Exclusive));
            Assert.Equal("East", locked.Bank);
            Assert.IsType<HqRefund>(locking.GetForUpdate<HqDocument>(new SpoKeyValue(seed.Refund), SpoLockMode.Shared));
        });
    }

    [ConformanceTheory]
    [InlineData(SpoGuidFormat.BlobBigEndian)]
    [InlineData(SpoGuidFormat.TextLower)]
    public void TypedReadsOfOwnTableClassesTakeTheJoinedStatementFromTheCacheInEachGuidFormat(SpoGuidFormat format)
    {
        // Card P1.F2b.6b: the typed rows read the type in the model's format and every class's own tables' columns by its slots; the read by
        // key, with the asked class's type condition, comes from the layer's cache, and the second round sends the same statements.
        var model = Model(format);
        var seed = Write(model);
        var cache = model.StatementCache!;
        var uncacheable = cache.Uncacheable;
        var texts = new List<string>();
        for (var round = 0; round < 2; round++)
        {
            trace.Clear();
            using var space = Open(model);
            var refund = Assert.IsType<HqRefund>(space.GetObjectByKey<HqDocument>(new SpoKeyValue(seed.Refund)));
            Assert.Equal(("D-1", "damaged", "North"), (refund.Number, refund.Reason, refund.Bank));
            var partial = Assert.IsType<HqPartialCredit>(space.GetObjectByKey<HqCreditNote>(new SpoKeyValue(seed.Partial)));
            Assert.Equal(("C-1", "late", 40), (partial.Number, partial.Reason, partial.Share));
            Assert.Null(space.GetObjectByKey<HqCreditNote>(new SpoKeyValue(seed.Transfer)));
            Assert.Equal(["A-1", "B-1", "C-1", "D-1", "E-1", "F-1"], space.Query<HqDocument>().OrderBy(d => d.Number).ToList().Select(d => d.Number).ToArray());
            Assert.Equal("acc-7", Assert.IsType<HqTransfer>(space.Query<HqDocument>().Single(d => d.Number == "E-1")).Account);
            texts.Add(string.Join("\n", Reads()));
        }
        Assert.Equal(uncacheable, cache.Uncacheable);
        Assert.Equal(texts[0], texts[1]);
    }

    [ConformanceTheory]
    [InlineData(SpoGuidFormat.BlobBigEndian)]
    [InlineData(SpoGuidFormat.TextLower)]
    public void TheTypeLiteralFindsRowsInsertedWithAParameterInEachGuidFormat(SpoGuidFormat format)
    {
        var model = Model(format);
        var seed = Write(model);

        using var space = Open(model);
        Assert.Equal([seed.Refund, seed.Refund2], space.Query<HqRefund>().OrderBy(r => r.Number).Select(r => r.Id).ToList());
        Assert.Equal(seed.Partial, Assert.Single(space.Query<HqPartialCredit>().ToList()).Id);
        Assert.Equal(seed.Invoice, Assert.Single(space.Query<HqInvoice>().ToList()).Id);
    }

    [ConformanceTheory]
    [InlineData("x' OR '1'='1")]
    [InlineData("x\"; DROP TABLE \"HqRefund\"; --")]
    [InlineData("x/* comment */")]
    [InlineData("%")]
    public void HostileTextStaysDataInHierarchyQueries(string hostile)
    {
        var model = Model();
        Write(model);

        using var space = Open(model);
        Assert.Empty(space.Query<HqRefund>().Where(r => r.Bank == hostile || r.Reason == hostile).ToList());
        Assert.Empty(space.Query<HqCreditNote>().Where(c => c.Reason.StartsWith(hostile)).ToList());
        Assert.Equal(0, space.Query<HqDocument>().Count(d => d.Number.Contains(hostile)));
        Assert.Equal(2, space.Query<HqRefund>().Count()); // the tables are all still there
    }
}
