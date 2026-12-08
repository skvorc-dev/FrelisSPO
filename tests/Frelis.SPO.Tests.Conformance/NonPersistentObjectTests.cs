using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>A class that is never stored (card P1.F5b.4, D-82): it has an <c>Id</c>, tracking and hooks like an entity.</summary>
[SpoNonPersistent]
public partial class NpNote : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); } = "";
    [SpoField(2), SpoAssociation("NpNote-Invoice")] public partial NcInvoice? Invoice { get; set; }

    protected override void OnSaving(SpoSavingContext save)
    {
        NcScript.Trace.Add($"np-saving:{Text}:{save.IsNew}");
        if (Text == "reject")
            save.Reject("NP-NO", "Not allowed.");
    }

    protected override void OnSaved() => NcScript.Trace.Add($"np-saved:{Text}");

    protected override void OnDeleting(SpoDeletingContext delete) => NcScript.Trace.Add($"np-deleting:{Text}");

    protected override void OnDeleted() => NcScript.Trace.Add($"np-deleted:{Text}");
}

public sealed class NonPersistentModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [NcInvoice.SpoMetadata, NcLine.SpoMetadata, NcAudit.SpoMetadata, NpNote.SpoMetadata];
}

/// <summary>
/// <c>[SpoNonPersistent]</c> classes in a commit (card P1.F5b.4): the saving passes and the hooks behind the commit run, and nothing is
/// written, locked or numbered for them. They are not in the schema, the snapshot, the commit result or the <c>Committed</c> lists.
/// </summary>
public abstract class NonPersistentObjectTests : ConformanceTests
{
    private readonly List<string> _statements = [];

    protected NonPersistentObjectTests(ProviderFixture fixture) : base(fixture) => NcScript.Reset();

    private SpoModel Model() => new SpoModelBuilder().AddModule<NonPersistentModule>().Build(CommitFaultProvider.Wrap(
        NewProvider(),
        onQuery: query => _statements.Add("query " + query.Table.Name),
        onBegin: () => _statements.Add("begin"),
        onWrite: write => _statements.Add("write " + write)));

    private bool NamesTheNote() => _statements.Any(s => s.Contains("npnote", StringComparison.OrdinalIgnoreCase));

    private static string CodeOf(Action call) => Assert.Throws<SpoObjectSpaceException>(call).Code;

    [ConformanceFact]
    public void CreateChangeCommitAndDeleteRunHooksAndSendNoStatementForTheObject()
    {
        var model = Model();
        using var space = Open(model);
        var committed = new List<SPOLiteObject>();
        space.Committed += (_, e) => committed.AddRange([.. e.Inserted, .. e.Updated, .. e.Deleted]);
        var invoice = space.CreateObject<NcInvoice>();
        invoice.Number = "A-1";
        var note = space.CreateObject<NpNote>();
        (note.Text, note.Invoice) = ("first", invoice);
        Assert.Contains(note, space.ModifiedObjects);
        _statements.Clear();

        var result = space.CommitChanges();

        Assert.Same(invoice, Assert.Single(result.Inserted));
        Assert.Equal(1, result.Count);
        Assert.Contains(_statements, s => s.StartsWith("write", StringComparison.Ordinal));
        Assert.False(NamesTheNote());
        Assert.Contains("np-saving:first:True", NcScript.Trace);
        Assert.Contains("np-saved:first", NcScript.Trace);
        Assert.False(space.IsModified);
        Assert.DoesNotContain(note, committed);

        // A change after the commit: the hooks run again, and no transaction is opened at all.
        _statements.Clear();
        note.Text = "second";
        Assert.True(space.IsModified);
        Assert.Contains(note, space.ModifiedObjects);
        var second = space.CommitChanges();

        Assert.Equal(0, second.Count);
        Assert.Empty(_statements);
        Assert.Contains("np-saving:second:False", NcScript.Trace);
        Assert.Contains("np-saved:second", NcScript.Trace);
        Assert.False(space.IsModified);

        // A delete: both hooks run, the object leaves the ObjectSpace, and nothing is written.
        space.Delete(note);
        var third = space.CommitChanges();

        Assert.Equal(0, third.Count);
        Assert.Empty(_statements);
        Assert.Contains("np-deleting:second", NcScript.Trace);
        Assert.Contains("np-deleted:second", NcScript.Trace);
        Assert.Null(space.GetObjectByKey<NpNote>(note.Id));
        Assert.DoesNotContain(note, committed);
        Assert.False(space.IsModified);
    }

    [ConformanceFact]
    public void ANewObjectDeletedBeforeTheCommitIsForgottenWithoutAHook()
    {
        using var space = Open(Model());
        var note = space.CreateObject<NpNote>();
        note.Text = "gone";

        space.Delete(note);
        space.CommitChanges();

        Assert.DoesNotContain(NcScript.Trace, line => line.StartsWith("np-", StringComparison.Ordinal));
        Assert.Null(space.GetObjectByKey<NpNote>(note.Id));
    }

    [ConformanceFact]
    public void ARejectionOfItsSavingHookStopsTheWholeCommit()
    {
        using var space = Open(Model());
        var invoice = space.CreateObject<NcInvoice>();
        invoice.Number = "A-1";
        var note = space.CreateObject<NpNote>();
        note.Text = "reject";
        _statements.Clear();

        var error = Assert.Throws<SpoCommitRejectedException>(() => space.CommitChanges());

        Assert.Contains(error.Rejections, rejection => rejection.Code == "NP-NO");
        Assert.DoesNotContain(_statements, s => s.StartsWith("write", StringComparison.Ordinal));
        Assert.True(space.IsModified);
        Assert.Contains(note, space.ModifiedObjects);
    }

    [ConformanceFact]
    public void QueryAndFindObjectOnTheTypeAreTypedErrorsAndSendNothing()
    {
        using var space = Open(Model());
        _statements.Clear();

        Assert.Equal("SPO1318", CodeOf(() => space.Query<NpNote>()));
        Assert.Equal("SPO1318", CodeOf(() => space.FindObject<NpNote>(n => n.Text == "x")));
        Assert.Empty(_statements);
    }

    [ConformanceFact]
    public void GetObjectByKeyFindsOnlyAnObjectAlreadyInTheObjectSpace()
    {
        var model = Model();
        using var space = Open(model);
        var note = space.CreateObject<NpNote>();
        note.Text = "held";
        space.CommitChanges();
        _statements.Clear();

        Assert.Same(note, space.GetObjectByKey<NpNote>(note.Id));
        Assert.Null(space.GetObjectByKey<NpNote>(Guid.NewGuid()));
        using var other = Open(model);
        Assert.Null(other.GetObjectByKey<NpNote>(note.Id));
        Assert.Empty(_statements);
    }

    [ConformanceFact]
    public void ReloadObjectIsTheTypedErrorBecauseNothingIsStored()
    {
        using var space = Open(Model());
        var note = space.CreateObject<NpNote>();
        note.Text = "held";
        space.CommitChanges();

        Assert.Equal("SPO1318", CodeOf(() => space.ReloadObject(note)));
        Assert.Equal("held", note.Text);
    }

    [ConformanceFact]
    public void RefreshAndRollbackLeaveACommittedObjectAsItWasKept()
    {
        using var space = Open(Model());
        var note = space.CreateObject<NpNote>();
        note.Text = "held";
        space.CommitChanges();
        note.Text = "edited";

        space.Refresh();

        Assert.Same(note, space.GetObjectByKey<NpNote>(note.Id));
        Assert.Equal("edited", note.Text);
        space.Rollback();
        Assert.Equal("held", note.Text);
        Assert.False(space.IsModified);
    }

    [ConformanceFact]
    public void AReferenceToAPersistentObjectStoresNothingAndBlocksNeitherItsIdNorItsDelete()
    {
        var model = Model();
        using var space = Open(model);
        var invoice = space.CreateObject<NcInvoice>();
        invoice.Number = "A-1";
        var note = space.CreateObject<NpNote>();
        (note.Text, note.Invoice) = ("pointing", invoice);

        // The Id of a new object may still change while a non-persistent object points at it, and the reference follows.
        var id = Guid.CreateVersion7();
        invoice.ChangeId(id);
        space.CommitChanges();

        Assert.Equal(id, invoice.Id);
        Assert.Same(invoice, note.Invoice);
        Assert.False(NamesTheNote());

        // A delete is not held back by a reference that no database holds.
        space.Delete(invoice);
        space.CommitChanges();

        Assert.Null(space.GetObjectByKey<NcInvoice>(id));
        Assert.False(NamesTheNote());
    }

    [ConformanceFact]
    public void TheClassIsInNoTableSnapshotOrEntityList()
    {
        var model = Model();
        using (Open(model))
        {
        }

        Assert.DoesNotContain(model.Entities, e => e.ClrName.EndsWith("NpNote", StringComparison.Ordinal));
        Assert.Contains(model.NonPersistentEntities, e => e.ClrName.EndsWith("NpNote", StringComparison.Ordinal));
        Assert.DoesNotContain(model.Snapshot.Entities, e => e.Table.Contains("npnote", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain("NpNote", model.ExportSchemaSnapshot(), StringComparison.OrdinalIgnoreCase);
        Assert.False(NamesTheNote());
    }

    [ConformanceFact]
    public void ANestedObjectSpaceMergesTheObjectAndOnlyTheRootRunsTheRestOfTheCommit()
    {
        using var parent = Open(Model());
        using var child = parent.CreateNestedObjectSpace();
        var note = child.CreateObject<NpNote>();
        note.Text = "dialog";
        child.CommitChanges();
        _statements.Clear();

        var held = parent.GetObjectByKey<NpNote>(note.Id);
        Assert.NotNull(held);
        Assert.Equal("dialog", held!.Text);
        parent.CommitChanges();

        Assert.Empty(_statements);
        Assert.Contains("np-saved:dialog", NcScript.Trace);
        Assert.False(parent.IsModified);
    }
}
