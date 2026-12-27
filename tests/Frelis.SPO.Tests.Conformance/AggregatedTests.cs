using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>What the hooks of the aggregated test entities recorded, and the delete they reject.</summary>
public static class AgScript
{
    private static readonly AsyncLocal<List<string>?> Current = new();
    private static readonly AsyncLocal<int?> RejectedLine = new();

    public static List<string> Log => Current.Value ??= [];

    /// <summary>The number of the line whose delete is rejected, or null.</summary>
    public static int? Reject
    {
        get => RejectedLine.Value;
        set => RejectedLine.Value = value;
    }

    private static readonly AsyncLocal<AgInvoice?> DeletedByServerHook = new();

    /// <summary>The invoice that the server hook of another invoice tries to delete, or null.</summary>
    public static AgInvoice? ServerDelete
    {
        get => DeletedByServerHook.Value;
        set => DeletedByServerHook.Value = value;
    }

    public static void Reset()
    {
        Current.Value = [];
        RejectedLine.Value = null;
        DeletedByServerHook.Value = null;
    }
}

[SpoEntity("9c5b6e34-7fb0-4b92-8da4-af6071829d01")]
public partial class AgAddress : SPOBaseObject
{
    [SpoField(1)] public string City { get => field; set => SetPropertyValue(nameof(City), ref field, value); } = "";

    [SpoAssociation("AgInvoice-Address")] public partial SpoCollection<AgInvoice> Invoices { get; }
}

[SpoEntity("9c5b6e34-7fb0-4b92-8da4-af6071829d02")]
public partial class AgInvoice : SPOBaseObject
{
    [SpoField(1)] public int Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }

    /// <summary>Owned through a reference: the address belongs to the invoice.</summary>
    [SpoField(2), SpoAssociation("AgInvoice-Address"), SpoAggregated] public partial AgAddress? Address { get; set; }

    [SpoAssociation("AgLine-Invoice"), SpoAggregated] public partial SpoCollection<AgLine> Lines { get; }

    /// <summary>Owned objects of a class without soft delete.</summary>
    [SpoAssociation("AgNote-Invoice"), SpoAggregated] public partial SpoCollection<AgNote> Notes { get; }

    protected override void OnDeleting(SpoDeletingContext delete) => AgScript.Log.Add($"deleting invoice {Number}");

    protected override void OnDeleted() => AgScript.Log.Add($"deleted invoice {Number}");

    protected override void OnSavingServer(SpoSavingContext save)
    {
        if (AgScript.ServerDelete is { } other && !ReferenceEquals(other, this))
            save.Space.Delete(other);
    }
}

[SpoEntity("9c5b6e34-7fb0-4b92-8da4-af6071829d03")]
public partial class AgLine : SPOBaseObject
{
    [SpoField(1)] public int Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }

    [SpoField(2), SpoAssociation("AgLine-Invoice")] public partial AgInvoice Invoice { get; set; }

    [SpoAssociation("AgPart-Line"), SpoAggregated] public partial SpoCollection<AgPart> Parts { get; }

    protected override void OnDeleting(SpoDeletingContext delete)
    {
        AgScript.Log.Add($"deleting line {Number}{(delete.IsPurge ? " (purge)" : delete.IsSoftDelete ? " (soft)" : "")}");
        if (AgScript.Reject == Number)
            delete.Reject("LOCKED", "The line is locked.");
    }

    protected override void OnDeleted() => AgScript.Log.Add($"deleted line {Number}");
}

[SpoEntity("9c5b6e34-7fb0-4b92-8da4-af6071829d04")]
public partial class AgPart : SPOBaseObject
{
    [SpoField(1)] public int Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }

    [SpoField(2), SpoAssociation("AgPart-Line")] public partial AgLine Line { get; set; }

    [SpoField(3), SpoAssociation("AgPart-RelatedLine")] public partial AgLine? RelatedLine { get; set; }

    protected override void OnDeleting(SpoDeletingContext delete) => AgScript.Log.Add($"deleting part {Number}");

    protected override void OnDeleted() => AgScript.Log.Add($"deleted part {Number}");
}

[SpoEntity("9c5b6e34-7fb0-4b92-8da4-af6071829d05")]
public partial class AgNote : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); } = "";

    [SpoField(2), SpoAssociation("AgNote-Invoice")] public partial AgInvoice Invoice { get; set; }
}

public sealed class AggregatedModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [AgAddress.SpoMetadata, AgInvoice.SpoMetadata, AgLine.SpoMetadata, AgPart.SpoMetadata, AgNote.SpoMetadata];
}

/// <summary>
/// Aggregated children (D-83, card P1.F5c.5): what <c>[SpoAggregated]</c> names is deleted, purged and restored with its owner, two
/// levels deep, with its own hooks; the commit loads what it needs itself; removing a child from an aggregated collection deletes it.
/// </summary>
public abstract class AggregatedTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly List<string> _log = [];
    private readonly FakeTime _time = new(new DateTimeOffset(2026, 11, 14, 10, 0, 0, TimeSpan.Zero));

    // The wrapper records every statement that reads rows and every write, in order.
    private SpoModel Model(bool explicitLoading = false)
    {
        var builder = new SpoModelBuilder().AddModule<AggregatedModule>().UseTimeProvider(_time);
        if (explicitLoading)
            builder = builder.UseExplicitLoading();
        return builder.Build(CommitFaultProvider.Wrap(NewProvider(),
            onQuery: q => _log.Add("query " + q.Table.Name), onWrite: w => _log.Add(w.Split(':')[0])));
    }

    private int Queries(string table) => _log.Count(l => l == "query " + table);

    private string[] Writes() => [.. _log.Where(l => !l.StartsWith("query", StringComparison.Ordinal))];

    private sealed record Seeded(Guid One, Guid Two);

    // Invoice 1 has an address, the lines 11 (parts 111, 112) and 12 (part 121) and two notes; invoice 2 has the line 21 (part 211).
    private Seeded Seed(SpoModel model)
    {
        AgScript.Reset();
        using var space = Open(model);
        var address = space.CreateObject<AgAddress>();
        address.City = "Zagreb";
        var one = space.CreateObject<AgInvoice>();
        (one.Number, one.Address) = (1, address);
        var two = space.CreateObject<AgInvoice>();
        two.Number = 2;
        foreach (var (invoice, line, parts) in new[] { (one, 11, new[] { 111, 112 }), (one, 12, [121]), (two, 21, [211]) })
        {
            var created = space.CreateObject<AgLine>();
            (created.Number, created.Invoice) = (line, invoice);
            foreach (var number in parts)
            {
                var part = space.CreateObject<AgPart>();
                (part.Number, part.Line) = (number, created);
            }
        }
        foreach (var text in new[] { "a", "b" })
        {
            var note = space.CreateObject<AgNote>();
            (note.Text, note.Invoice) = (text, one);
        }
        space.CommitChanges();
        _time.Now += TimeSpan.FromMinutes(1);
        _log.Clear();
        AgScript.Reset();
        return new(one.Id, two.Id);
    }

    private static int[] Lines(ISpoObjectSpace space, bool deleted = false) =>
        [.. (deleted ? space.Query<AgLine>().IncludeDeleted().OnlyDeleted() : space.Query<AgLine>()).Select(l => l.Number).ToList().Order()];

    private static int[] Parts(ISpoObjectSpace space, bool deleted = false) =>
        [.. (deleted ? space.Query<AgPart>().IncludeDeleted().OnlyDeleted() : space.Query<AgPart>()).Select(p => p.Number).ToList().Order()];

    // ---- Delete ----

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void DeletingAnOwnerDeletesWhatItOwnsTwoLevelsDeepAndLoadsItItself(bool explicitLoading)
    {
        var model = Model(explicitLoading);
        var data = Seed(model);
        using (var space = Open(model))
        {
            var invoice = space.GetObjectByKey<AgInvoice>(data.One)!;
            _log.Clear();

            space.Delete(invoice);
            Assert.Empty(_log); // nothing is read before the commit
            space.CommitChanges();

            // One keyed query per aggregated association, however many owners: the address, the lines, the notes, then the parts
            // of both lines at once.
            Assert.Equal(1, Queries("AgAddress"));
            Assert.Equal(1, Queries("AgLine"));
            Assert.Equal(1, Queries("AgNote"));
            Assert.Equal(1, Queries("AgPart"));
            // Every owned object got its own hooks, the deleting ones before anything was written.
            Assert.Equal(
                ["deleting invoice 1", "deleting line 11 (soft)", "deleting line 12 (soft)", "deleting part 111", "deleting part 112", "deleting part 121"],
                AgScript.Log.Where(l => l.StartsWith("deleting", StringComparison.Ordinal)).Order(StringComparer.Ordinal));
            Assert.Equal(
                ["deleted invoice 1", "deleted line 11", "deleted line 12", "deleted part 111", "deleted part 112", "deleted part 121"],
                AgScript.Log.Where(l => l.StartsWith("deleted", StringComparison.Ordinal)).Order(StringComparer.Ordinal));
            Assert.True(AgScript.Log.FindIndex(l => l.StartsWith("deleted", StringComparison.Ordinal)) == 6);
            // A class without soft delete under a soft-deleted owner is deleted for real.
            Assert.Equal(2, Writes().Count(w => w == "delete AgNote"));
            Assert.DoesNotContain("delete AgLine", Writes());
        }

        using (var space = Open(model))
        {
            Assert.Equal([2], space.Query<AgInvoice>().Select(i => i.Number).ToList());
            Assert.Equal([21], Lines(space));
            Assert.Equal([211], Parts(space));
            Assert.Equal([11, 12], Lines(space, deleted: true));
            Assert.Equal([111, 112, 121], Parts(space, deleted: true));
            Assert.Empty(space.Query<AgNote>().ToList());
            Assert.Empty(space.Query<AgAddress>().ToList());
        }
    }

    [ConformanceFact]
    public void LoadedChildrenAreDeletedWithoutAQueryAndChildrenOfSeveralOwnersInOneQuery()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var invoices = space.Query<AgInvoice>().OrderBy(i => i.Number).Include(i => i.Lines).ToList();
        _log.Clear();

        space.Delete(invoices);
        space.CommitChanges();

        Assert.Equal(0, Queries("AgLine")); // loaded already
        Assert.Equal(1, Queries("AgPart")); // the parts of the three lines of both invoices
        Assert.Empty(Lines(space));
        Assert.Empty(Parts(space));
    }

    [ConformanceFact]
    public void EveryCascadedChildHasExactlyTheOwnersDeletedAt()
    {
        var model = Model();
        var data = Seed(model);
        using (var space = Open(model))
        {
            space.Delete(space.GetObjectByKey<AgInvoice>(data.One)!);
            space.CommitChanges();
        }

        using (var space = Open(model))
        {
            var invoice = space.Query<AgInvoice>().IncludeDeleted().Single(i => i.Number == 1);
            Assert.NotNull(invoice.DeletedAt);
            Assert.All(space.Query<AgLine>().IncludeDeleted().OnlyDeleted().ToList(), l => Assert.Equal(invoice.DeletedAt, l.DeletedAt));
            Assert.All(space.Query<AgPart>().IncludeDeleted().OnlyDeleted().ToList(), p => Assert.Equal(invoice.DeletedAt, p.DeletedAt));
            Assert.Equal(invoice.DeletedAt, space.Query<AgAddress>().IncludeDeleted().Single().DeletedAt);
        }
    }

    // ---- Restore ----

    [ConformanceFact]
    public void RestoringAnOwnerRestoresWhatWasDeletedWithItAndNotWhatWasDeletedBefore()
    {
        var model = Model();
        var data = Seed(model);
        using (var space = Open(model))
        {
            // Line 12 is deleted on its own, a minute before the invoice.
            space.Delete(space.Query<AgLine>().Single(l => l.Number == 12));
            space.CommitChanges();
            _time.Now += TimeSpan.FromMinutes(1);
            space.Delete(space.GetObjectByKey<AgInvoice>(data.One)!);
            space.CommitChanges();
            _time.Now += TimeSpan.FromMinutes(1);
        }

        using (var space = Open(model))
        {
            var invoice = space.Query<AgInvoice>().IncludeDeleted().Single(i => i.Number == 1);
            _log.Clear();

            space.Restore(invoice);
            space.CommitChanges();

            // One keyed query per aggregated association, deleted rows included; the parts of the restored line follow.
            Assert.Equal(1, Queries("AgLine"));
            Assert.Equal(1, Queries("AgPart"));
            Assert.Equal(1, Queries("AgAddress"));
        }

        using (var space = Open(model))
        {
            var invoice = space.Query<AgInvoice>().Include(i => i.Lines).Include(i => i.Address).Single(i => i.Number == 1);
            Assert.Equal([11], invoice.Lines.Select(l => l.Number));
            Assert.Equal("Zagreb", invoice.Address!.City);
            Assert.Equal([111, 112, 211], Parts(space));
            // Line 12 keeps its own time and stays deleted, with its part (deleted with the line, not with the invoice).
            Assert.Equal([12], Lines(space, deleted: true));
            Assert.Equal([121], Parts(space, deleted: true));
            // The notes had no soft delete: they are gone for good.
            Assert.Empty(space.Query<AgNote>().ToList());
        }
    }

    [ConformanceFact]
    public void AReferenceToAnOwnedObjectRecoversWhenItsTargetIsRestoredByTheCascade()
    {
        var model = Model();
        var data = Seed(model);
        using (var setup = Open(model))
        {
            setup.Query<AgPart>().Single(p => p.Number == 211).RelatedLine =
                setup.Query<AgLine>().Single(l => l.Number == 11);
            setup.CommitChanges();
            setup.Delete(setup.GetObjectByKey<AgInvoice>(data.One)!);
            setup.CommitChanges();
        }

        using var space = Open(model);
        var invoice = space.Query<AgInvoice>().OnlyDeleted().Single(i => i.Id == data.One);
        var line = space.Query<AgLine>().OnlyDeleted().Single(l => l.Number == 11);
        space.Delete(line);
        var observer = space.Query<AgPart>().Single(p => p.Number == 211);
        Assert.Null(observer.RelatedLine);

        space.Restore(invoice);
        space.CommitChanges();

        Assert.Same(line, observer.RelatedLine);
        Assert.False(line.IsDeleted);
    }

    // ---- Purge ----

    [ConformanceFact]
    public void PurgingAnOwnerPurgesWhatItOwnsFirst()
    {
        var model = Model();
        var data = Seed(model);
        using (var space = Open(model))
        {
            space.Delete(space.GetObjectByKey<AgInvoice>(data.One)!);
            space.CommitChanges();
        }

        using (var space = Open(model))
        {
            var invoice = space.Query<AgInvoice>().IncludeDeleted().Single(i => i.Number == 1);
            _log.Clear();

            space.Purge(invoice);
            space.CommitChanges();

            // A row goes before the row it refers to: each part before its line, the lines before the invoice, and the address
            // the invoice referred to last. The foreign keys of the database hold the commit to that order.
            var writes = Writes();
            Assert.Equal(
                ["delete AgAddress", "delete AgInvoice", "delete AgLine", "delete AgLine", "delete AgPart", "delete AgPart", "delete AgPart"],
                writes.Order(StringComparer.Ordinal));
            Assert.Equal("delete AgPart", writes[0]);
            Assert.Equal(["delete AgInvoice", "delete AgAddress"], writes[^2..]);
            Assert.Contains("deleting line 11 (purge)", AgScript.Log);
        }

        using (var space = Open(model))
        {
            Assert.Equal([2], space.Query<AgInvoice>().IncludeDeleted().Select(i => i.Number).ToList());
            Assert.Equal([21], space.Query<AgLine>().IncludeDeleted().Select(l => l.Number).ToList());
            Assert.Equal([211], space.Query<AgPart>().IncludeDeleted().Select(p => p.Number).ToList());
        }
    }

    [ConformanceFact]
    public void PurgingAnOwnerAlsoRemovesAChildThatIsOnlyMarkedForDelete()
    {
        var model = Model();
        var data = Seed(model);
        using var space = Open(model);
        var invoice = space.GetObjectByKey<AgInvoice>(data.Two)!;
        var line = space.Query<AgLine>().Single(l => l.Number == 21);
        space.Delete(line); // a soft delete of its own
        space.Delete(invoice);
        space.Purge(invoice); // the invoice's row goes: no row may keep referring to it
        _log.Clear();

        space.CommitChanges();

        Assert.Equal(["delete AgPart", "delete AgLine", "delete AgInvoice"], Writes());
        Assert.Equal([11, 12], space.Query<AgLine>().IncludeDeleted().Select(l => l.Number).ToList().Order());
    }

    // ---- Remove from an aggregated collection ----

    [ConformanceFact]
    public void RemovingAChildFromAnAggregatedCollectionDeletesItAtTheNextCommit()
    {
        var model = Model();
        var data = Seed(model);
        using var space = Open(model);
        var invoice = space.GetObjectByKey<AgInvoice>(data.One)!;
        var line = invoice.Lines.Single(l => l.Number == 11);
        _log.Clear();

        Assert.True(invoice.Lines.Remove(line));

        Assert.DoesNotContain(line, invoice.Lines);
        Assert.Same(invoice, line.Invoice); // the reference stays, as the row keeps it
        Assert.True(space.IsModified);
        space.CommitChanges();
        Assert.Contains("deleting line 11 (soft)", AgScript.Log);
        Assert.Equal([12, 21], Lines(space));
        Assert.Equal([121, 211], Parts(space)); // the line's own parts went with it
        Assert.Equal([12], invoice.Lines.Select(l => l.Number));
    }

    [ConformanceFact]
    public void MovingAChildToAnotherOwnerDeletesNothing()
    {
        var model = Model();
        var data = Seed(model);
        using var space = Open(model);
        var one = space.GetObjectByKey<AgInvoice>(data.One)!;
        var two = space.GetObjectByKey<AgInvoice>(data.Two)!;
        var first = one.Lines.Single(l => l.Number == 11);
        var second = one.Lines.Single(l => l.Number == 12);

        first.Invoice = two; // by the reference
        two.Lines.Add(second); // by the other collection
        space.CommitChanges();

        Assert.Empty(one.Lines);
        Assert.Equal([11, 12, 21], Lines(space));
        Assert.Equal([11, 12, 21], two.Lines.Select(l => l.Number).Order());
        Assert.DoesNotContain(AgScript.Log, l => l.StartsWith("deleting", StringComparison.Ordinal));
    }

    [ConformanceFact]
    public void RemovingANewChildUntracksItAndRollbackPutsARemovedChildBack()
    {
        var model = Model();
        var data = Seed(model);
        using var space = Open(model);
        var invoice = space.GetObjectByKey<AgInvoice>(data.One)!;
        var stored = invoice.Lines.Single(l => l.Number == 11);
        var created = space.CreateObject<AgLine>();
        created.Number = 13;
        invoice.Lines.Add(created);
        Assert.Equal(3, invoice.Lines.Count);

        Assert.True(invoice.Lines.Remove(created));
        Assert.True(invoice.Lines.Remove(stored));
        Assert.Equal([12], invoice.Lines.Select(l => l.Number));
        Assert.Equal("SPO1012", Assert.Throws<SpoObjectSpaceException>(() => space.Delete(created)).Code); // untracked at once

        space.Rollback();

        Assert.Equal([11, 12], invoice.Lines.Select(l => l.Number).Order());
        Assert.False(space.IsModified);
        space.CommitChanges();
        Assert.Equal([11, 12, 21], Lines(space));
    }

    [ConformanceFact]
    public void OwnedObjectsAreMarkedByTheCommitAndReloadingTheOwnerKeepsTheMarkOfARemovedLine()
    {
        var model = Model();
        var data = Seed(model);
        using var space = Open(model);
        var owner = space.GetObjectByKey<AgInvoice>(data.One)!;
        var lines = owner.Lines.ToList();

        space.Delete(owner);
        Assert.All(lines, line => Assert.False(space.IsObjectToDelete(line)));

        space.Rollback();
        owner.Lines.Remove(lines[0]);
        space.ReloadObject(owner);

        Assert.True(space.IsObjectToDelete(lines[0]));
        Assert.DoesNotContain(lines[0], owner.Lines);
    }

    [ConformanceFact]
    public void DeletingANewOwnerUntracksWhatItOwns()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var invoice = space.CreateObject<AgInvoice>();
        invoice.Number = 3;
        var line = space.CreateObject<AgLine>();
        (line.Number, line.Invoice) = (31, invoice);
        var part = space.CreateObject<AgPart>();
        (part.Number, part.Line) = (311, line);

        space.Delete(invoice);

        Assert.False(space.IsModified);
        space.CommitChanges();
        Assert.Equal([11, 12, 21], Lines(space));
    }

    // ---- A commit that fails ----

    [ConformanceFact]
    public void ARejectedCommitKeepsOwnerAndChildrenMarkedAndTheRetryDeletesEachOnce()
    {
        var model = Model();
        var data = Seed(model);
        using var space = Open(model);
        var invoice = space.GetObjectByKey<AgInvoice>(data.One)!;
        space.Delete(invoice);
        AgScript.Reject = 12;

        var error = Assert.Throws<SpoCommitRejectedException>(space.CommitChanges);

        Assert.Equal("LOCKED", Assert.Single(error.Rejections).Code);
        Assert.Empty(Writes());
        Assert.True(space.IsModified);
        var queries = _log.Count;

        AgScript.Reset();
        space.CommitChanges();

        Assert.Equal(queries, _log.Count(l => l.StartsWith("query", StringComparison.Ordinal))); // the retry read nothing again
        Assert.Equal(1, AgScript.Log.Count(l => l == "deleted line 11"));
        Assert.Equal(1, AgScript.Log.Count(l => l == "deleted part 111"));
        Assert.Equal(5 + 1 + 1, Writes().Count(w => w.StartsWith("update", StringComparison.Ordinal))); // five lines and parts, the invoice, the address
        Assert.Equal(2, Writes().Count(w => w == "delete AgNote"));
        Assert.Equal([21], Lines(space));
    }

    [ConformanceFact]
    public void AServerHookCannotDeleteAnOwnerSoNoCascadeIsMissedBehindTheSavingPasses()
    {
        var model = Model();
        var data = Seed(model);
        using var space = Open(model);
        var one = space.GetObjectByKey<AgInvoice>(data.One)!;
        var two = space.GetObjectByKey<AgInvoice>(data.Two)!;
        AgScript.ServerDelete = two;
        one.Number = 10; // invoice 1 is saved: its server hook runs inside the transaction and tries to delete invoice 2
        _log.Clear();

        // A server hook may change only its own object (D-123): the Delete call itself is refused (SPO1085; SPO1086 is the code
        // for a value it set on another object), and the commit fails closed. So no owner is deleted behind the cascade.
        var error = Assert.Throws<SpoObjectSpaceException>(space.CommitChanges);

        Assert.Equal("SPO1085", error.Code);
        Assert.Empty(Writes());
        Assert.False(space.IsObjectToDelete(two));
        AgScript.Reset();
        using var check = Open(model);
        Assert.Equal([1, 2], check.Query<AgInvoice>().Select(i => i.Number).ToList().Order());
        Assert.Equal([11, 12, 21], Lines(check));
    }

    [ConformanceFact]
    public void AHookThatDeletesAnOwnerTakesItsChildrenAlong()
    {
        var model = Model();
        var data = Seed(model);
        using var space = Open(model);
        var one = space.GetObjectByKey<AgInvoice>(data.One)!;
        var two = space.GetObjectByKey<AgInvoice>(data.Two)!;
        // The saving of invoice 1 deletes invoice 2: its line and part follow in the next pass, with their hooks.
        space.ObjectSaving += (_, e) =>
        {
            if (ReferenceEquals(e.Object, one))
                space.Delete(two);
        };
        one.Number = 10;

        space.CommitChanges();

        Assert.Contains("deleting line 21 (soft)", AgScript.Log);
        Assert.Contains("deleted part 211", AgScript.Log);
        Assert.Equal([11, 12], Lines(space));
    }
}
