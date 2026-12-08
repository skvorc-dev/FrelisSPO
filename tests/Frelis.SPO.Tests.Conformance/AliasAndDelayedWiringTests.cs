using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>A document whose server hook stamps its title, with a delayed body.</summary>
[SpoEntity("5e1d0a00-1c4b-4f6e-9a01-5e5e5e5e0021")]
public partial class WcDoc : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(40)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";
    [SpoField(2), SpoDelayed] public partial string? Body { get; set; }

    protected override void OnSavingServer(SpoSavingContext save) => Title = Title.ToUpperInvariant();
}

public sealed class WcDocModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [WcDoc.SpoMetadata];
}

/// <summary>
/// Alias and delayed properties wired into the earlier steps (card P1.F5e.5, D-114): the text, JSON and lambda filters take a boolean alias with the SQL of the
/// LINQ form, field access, the read filter and the tenant apply to what an alias reads, and a delayed slot follows nested ObjectSpaces and server changes.
/// </summary>
public abstract class AliasAndDelayedWiringTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly RecordingTrace _trace = new();

    private sealed class DenyQty : ISpoFieldAccess
    {
        public SpoFieldGrant Grant(EntityMetadata type, PropertyMetadata field, SpoOperation operation, ISpoExecutionContext context) =>
            operation == SpoOperation.Read && type.ClrName == AlOrder.SpoMetadata.ClrName && field.ClrName == nameof(AlOrder.Qty) ? SpoFieldGrant.Denied : SpoFieldGrant.Granted;
    }

    // Orders named "n0" are hidden from reads.
    private sealed class HideFirst : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) =>
            operation == SpoOperation.Read && type.ClrName == AlOrder.SpoMetadata.ClrName ? SpoFilter.FromLambda<AlOrder>(x => x.Name != "n0") : null;
    }

    private SpoModel AliasModel(Action<SpoModelBuilder>? configure = null)
    {
        var builder = new SpoModelBuilder().AddModule<AliasModule>().UseTablePrefix("aw_").UseTrace(_trace);
        configure?.Invoke(builder);
        return builder.Build(NewProvider());
    }

    private ISpoObjectSpace OpenAs(SpoModel model) =>
        Db.OpenObjectSpace(model, new SpoObjectSpaceOptions { Context = SpoExecutionContext.Create(b => b.UserId = "alice") });

    private void SeedOrders()
    {
        using var space = OpenAs(AliasModel());
        var rows = new (AlState State, int Qty, int? Reserved, bool Paid)[]
        {
            (AlState.Open, 5, null, false), (AlState.Open, 5, 5, true), (AlState.Open, 5, 3, false), (AlState.Open, 5, 9, true),
            (AlState.Shipped, 10, null, false), (AlState.Shipped, 9, 9, true), (AlState.Cancelled, 0, 0, false), (AlState.Cancelled, 12, null, true),
        };
        for (var i = 0; i < rows.Length; i++)
        {
            var o = space.CreateObject<AlOrder>(i + 1);
            (o.State, o.Qty, o.Reserved, o.Paid, o.Name) = (rows[i].State, rows[i].Qty, rows[i].Reserved, rows[i].Paid, "n" + i);
        }
        space.CommitChanges();
    }

    private static int[] Ids(IEnumerable<AlOrder> orders) => [.. orders.Select(o => o.Id).Order()];

    private string LastQuerySql() =>
        _trace.Entries.Last(e => e.Id == SpoTraceEvent.CommandStart && e.Command is { Operation: SpoTraceOperation.Query }).Command!.Sql;

    public static TheoryData<string> Names => ["IsOpenUnpaid", "IsShort", "IsNotCancelled", "HasNoReservation", "IsBigOrNotOpen", "NotShort", "IsPaid"];

    [ConformanceTheory]
    [MemberData(nameof(Names))]
    public void ATextFilterAndAJsonFilterByAnAliasGiveTheRowsAndTheSqlOfTheLinqForm(string alias)
    {
        SeedOrders();
        using var space = OpenAs(AliasModel());
        var all = space.Query<AlOrder>().OrderBy(x => x.Id).ToList();
        var property = typeof(AlOrder).GetProperty(alias)!;
        var inMemory = Ids(all.Where(o => (bool)property.GetValue(o)!));

        var x = System.Linq.Expressions.Expression.Parameter(typeof(AlOrder), "x");
        var lambda = System.Linq.Expressions.Expression.Lambda<Func<AlOrder, bool>>(System.Linq.Expressions.Expression.Property(x, alias), x);
        _trace.Clear();
        Assert.Equal(inMemory, Ids(space.Query<AlOrder>().Where(lambda)));
        var linqSql = LastQuerySql();

        foreach (var filter in new[] { SpoFilter.Parse<AlOrder>(alias), SpoFilter.FromJson<AlOrder>("{\"alias\":\"" + alias + "\"}"), SpoFilter.FromLambda(lambda) })
        {
            _trace.Clear();
            Assert.Equal(inMemory, Ids(space.Query<AlOrder>().Where(filter)));
            Assert.Equal(linqSql, LastQuerySql());
        }

        // Negated and combined, in the text grammar.
        Assert.Equal(Ids(all.Where(o => !(bool)property.GetValue(o)!)), Ids(space.Query<AlOrder>().Where(SpoFilter.Parse<AlOrder>("not " + alias))));
        Assert.Equal(Ids(all.Where(o => (bool)property.GetValue(o)! && o.Qty > 4)), Ids(space.Query<AlOrder>().Where(SpoFilter.Parse<AlOrder>(alias + " and Qty gt 4"))));
    }

    [ConformanceFact]
    public void AnAliasInAFilterIsEvaluatedInMemoryAsItsPropertyIs()
    {
        SeedOrders();
        var model = AliasModel();
        var info = model.FindEntity(typeof(AlOrder))!;
        using var space = Open(model);
        foreach (var name in new[] { "IsOpenUnpaid", "IsShort", "NotShort", "HasNoReservation", "IsBigOrNotOpen" })
        {
            var evaluator = FilterEvaluator.Create(SpoFilter.Parse<AlOrder>(name), info);
            var property = typeof(AlOrder).GetProperty(name)!;
            foreach (var order in space.Query<AlOrder>().ToList())
                Assert.Equal((bool)property.GetValue(order)!, evaluator.Matches(order, null));
        }
    }

    [ConformanceFact]
    public void AnAliasInAJsonFilterRoundTripsAndEveryMisuseIsATypedError()
    {
        var filter = SpoFilter.Parse<AlOrder>("IsShort and not IsPaid");
        var json = filter.ToJson();
        Assert.Equal(filter, SpoFilter.FromJson<AlOrder>(json));
        Assert.DoesNotContain("Qty", json, StringComparison.Ordinal);

        Assert.Throws<SpoFilterSyntaxException>(() => SpoFilter.Parse<AlOrder>("IsShort eq true")); // an alias is a condition, not a value
        Assert.Throws<SpoFilterSyntaxException>(() => SpoFilter.Parse<AlOrder>("Qty"));              // a stored field needs an operator
        Assert.Throws<SpoFilterSyntaxException>(() => SpoFilter.Parse<AlOrder>("IsShort'; DROP TABLE x; --"));
        Assert.Throws<SpoFilterSyntaxException>(() => SpoFilter.FromJson<AlOrder>("{\"alias\":\"Qty\"}"));       // not an alias
        Assert.Throws<SpoFilterSyntaxException>(() => SpoFilter.FromJson<AlOrder>("{\"alias\":\"Nope\"}"));
        Assert.Throws<SpoFilterSyntaxException>(() => SpoFilter.FromJson<AlOrder>("{\"alias\":\"IsShort\",\"op\":\"eq\"}"));
        Assert.Throws<SpoStoredFilterException>(() => SpoFilter.FromJson<AlOrder>("{\"version\":1,\"filter\":{\"alias\":\"Gone\"}}"));
    }

    [ConformanceFact]
    public void AnAliasFilterOverAWithheldFieldIsRefusedLikeTheFieldItself()
    {
        SeedOrders();
        using var space = OpenAs(AliasModel(b => b.UseFieldAccess(new DenyQty())));

        Assert.Throws<SpoFieldNotGrantedException>(() => space.Query<AlOrder>().Where(SpoFilter.Parse<AlOrder>("IsShort")).ToList());
        Assert.Throws<SpoFieldNotGrantedException>(() => space.Query<AlOrder>().Where(SpoFilter.FromJson<AlOrder>("{\"alias\":\"NotShort\"}")).ToList());
        Assert.Throws<SpoFieldNotGrantedException>(() => space.Query<AlOrder>().Where(SpoFilter.Parse<AlOrder>("not IsBigOrNotOpen")).ToList());
        Assert.Equal(6, space.Query<AlOrder>().Where(SpoFilter.Parse<AlOrder>("IsNotCancelled")).Count()); // inputs granted
    }

    [ConformanceFact]
    public void TheReadFilterStillAppliesToAnAliasFilter()
    {
        SeedOrders();
        using var space = OpenAs(AliasModel(b => b.UseQueryFilter(new HideFirst())));

        var rows = space.Query<AlOrder>().Where(SpoFilter.Parse<AlOrder>("IsNotCancelled")).ToList();

        Assert.DoesNotContain(rows, o => o.Name == "n0");
        Assert.Equal(5, rows.Count);
    }

    [ConformanceFact]
    public void ASortByAnAliasMatchesTheLinqSort()
    {
        SeedOrders();
        using var space = OpenAs(AliasModel());

        var byText = space.Query<AlOrder>().OrderBy("IsShort").Select(o => o.Id).ToList();
        var byLinq = space.Query<AlOrder>().OrderBy(o => o.IsShort).Select(o => o.Id).ToList();
        Assert.Equal(byLinq, byText);
        Assert.Throws<SpoFilterSyntaxException>(() => space.Query<AlOrder>().OrderBy("Nope").ToList());
    }

    // ---- Delayed slots in nested ObjectSpaces and server changes ----

    private SpoModelBuilder ScanBuilder() =>
        new SpoModelBuilder().AddModule<DelayedScanModule>().UseTablePrefix("aw_").UseTrace(_trace);

    private ISpoObjectSpace OpenScans(SpoModelBuilder? builder = null) => OpenAs(( builder ?? ScanBuilder()).Build(NewProvider()));

    private static byte[] Image(int seed) => [.. Enumerable.Range(0, 16).Select(i => (byte)(seed + i))];

    private void SeedScans()
    {
        using var space = OpenScans();
        foreach (var id in new[] { 1, 2 })
        {
            var scan = space.CreateObject<DlScan>(id);
            (scan.Title, scan.Image, scan.Notes, scan.Pages) = ("t" + id, Image(id), "n" + id, id);
        }
        space.CommitChanges();
    }

    private int ScanReads() =>
        _trace.Entries.Count(e => e.Id == SpoTraceEvent.CommandStart && e.Command is { Operation: SpoTraceOperation.Get or SpoTraceOperation.Query or SpoTraceOperation.Load }
            && e.Command.Sql.Contains("DlScan", StringComparison.Ordinal));

    [ConformanceFact]
    public void ANestedCopyOfANotLoadedSlotLoadsItOnceThroughTheRootForEveryChild()
    {
        SeedScans();
        using var root = OpenScans();
        var scan = root.GetObjectByKey<DlScan>(1)!;
        using var first = root.CreateNestedObjectSpace();
        using var second = root.CreateNestedObjectSpace();
        var firstCopy = first.GetObject(scan);
        var secondCopy = second.GetObject(scan);
        Assert.False(first.IsDelayedLoaded(firstCopy, nameof(DlScan.Image)));
        _trace.Clear();

        Assert.Equal(Image(1), firstCopy.Image);
        Assert.Equal(1, ScanReads());
        // The root holds the value now, so the other child and the root read it with no statement.
        Assert.True(root.IsDelayedLoaded(scan, nameof(DlScan.Image)));
        Assert.Equal(Image(1), scan.Image);
        Assert.Equal(Image(1), secondCopy.Image);
        Assert.Equal(1, ScanReads());
    }

    [ConformanceFact]
    public void ANestedWriteToANotLoadedSlotMergesIntoTheRootWithoutALoad()
    {
        SeedScans();
        using var root = OpenScans();
        var scan = root.GetObjectByKey<DlScan>(1)!;
        using var child = root.CreateNestedObjectSpace();
        var copy = child.GetObject(scan);
        _trace.Clear();

        copy.Image = Image(77);
        child.CommitChanges();

        Assert.True(ScanReads() == 0, string.Join("\n", _trace.Entries.Where(e => e.Command is not null).Select(e => e.Command!.Sql)));
        Assert.Equal(Image(77), scan.Image);
        root.CommitChanges();
        using var check = OpenScans();
        Assert.Equal(Image(77), check.GetObjectByKey<DlScan>(1)!.Image);
    }

    [ConformanceFact]
    public void ANestedCopyOfADeniedDelayedSlotStaysNotGranted()
    {
        SeedScans();
        using var root = OpenScans(ScanBuilder().UseFieldAccess(new DenyScanImage()));
        var scan = root.GetObjectByKey<DlScan>(1)!;
        using var child = root.CreateNestedObjectSpace();
        var copy = child.GetObject(scan);

        Assert.Throws<SpoFieldNotGrantedException>(() => copy.Image);
        Assert.Throws<SpoFieldNotGrantedException>(() => child.LoadDelayed(copy, x => x.Image));
        Assert.Equal("t1", copy.Title);
    }

    private sealed class DenyScanImage : ISpoFieldAccess
    {
        public SpoFieldGrant Grant(EntityMetadata type, PropertyMetadata field, SpoOperation operation, ISpoExecutionContext context) =>
            operation == SpoOperation.Read && type.ClrName == DlScan.SpoMetadata.ClrName && field.ClrName == nameof(DlScan.Image) ? SpoFieldGrant.Denied : SpoFieldGrant.Granted;
    }

    private sealed class ChangeSink : ISpoServerChangeSink
    {
        public List<SpoServerChanges> Received { get; } = [];

        public void ServerChanged(SpoServerChanges changes) => Received.Add(changes);
    }

    [ConformanceFact]
    public void AServerChangeNeverLoadsOrListsADelayedValueNobodyRead()
    {
        Db.ServerSharesTheTestFlow = true;
        var sink = new ChangeSink();
        var model = new SpoModelBuilder().AddModule<WcDocModule>().UseTablePrefix("aw_").UseTrace(_trace).UseServerChangeSink(sink).Build(NewProvider());
        Guid id;
        using (var space = OpenAs(model))
        {
            var doc = space.CreateObject<WcDoc>();
            (doc.Title, doc.Body) = ("a", "body-text");
            space.CommitChanges();
            id = doc.Id;
        }
        sink.Received.Clear();
        using var again = OpenAs(model);
        var loaded = again.GetObjectByKey<WcDoc>(id)!;
        loaded.Title = "b";
        _trace.Clear();

        again.CommitChanges();

        Assert.False(again.IsDelayedLoaded(loaded, nameof(WcDoc.Body)));
        var bodyNumber = WcDoc.SpoMetadata.Properties.Single(p => p.ClrName == nameof(WcDoc.Body)).Number;
        Assert.All(sink.Received.SelectMany(c => c.Entries), entry => Assert.DoesNotContain(entry.Fields, f => f.Field == bodyNumber));
        Assert.Equal("body-text", loaded.Body);
    }
}
