using System.ComponentModel;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// Applying server changes on a client ObjectSpace (card P1.F11.2b, D-80, D-78). Two ObjectSpaces play the two sides: the "server" commits
/// with a sink that keeps what it set, and the "client" takes that set. The client either shares the server's database (it still holds
/// the object as new or loaded) or has a database of its own, which proves that nothing came from a read.
/// </summary>
public abstract class ServerChangeApplyTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly ProviderFixture _own = fixture;

    private sealed class Sink : ISpoServerChangeSink
    {
        public SpoServerChanges? Last { get; private set; }

        public void ServerChanged(SpoServerChanges changes) => Last = changes;
    }

    private static Guid Id(int n) => Guid.Parse($"0198a7c2-5b1e-7c3d-9a4f-00000000006{n}");

    private SpoModel Server(Sink sink) => new SpoModelBuilder().AddModule<ServerChangeModule>().UseServerChangeSink(sink).Build(NewProvider());

    private SpoModel Client(ProviderDatabase db) => new SpoModelBuilder().AddModule<ServerChangeModule>().Build(db.CreateProvider());

    private static string NameOf(int field) => ScItem.SpoMetadata.Properties.Single(p => p.Number == field).ClrName;

    // The server commits an item with a number, a total and a state the client did not set; returns what it changed.
    private SpoServerChanges ServerCommits(Sink sink, int n, int seeded = 0)
    {
        ScScript.Reset();
        using var space = Open(Server(sink));
        for (var i = 0; i < seeded; i++)
            space.CreateObject<ScItem>(Id(9 - i)).Name = "seed";
        if (seeded > 0)
            space.CommitChanges();
        ScScript.Server = (item, _) => (item.Total, item.State) = (12.5m, ScState.Done);
        space.CreateObject<ScItem>(Id(n)).Name = "client";
        space.CommitChanges();
        ScScript.Server = null;
        return sink.Last!;
    }

    [ConformanceFact]
    public void TheClientObjectGetsTheNumberTheStampsTheVersionAndTheHookValueWithoutAChangeBit()
    {
        Db.ServerSharesTheTestFlow = true; // in remote mode the server's copies of the hooks run under this test's script
        var sink = new Sink();
        var changes = ServerCommits(sink, 1);
        using var client = Open(Client(Db));
        var item = client.CreateObject<ScItem>(Id(1));
        item.Name = "client";
        var raised = new List<string>();
        ((INotifyPropertyChanged)item).PropertyChanged += (_, e) => raised.Add(e.PropertyName!);

        ((SpoObjectSpace)client).ApplyServerChanges(changes);

        Assert.Equal(1L, item.Number);
        Assert.Equal(12.5m, item.Total);
        Assert.Equal(ScState.Done, item.State);
        Assert.Equal(1L, item.Version);
        Assert.NotEqual(default, item.CreatedAt);
        Assert.False(client.IsModified);
        Assert.Equal(item.Total, client.GetOriginalValue(item, "Total"));
        Assert.Equal(1L, client.GetOriginalValue(item, "Number"));
        Assert.Contains("Number", raised);
        Assert.Contains("Total", raised);
        Assert.Contains("State", raised);
        Assert.Contains("Version", raised);
        // Saved as far as the client knows: the next commit updates the row with the version it was given, without a false conflict.
        item.Name = "again";
        client.CommitChanges();
        Assert.Equal(2L, item.Version);
        using var check = Open(Client(Db));
        Assert.Equal("again", check.GetObjectByKey<ScItem>(Id(1))!.Name);
    }

    [ConformanceFact]
    public void TheValuesArriveBeforeOnSavedSoTheHookReadsTheNumber()
    {
        var sink = new Sink();
        var changes = ServerCommits(sink, 1, seeded: 5); // the server's counter is at 6 for this item
        using var own = _own.CreateDatabase();
        using var client = own.OpenObjectSpace(Client(own));
        ((SpoObjectSpace)client).ServerChangesSource = _ => changes;
        long? seen = null;
        ScScript.Saved = item => seen = item.Number;
        var item = client.CreateObject<ScItem>(Id(1));
        item.Name = "client";

        client.CommitChanges();

        Assert.Equal(6L, item.Number); // not the 1 the client's own database gave it
        Assert.Equal(6L, seen);
        Assert.False(client.IsModified);
    }

    [ConformanceFact]
    public void AnInsertedObjectTheClientDoesNotHoldIsBroughtInAsASavedObjectWithoutAfterConstruction()
    {
        Db.ServerSharesTheTestFlow = true; // in remote mode the server's copies of the hooks run under this test's script
        var sink = new Sink();
        var changes = ServerCommits(sink, 1);
        var entry = changes.Entries.Single();
        // A server-created object lists every field: add the one the client would have set.
        var all = new SpoServerChangeEntry(entry.Operation, entry.EntityId, entry.Key, entry.Version,
            [.. entry.Fields, new SpoServerFieldValue(ScItem.SpoMetadata.Properties.Single(p => p.ClrName == "Name").Number, "from server")], entry.Position);
        using var own = _own.CreateDatabase();
        using var client = own.OpenObjectSpace(Client(own));
        ScScript.Constructed[0] = 0;

        ((SpoObjectSpace)client).ApplyServerChanges(new SpoServerChanges([all]));

        var item = client.GetObjectByKey<ScItem>(Id(1)); // tracked: this database has no such row
        Assert.NotNull(item);
        Assert.Equal("from server", item.Name);
        Assert.Equal(12.5m, item.Total);
        Assert.Equal(1L, item.Version);
        Assert.False(client.IsModified);
        Assert.Equal(0, ScScript.Constructed[0]);
        Assert.Equal(1L, client.GetOriginalValue(item, "Number"));
    }

    [ConformanceFact]
    public void AnUnknownDeletedEntryIsIgnoredAndAKnownOneLeavesTheObjectSpace()
    {
        var sink = new Sink();
        ServerCommits(sink, 1);
        using (var server = Open(Server(sink)))
        {
            server.Delete(server.GetObjectByKey<ScItem>(Id(1))!);
            server.CommitChanges();
        }

        var deleted = sink.Last!;
        using var client = Open(Client(Db));
        // The client loaded the object before the server deleted it: it is still alive there.
        using var other = _own.CreateDatabase();
        using var stale = other.OpenObjectSpace(Client(other));
        var unknown = ((SpoObjectSpace)stale);
        unknown.ApplyServerChanges(deleted); // an entry for an object it never held
        Assert.False(stale.IsModified);

        var held = client.Query<ScItem>().IncludeDeleted().Single();
        Assert.True(held.IsDeleted);
        client.Restore(held);
        client.CommitChanges(); // the client brings it back, then the server's delete arrives
        Assert.False(held.IsDeleted);
        ((SpoObjectSpace)client).ApplyServerChanges(deleted);
        Assert.True(held.IsDeleted);
        Assert.NotSame(held, client.GetObjectByKey<ScItem>(Id(1))); // it left the ObjectSpace: the key is read again (the row is live here)
    }

    [ConformanceFact]
    public void AnUnknownFieldNumberFailsBeforeAnythingIsApplied()
    {
        var sink = new Sink();
        var changes = ServerCommits(sink, 1);
        var entry = changes.Entries.Single();
        var bad = new SpoServerChangeEntry(entry.Operation, entry.EntityId, SpoKeyValue.FromGuid(Id(2)), 1, [new SpoServerFieldValue(99, 1)], -1);
        using var client = Open(Client(Db));
        var item = client.CreateObject<ScItem>(Id(1));
        item.Name = "client";

        var error = Assert.Throws<SpoObjectSpaceException>(() => ((SpoObjectSpace)client).ApplyServerChanges(new SpoServerChanges([entry, bad])));

        Assert.Equal("SPO1182", error.Code);
        Assert.Equal(0m, item.Total);
        Assert.Equal(0L, item.Number);
        Assert.True(client.IsModified); // still a pending new object
        var unknownEntity = new SpoServerChangeEntry(entry.Operation, Guid.NewGuid(), entry.Key, null, [], -1);
        Assert.Equal("SPO1182", Assert.Throws<SpoObjectSpaceException>(() => ((SpoObjectSpace)client).ApplyServerChanges(new SpoServerChanges([unknownEntity]))).Code);
    }

    [ConformanceFact]
    public void AnObjectBroughtInJoinsTheLoadedCollectionOfItsOwnerOnceAndKnowsTheOwner()
    {
        AgScript.Reset();
        using var own = _own.CreateDatabase();
        var model = new SpoModelBuilder().AddModule<AggregatedModule>().Build(own.CreateProvider());
        using var client = own.OpenObjectSpace(model);
        var invoice = client.CreateObject<AgInvoice>();
        invoice.Number = 1;
        client.CommitChanges();
        var loaded = client.Query<AgInvoice>().Include(i => i.Lines).Single(i => i.Number == 1);
        Assert.Same(invoice, loaded);
        Assert.Empty(invoice.Lines); // loaded, and empty

        var lineId = Guid.Parse("0198a7c2-5b1e-7c3d-9a4f-000000000071");
        var line = AgLine.SpoMetadata.Properties;
        var entry = new SpoServerChangeEntry(SpoServerChangeOperation.Inserted, AgLine.SpoMetadata.Id.Value, SpoKeyValue.FromGuid(lineId), 1,
            [
                new SpoServerFieldValue(line.Single(p => p.ClrName == "Number").Number, 7),
                new SpoServerFieldValue(line.Single(p => p.ClrName == "Invoice").Number, invoice.Id),
            ], 0);

        ((SpoObjectSpace)client).ApplyServerChanges(new SpoServerChanges([entry]));
        ((SpoObjectSpace)client).ApplyServerChanges(new SpoServerChanges([entry])); // a second set for the same object adds nothing

        var brought = Assert.Single(invoice.Lines);
        Assert.Equal(lineId, brought.Id);
        Assert.Equal(7, brought.Number);
        Assert.Same(invoice, brought.Invoice);
        Assert.False(client.IsModified);
    }
}
