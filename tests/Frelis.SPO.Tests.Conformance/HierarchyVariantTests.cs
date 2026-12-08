using System.Globalization;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>The hooks of the hierarchy variants write here, one list per test flow, so tests that run at once do not mix.</summary>
internal static class HvLog
{
    private static readonly AsyncLocal<List<string>?> Current = new();

    public static List<string> Start() => Current.Value = [];

    public static void Add(string entry) => Current.Value?.Add(entry);
}

/// <summary>A concrete root with a version and soft delete whose <c>OnSaving</c> every class below it inherits.</summary>
[SpoEntity("8e4f0b21-6c3d-4f72-a08b-2d3e4f5a6b01")]
public partial class HvDocument : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(40)] public string Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); } = "";

    [SpoField(2), SpoMaxLength(40)] public string Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); } = "";

    protected override void OnSaving(SpoSavingContext save)
    {
        HvLog.Add($"document saving {Number}");
        Note = "checked";
    }
}

/// <summary>A parent-table class with a number of its own and hooks that extend the parent's.</summary>
[SpoEntity("8e4f0b21-6c3d-4f72-a08b-2d3e4f5a6b02"), SpoMapInheritance(SpoInheritance.ParentTable)]
public partial class HvInvoice : HvDocument
{
    [SpoField(3)] public int Total { get => field; set => SetPropertyValue(nameof(Total), ref field, value); }

    [SpoField(4), SpoSequential] public long Serial { get => field; set => SetPropertyValue(nameof(Serial), ref field, value); }

    protected override void OnSaving(SpoSavingContext save)
    {
        base.OnSaving(save);
        HvLog.Add($"invoice saving {Number}");
        if (Total < 0)
            save.Reject("NEGATIVE", $"Invoice {Number} has a negative total.");
    }

    protected override void OnSaved() => HvLog.Add($"invoice saved {Number}");
}

/// <summary>An own-table class whose delete hook changes a column of its own table.</summary>
[SpoEntity("8e4f0b21-6c3d-4f72-a08b-2d3e4f5a6b03"), SpoMapInheritance(SpoInheritance.OwnTable)]
public partial class HvCredit : HvDocument
{
    [SpoField(5), SpoMaxLength(60)] public string Reason { get => field; set => SetPropertyValue(nameof(Reason), ref field, value); } = "";

    [SpoField(6), SpoSequential] public long Slip { get => field; set => SetPropertyValue(nameof(Slip), ref field, value); }

    /// <summary>The server hook of the child changes a column of the root's table and one of its own, inside the commit's transaction.</summary>
    protected override void OnSavingServer(SpoSavingContext save)
    {
        HvLog.Add($"credit saving on the server {Number}");
        if (save.IsNew)
            (Note, Reason) = ($"slip {Slip}", Reason.ToUpperInvariant());
    }

    protected override void OnDeleting(SpoDeletingContext delete)
    {
        HvLog.Add($"credit deleting {Number} purge={delete.IsPurge}");
        if (!delete.IsPurge)
            Reason += " (deleted)";
    }

    protected override void OnLoaded() => HvLog.Add($"credit loaded {Number}");
}

public sealed class HierarchyVariantModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [HvDocument.SpoMetadata, HvInvoice.SpoMetadata, HvCredit.SpoMetadata];
}

/// <summary>
/// Hierarchy versions of existing conformance classes (card P1.F2b.8b, D-84): concurrency (ConcurrencyTests), soft delete and restore
/// and purge (RestoreAndPurgeTests), hooks in the parent and the child (SavingHookTests, SavedHookTests, DeleteAndServerHookTests,
/// CreateObjectAndLoadHookTests), events (CommitEventTests), rollback and reload (RollbackAndStateTests, ReloadTests), inner commits
/// (InnerCommitTests) and numbers on a derived class (SequentialAssignTests), each on a parent-table class and an own-table class.
/// </summary>
public abstract class HierarchyVariantTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private SpoModel Model() => new SpoModelBuilder().AddModule<HierarchyVariantModule>().Build(NewProvider());

    private object? Value(string table, string column, Guid id) => Db.Scalar($"SELECT \"{column}\" FROM \"{table}\" WHERE \"Id\" = {Db.GuidLiteral(id)}");

    private long Number(string table, string column, Guid id) => Convert.ToInt64(Value(table, column, id), CultureInfo.InvariantCulture);

    private long Count(string table, Guid id) =>
        Convert.ToInt64(Db.Scalar($"SELECT count(*) FROM \"{table}\" WHERE \"Id\" = {Db.GuidLiteral(id)}"), CultureInfo.InvariantCulture);

    private sealed record Seed(Guid Document, Guid Invoice, Guid Credit);

    private Seed Write(SpoModel model)
    {
        using var space = Open(model);
        var document = space.CreateObject<HvDocument>();
        document.Number = "D-1";
        var invoice = space.CreateObject<HvInvoice>();
        (invoice.Number, invoice.Total) = ("I-1", 100);
        var credit = space.CreateObject<HvCredit>();
        (credit.Number, credit.Reason) = ("C-1", "damaged");
        space.CommitChanges();
        return new(document.Id, invoice.Id, credit.Id);
    }

    // ConcurrencyTests
    [ConformanceFact]
    public void TwoObjectSpacesChangingAParentTableObjectConflictOnTheRootVersion()
    {
        var model = Model();
        var seed = Write(model);
        using var first = Open(model);
        using var second = Open(model);
        var mine = first.GetObjectByKey<HvInvoice>(seed.Invoice)!;
        var theirs = second.GetObjectByKey<HvInvoice>(seed.Invoice)!;

        theirs.Total = 200;
        second.CommitChanges();
        mine.Total = 300;
        Assert.Throws<SpoConcurrencyException>(first.CommitChanges);

        Assert.Equal((200L, 2L), (Number("HvDocument", "Total", seed.Invoice), Number("HvDocument", "Version", seed.Invoice)));
    }

    [ConformanceFact]
    public async Task AChangeOfOnlyAnOwnTableColumnStepsAndChecksTheRootVersion()
    {
        var model = Model();
        var seed = Write(model);
        using var first = Open(model);
        using var second = Open(model);
        var mine = first.GetObjectByKey<HvCredit>(seed.Credit)!;
        var theirs = second.GetObjectByKey<HvCredit>(seed.Credit)!;

        theirs.Reason = "late";
        await second.CommitChangesAsync(CancellationToken.None);
        Assert.Equal(2L, Number("HvDocument", "Version", seed.Credit));
        mine.Reason = "lost";
        await Assert.ThrowsAsync<SpoConcurrencyException>(() => first.CommitChangesAsync(CancellationToken.None));

        Assert.Equal("late", (string)Value("HvCredit", "Reason", seed.Credit)!);
    }

    // RestoreAndPurgeTests, DeleteAndServerHookTests (what OnDeleting changes is in the soft-deleted row)
    [ConformanceFact]
    public void ASoftDeletedOwnTableObjectIsHiddenKeepsWhatItsHookChangedAndIsRestored()
    {
        var model = Model();
        var seed = Write(model);
        var log = HvLog.Start();
        using (var space = Open(model))
        {
            space.Delete(space.GetObjectByKey<HvCredit>(seed.Credit)!);
            space.CommitChanges();
        }
        Assert.Contains("credit deleting C-1 purge=False", log);
        Assert.NotEqual(0L, Number("HvDocument", "IsDeleted", seed.Credit));
        Assert.Equal("DAMAGED (deleted)", (string)Value("HvCredit", "Reason", seed.Credit)!);

        using (var space = Open(model))
        {
            Assert.Empty(space.Query<HvCredit>().ToList());
            Assert.DoesNotContain(seed.Credit, space.Query<HvDocument>().ToList().Select(d => d.Id));
            Assert.Null(space.GetObjectByKey<HvCredit>(seed.Credit));
            var deleted = Assert.Single(space.Query<HvCredit>().OnlyDeleted().ToList());
            Assert.Equal("DAMAGED (deleted)", deleted.Reason);
            space.Restore(deleted);
            space.CommitChanges();
        }
        using (var space = Open(model))
        {
            var restored = Assert.Single(space.Query<HvCredit>().ToList());
            Assert.Equal(("C-1", "DAMAGED (deleted)", "checked"), (restored.Number, restored.Reason, restored.Note));
            Assert.Equal(3L, restored.Version);
        }
    }

    [ConformanceFact]
    public void APurgeOfADerivedObjectRemovesTheRowsOfEachOfItsTables()
    {
        var model = Model();
        var seed = Write(model);
        using (var space = Open(model))
        {
            space.Delete(space.GetObjectByKey<HvCredit>(seed.Credit)!);
            space.Delete(space.GetObjectByKey<HvInvoice>(seed.Invoice)!);
            space.CommitChanges();
        }
        var log = HvLog.Start();
        using (var space = Open(model))
        {
            foreach (var deleted in space.Query<HvDocument>().OnlyDeleted().ToList())
                space.Purge(deleted);
            space.CommitChanges();
        }
        Assert.Contains("credit deleting C-1 purge=True", log);
        Assert.Equal((0L, 0L, 0L, 1L), (Count("HvCredit", seed.Credit), Count("HvDocument", seed.Credit), Count("HvDocument", seed.Invoice),
            Count("HvDocument", seed.Document)));
    }

    // SavingHookTests, SavedHookTests, CreateObjectAndLoadHookTests
    [ConformanceFact]
    public void AHookOverriddenInTheParentRunsForEveryClassAndTheChildsRunsAfterIt()
    {
        var model = Model();
        var log = HvLog.Start();
        var seed = Write(model);

        Assert.Equal(["document saving D-1", "document saving I-1", "invoice saving I-1", "document saving C-1", "invoice saved I-1"],
            log.Where(e => !e.StartsWith("credit ", StringComparison.Ordinal)));
        Assert.Equal(("checked", "checked", "slip 1"), ((string)Value("HvDocument", "Note", seed.Document)!,
            (string)Value("HvDocument", "Note", seed.Invoice)!, (string)Value("HvDocument", "Note", seed.Credit)!));

        log = HvLog.Start();
        using var space = Open(model);
        var credit = space.GetObjectByKey<HvCredit>(seed.Credit)!;
        Assert.Equal(["credit loaded C-1"], log);
        var invoice = space.GetObjectByKey<HvInvoice>(seed.Invoice)!;
        invoice.Total = -1;
        var error = Assert.Throws<SpoCommitRejectedException>(space.CommitChanges);
        Assert.Contains("NEGATIVE", error.Message + string.Join(",", error.Rejections.Select(r => r.Code)), StringComparison.Ordinal);
        Assert.Equal(100L, Number("HvDocument", "Total", seed.Invoice));
        Assert.Equal("DAMAGED", credit.Reason);
    }

    // SequentialAssignTests and DeleteAndServerHookTests on an own-table class: the number is stored in its own table and the server hook
    // sees it, then changes columns of both tables in the same save.
    [ConformanceFact]
    public void AnOwnTableClassGetsItsNumbersAndItsServerHookWritesBothTables()
    {
        Db.ServerSharesTheTestFlow = true; // in remote mode the server's copies of the hooks run under this test's script
        var model = Model();
        var log = HvLog.Start();
        var seed = Write(model);
        Assert.Contains("credit saving on the server C-1", log);
        using (var space = Open(model))
        {
            var next = space.CreateObject<HvCredit>();
            (next.Number, next.Reason) = ("C-2", "late");
            space.CommitChanges();
            Assert.Equal((2L, "slip 2", "LATE"), (next.Slip, next.Note, next.Reason));
        }
        Assert.Equal((1L, "slip 1", "DAMAGED"), (Number("HvCredit", "Slip", seed.Credit), (string)Value("HvDocument", "Note", seed.Credit)!,
            (string)Value("HvCredit", "Reason", seed.Credit)!));
        using var again = Open(model);
        Assert.Equal([1L, 2L], again.Query<HvCredit>().OrderBy(c => c.Slip).Select(c => c.Slip).ToList());
    }

    // CommitEventTests
    [ConformanceFact]
    public void TheCommitEventsNameEachDerivedObject()
    {
        var model = Model();
        var seed = Write(model);
        using var space = Open(model);
        var trace = new List<string>();
        static string Name(object o) => ((HvDocument)o).Number;
        space.ObjectSaving += (_, e) => trace.Add($"saving {Name(e.Object)} {e.Object.GetType().Name}");
        space.ObjectDeleting += (_, e) => trace.Add($"deleting {Name(e.Object)} soft={e.IsSoftDelete}");
        space.ObjectSaved += (_, e) => trace.Add($"saved {Name(e.Object)}");
        space.Committed += (_, e) => trace.Add($"committed i={e.Inserted.Count} u={e.Updated.Count} d={e.Deleted.Count}");

        var invoice = space.GetObjectByKey<HvInvoice>(seed.Invoice)!;
        invoice.Total = 150;
        space.Delete(space.GetObjectByKey<HvCredit>(seed.Credit)!);
        var added = space.CreateObject<HvInvoice>();
        added.Number = "I-2";
        space.CommitChanges();

        Assert.Contains("saving I-1 HvInvoice", trace);
        Assert.Contains("saving I-2 HvInvoice", trace);
        Assert.Contains("deleting C-1 soft=True", trace);
        Assert.Contains("saved I-1", trace);
        Assert.Contains("saved I-2", trace);
        Assert.Equal("committed i=1 u=1 d=1", trace[^1]);
    }

    // RollbackAndStateTests, ReloadTests
    [ConformanceFact]
    public void RollbackAndReloadRestoreTheColumnsOfEveryTableOfADerivedObject()
    {
        var model = Model();
        var seed = Write(model);
        using var space = Open(model);
        var credit = space.GetObjectByKey<HvCredit>(seed.Credit)!;
        (credit.Number, credit.Reason) = ("C-9", "other");
        space.Rollback();
        Assert.Equal(("C-1", "DAMAGED"), (credit.Number, credit.Reason));

        using (var other = Open(model))
        {
            var theirs = other.GetObjectByKey<HvCredit>(seed.Credit)!;
            (theirs.Number, theirs.Reason) = ("C-2", "late");
            var invoice = other.GetObjectByKey<HvInvoice>(seed.Invoice)!;
            invoice.Total = 175;
            other.CommitChanges();
        }
        space.ReloadObject(credit);
        Assert.Equal(("C-2", "late", 2L), (credit.Number, credit.Reason, credit.Version));
        var mine = space.GetObjectByKey<HvInvoice>(seed.Invoice)!;
        Assert.Equal(175, mine.Total);
        credit.Reason = "changed";
        space.Refresh();
        Assert.Equal("late", credit.Reason);
        credit.Reason = "kept";
        space.CommitChanges();
        Assert.Equal("kept", (string)Value("HvCredit", "Reason", seed.Credit)!);
    }

    // InnerCommitTests
    [ConformanceFact]
    public void AnInnerCommitOfADerivedObjectAndAChangeAfterItAreOneTransaction()
    {
        var model = Model();
        using var space = Open(model);
        HvCredit? credit = null;

        space.ExecuteInTransaction(_ =>
        {
            credit = space.CreateObject<HvCredit>();
            (credit.Number, credit.Reason) = ("C-5", "first");
            space.CommitChanges();
            Assert.Equal(1L, credit.Version);
            credit.Reason = "second";
            space.CommitChanges();
            Assert.Equal(2L, credit.Version);
        });

        Assert.Equal(("second", 2L), ((string)Value("HvCredit", "Reason", credit!.Id)!, Number("HvDocument", "Version", credit.Id)));

        Assert.Throws<InvalidOperationException>(() => space.ExecuteInTransaction(_ =>
        {
            var gone = space.CreateObject<HvCredit>();
            (gone.Number, gone.Reason) = ("C-6", "rolled back");
            space.CommitChanges();
            throw new InvalidOperationException("stop");
        }));
        Assert.Equal(0L, Convert.ToInt64(Db.Scalar("SELECT count(*) FROM \"HvCredit\" WHERE \"Reason\" = 'ROLLED BACK'"), CultureInfo.InvariantCulture));
        Assert.Equal(0L, Convert.ToInt64(Db.Scalar("SELECT count(*) FROM \"HvDocument\" WHERE \"Number\" = 'C-6'"), CultureInfo.InvariantCulture));
    }

    // SequentialAssignTests
    [ConformanceFact]
    public void ADerivedClassGetsItsNumbersInOrder()
    {
        var model = Model();
        var seed = Write(model);
        using (var space = Open(model))
        {
            var second = space.CreateObject<HvInvoice>();
            second.Number = "I-2";
            var third = space.CreateObject<HvInvoice>();
            third.Number = "I-3";
            space.CommitChanges();
            Assert.Equal((2L, 3L), (second.Serial, third.Serial));
        }
        Assert.Equal(1L, Number("HvDocument", "Serial", seed.Invoice));
        Assert.Null(Value("HvDocument", "Serial", seed.Document) is DBNull ? null : Value("HvDocument", "Serial", seed.Document));
        Assert.Null(Value("HvDocument", "Serial", seed.Credit) is DBNull ? null : Value("HvDocument", "Serial", seed.Credit));
        using var again = Open(model);
        Assert.Equal([1L, 2L, 3L], again.Query<HvInvoice>().OrderBy(i => i.Serial).Select(i => i.Serial).ToList());
    }
}
