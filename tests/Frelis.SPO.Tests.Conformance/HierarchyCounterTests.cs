using System.Globalization;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>A root whose number every class below it shares (card P1.F2b.10, D-87).</summary>
[SpoEntity("6c1d2e3f-4a5b-4c6d-8e7f-90a1b2c3d401")]
public partial class HnDocument : SPOBaseObject
{
    [SpoField(1), SpoSequential] public long Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }

    [SpoField(2), SpoMaxLength(40)] public string Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); } = "";
}

/// <summary>A parent-table class: its number is the root's.</summary>
[SpoEntity("6c1d2e3f-4a5b-4c6d-8e7f-90a1b2c3d402"), SpoMapInheritance(SpoInheritance.ParentTable)]
public partial class HnInvoice : HnDocument
{
    [SpoField(3)] public int Total { get => field; set => SetPropertyValue(nameof(Total), ref field, value); }
}

/// <summary>An own-table class with a number of its own, and a server hook that writes both of its tables.</summary>
[SpoEntity("6c1d2e3f-4a5b-4c6d-8e7f-90a1b2c3d403"), SpoMapInheritance(SpoInheritance.OwnTable)]
public partial class HnCredit : HnDocument
{
    [SpoField(4), SpoMaxLength(60)] public string Reason { get => field; set => SetPropertyValue(nameof(Reason), ref field, value); } = "";

    [SpoField(5), SpoSequential] public long Slip { get => field; set => SetPropertyValue(nameof(Slip), ref field, value); }

    protected override void OnSavingServer(SpoSavingContext save)
    {
        if (save.IsNew)
            (Note, Reason) = ("server", Reason.ToUpperInvariant());
    }
}

/// <summary>A class below the own-table class: it shares both numbers of its chain.</summary>
[SpoEntity("6c1d2e3f-4a5b-4c6d-8e7f-90a1b2c3d404"), SpoMapInheritance(SpoInheritance.ParentTable)]
public partial class HnRefund : HnCredit
{
    [SpoField(6), SpoMaxLength(40)] public string Bank { get => field; set => SetPropertyValue(nameof(Bank), ref field, value); } = "";
}

public sealed class HierarchyCounterModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [HnDocument.SpoMetadata, HnInvoice.SpoMetadata, HnCredit.SpoMetadata, HnRefund.SpoMetadata];
}

/// <summary>
/// Numbers and server changes over a hierarchy (card P1.F2b.10, D-84, D-87, D-80): the counter belongs to the class that declares the
/// number, so the classes below it share one series; a server-change entry names the concrete class of the object.
/// </summary>
public abstract class HierarchyCounterTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private sealed class Sink : ISpoServerChangeSink
    {
        public List<SpoServerChanges> Received { get; } = [];

        public void ServerChanged(SpoServerChanges changes) => Received.Add(changes);
    }

    private SpoModel Model(Sink? sink = null)
    {
        var builder = new SpoModelBuilder().AddModule<HierarchyCounterModule>();
        if (sink is not null)
            builder.UseServerChangeSink(sink);
        return builder.Build(NewProvider());
    }

    private int Counters(int field) =>
        Convert.ToInt32(Db.Scalar($"SELECT COUNT(*) FROM \"spo_sequence\" WHERE \"field_no\" = {field}"), CultureInfo.InvariantCulture);

    [ConformanceFact]
    public void TheClassesBelowTheDeclaringClassShareItsNumberSeries()
    {
        var model = Model();
        using (var space = Open(model))
        {
            var invoice = space.CreateObject<HnInvoice>();
            var credit = space.CreateObject<HnCredit>();
            var document = space.CreateObject<HnDocument>();
            var refund = space.CreateObject<HnRefund>();
            space.CommitChanges();

            Assert.Equal([1L, 2L, 3L, 4L], [invoice.Number, credit.Number, document.Number, refund.Number]);
            // The own-table class declares Slip: it and the class below it count together, in its own table.
            Assert.Equal([1L, 2L], [credit.Slip, refund.Slip]);
        }

        using (var space = Open(model))
        {
            var refund = space.CreateObject<HnRefund>();
            var invoice = space.CreateObject<HnInvoice>();
            space.CommitChanges();

            Assert.Equal((5L, 3L), (refund.Number, refund.Slip));
            Assert.Equal(6L, invoice.Number);
        }

        // One counter per declaring class and field, not one per concrete class.
        Assert.Equal((1, 1), (Counters(1), Counters(5)));
    }

    [ConformanceFact]
    public void TheNextNumberOfADerivedClassIsTheSeriesOfItsDeclaringClass()
    {
        var model = Model();
        using var space = Open(model);
        space.CreateObject<HnInvoice>();
        space.CommitChanges();

        space.SetNextNumber(new SpoSeries(HnCredit.SpoMetadata.Id, 1, []), 10);
        var document = space.CreateObject<HnDocument>();
        space.CommitChanges();

        Assert.Equal(10L, document.Number);
        Assert.Equal(1, Counters(1));
    }

    [ConformanceFact]
    public void AServerChangeEntryNamesTheConcreteClass()
    {
        var sink = new Sink();
        var model = Model(sink);
        using var space = Open(model);
        var refund = space.CreateObject<HnRefund>();
        refund.Reason = "late";

        space.CommitChanges();

        var entry = Assert.Single(Assert.Single(sink.Received).Entries);
        Assert.Equal(SpoServerChangeOperation.Inserted, entry.Operation);
        Assert.Equal(HnRefund.SpoMetadata.Id.Value, entry.EntityId);
        Assert.Equal(SpoKeyValue.FromGuid(refund.Id), entry.Key);
        var fields = HnRefund.SpoMetadata.Properties;
        string NameOf(int number) => fields.Single(p => p.Number == number).ClrName;
        var names = entry.Fields.Select(f => NameOf(f.Field)).ToList();
        // Fields of the root's table and of the own table, written by the numbers and the server hook.
        Assert.Contains("Number", names);
        Assert.Contains("Slip", names);
        Assert.Contains("Note", names);
        Assert.Contains("Reason", names);

        // A client that holds the object takes the values under the concrete class.
        using var client = Open(Model());
        var mine = client.CreateObject<HnRefund>(SpoKeyValue.FromGuid(refund.Id));
        ((SpoObjectSpace)client).ApplyServerChanges(Assert.Single(sink.Received));
        Assert.Equal(("LATE", "server", refund.Number), (mine.Reason, mine.Note, mine.Number));
    }
}
