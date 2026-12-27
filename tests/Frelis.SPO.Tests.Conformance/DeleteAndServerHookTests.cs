using System.Globalization;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>What the hooks of one test do, and the trace of the hooks that ran. It flows with the test, so tests can run in parallel.</summary>
public sealed class DhHooks
{
    public List<string> Trace { get; } = [];

    public Action<SPOLiteObject, SpoSavingContext>? Saving { get; set; }

    public Action<SPOLiteObject, SpoDeletingContext>? Deleting { get; set; }

    public Action<SPOLiteObject, SpoSavingContext>? Server { get; set; }
}

public static class DhScript
{
    private static readonly AsyncLocal<DhHooks?> Current = new();

    /// <summary>The script of the running test; a test reads it before its first commit, so it is created in the test's own flow.</summary>
    public static DhHooks Now => Current.Value ??= new DhHooks();

    public static void Saving(SPOLiteObject entity, string name, SpoSavingContext save)
    {
        Now.Trace.Add("saving " + name);
        Now.Saving?.Invoke(entity, save);
    }

    public static void Deleting(SPOLiteObject entity, string name, SpoDeletingContext delete)
    {
        Now.Trace.Add($"deleting {name} soft={delete.IsSoftDelete}");
        Now.Deleting?.Invoke(entity, delete);
    }

    public static void Server(SPOLiteObject entity, string name, SpoSavingContext save)
    {
        Now.Trace.Add("server " + name);
        Now.Server?.Invoke(entity, save);
    }
}

// Soft delete and a version: a delete is an UPDATE that marks the row.
[SpoEntity("a7c1e2f3-4b5d-4e6f-8a9b-0c1d2e3f4001")]
public partial class DhDoc : SPOBaseObject
{
    [SpoField(1)] public string Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); } = "";
    [SpoField(2)] public int Total { get => field; set => SetPropertyValue(nameof(Total), ref field, value); }
    [SpoField(3)] public string Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); } = "";

    protected override void OnSaving(SpoSavingContext save) => DhScript.Saving(this, Number, save);

    protected override void OnDeleting(SpoDeletingContext delete) => DhScript.Deleting(this, Number, delete);

    protected override void OnSavingServer(SpoSavingContext save) => DhScript.Server(this, Number, save);
}

// No soft delete: a delete removes the row.
[SpoEntity("a7c1e2f3-4b5d-4e6f-8a9b-0c1d2e3f4002")]
public partial class DhItem : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = "";
    [SpoField(2)] public int Amount { get => field; set => SetPropertyValue(nameof(Amount), ref field, value); }

    protected override void OnSaving(SpoSavingContext save) => DhScript.Saving(this, Label, save);

    protected override void OnDeleting(SpoDeletingContext delete) => DhScript.Deleting(this, Label, delete);

    protected override void OnSavingServer(SpoSavingContext save) => DhScript.Server(this, Label, save);
}

// Both forms of both hooks: the commit calls the one that matches it.
[SpoEntity("a7c1e2f3-4b5d-4e6f-8a9b-0c1d2e3f4003")]
public partial class DhBoth : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Via { get => field; set => SetPropertyValue(nameof(Via), ref field, value); } = "";

    protected override void OnSavingServer(SpoSavingContext save) => Via = "sync";

    protected override async ValueTask OnSavingServerAsync(SpoSavingContext save)
    {
        await Task.Yield();
        Via = "async";
    }

    protected override void OnDeleting(SpoDeletingContext delete) => DhScript.Now.Trace.Add("deleting sync");

    protected override async ValueTask OnDeletingAsync(SpoDeletingContext delete)
    {
        await Task.Yield();
        DhScript.Now.Trace.Add("deleting async");
    }
}

// Only the async forms, which a sync commit cannot call (the build warns with SPO0044; that is the case under test).
#pragma warning disable SPO0044
[SpoEntity("a7c1e2f3-4b5d-4e6f-8a9b-0c1d2e3f4004")]
public partial class DhAsyncDelete : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = "";

    protected override async ValueTask OnDeletingAsync(SpoDeletingContext delete)
    {
        await Task.Yield();
        DhScript.Now.Trace.Add("deleting async " + Label);
    }
}

[SpoEntity("a7c1e2f3-4b5d-4e6f-8a9b-0c1d2e3f4005")]
public partial class DhAsyncServer : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Via { get => field; set => SetPropertyValue(nameof(Via), ref field, value); } = "";

    protected override async ValueTask OnSavingServerAsync(SpoSavingContext save)
    {
        await Task.Yield();
        Via = "async";
    }
}
#pragma warning restore SPO0044

// A parent with a collection, for Load from a hook.
[SpoEntity("a7c1e2f3-4b5d-4e6f-8a9b-0c1d2e3f4006")]
public partial class DhFolder : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoAssociation("DhNote-Folder")] public partial SpoCollection<DhNote> Notes { get; }

    protected override void OnSaving(SpoSavingContext save) => DhScript.Saving(this, Name, save);

    protected override void OnSavingServer(SpoSavingContext save) => DhScript.Server(this, Name, save);
}

[SpoEntity("a7c1e2f3-4b5d-4e6f-8a9b-0c1d2e3f4007")]
public partial class DhNote : SPOLiteObject<Guid>
{
    [SpoField(2)] public string Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); } = "";

    [SpoField(1), SpoAssociation("DhNote-Folder")] public partial DhFolder? Folder { get; set; }

    [SpoKeyOf(nameof(Folder))] public partial Guid? FolderId { get; }
}

public sealed class DhModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
        [DhDoc.SpoMetadata, DhItem.SpoMetadata, DhBoth.SpoMetadata, DhAsyncDelete.SpoMetadata, DhAsyncServer.SpoMetadata, DhFolder.SpoMetadata, DhNote.SpoMetadata];
}

// As hand-written metadata is: no row code and no hook mask.
public sealed class MasklessDhModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => new DhModule().Entities.Select(m =>
        new EntityMetadata(m.Id, m.ClrName, m.Properties, m.CreateInstance, m.TableName, m.BaseObject, m.TablePrefix) { Associations = m.Associations });
}

/// <summary>
/// The delete hooks, the server hook, the calls a hook may make on its ObjectSpace and the state after a failed commit (D-78, D-123, card
/// P1.F4.4). "begin" in the trace is the start of the commit's transaction.
/// </summary>
public abstract class DeleteAndServerHookTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly bool remote = fixture.IsRemote;

    // A whole-second clock: the provider wrapper below hides the provider's own timestamp resolution from the model.
    private readonly FakeTime _time = new(new DateTimeOffset(2026, 11, 11, 14, 0, 0, TimeSpan.Zero));

    private static DhHooks Script => DhScript.Now;

    private static List<string> Trace => Script.Trace;

    private SpoModel Model(Action<SpoQuery>? onQuery = null)
    {
        var script = Script; // created here, in the test's own flow: the commit runs as an async method even when it is called sync
        var builder = new SpoModelBuilder().AddModule<DhModule>().UseTimeProvider(_time);
        return builder.Build(new CommitFaultProvider(NewProvider(), onBegin: () => script.Trace.Add("begin"), onQuery: onQuery));
    }

    private (Guid Doc, Guid Item) Seed(SpoModel model)
    {
        using var space = model.OpenObjectSpace(Db);
        var doc = space.CreateObject<DhDoc>();
        doc.Number = "D-1";
        doc.Total = 10;
        var item = space.CreateObject<DhItem>();
        item.Label = "i-1";
        item.Amount = 3;
        space.CommitChanges();
        Trace.Clear();
        return (doc.Id, item.Id);
    }

    private static async Task Commit(ISpoObjectSpace space, bool async)
    {
        if (async)
            await space.CommitChangesAsync(CancellationToken.None);
        else
            space.CommitChanges();
    }

    private long Count(string table) => Convert.ToInt64(Db.Scalar($"SELECT count(*) FROM \"{table}\""), CultureInfo.InvariantCulture);

    private long Number(string sql) => Convert.ToInt64(Db.Scalar(sql), CultureInfo.InvariantCulture);

    private bool DocIsDeleted() => Db.ToBoolean(Db.Scalar("SELECT \"IsDeleted\" FROM \"DhDoc\" WHERE \"Number\" = 'D-1'")!);

    private List<string> ItemLabels() => [.. Db.Rows("SELECT \"Label\" FROM \"DhItem\"").Select(r => (string)r[0]!).Order(StringComparer.Ordinal)];

    private static List<string> Before(string marker) => [.. Trace.Take(Trace.IndexOf(marker)).Order(StringComparer.Ordinal)];

    private static List<string> After(string marker) => [.. Trace.Skip(Trace.IndexOf(marker) + 1).Order(StringComparer.Ordinal)];

    // ---- OnDeleting ----

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OnDeletingRunsOnceForASoftAndAHardDeleteBeforeTheTransaction(bool async)
    {
        var model = Model();
        var (docId, itemId) = Seed(model);
        using var space = model.OpenObjectSpace(Db);
        space.Delete(space.GetObjectByKey<DhDoc>(docId)!);
        space.Delete(space.GetObjectByKey<DhItem>(itemId)!);
        Assert.Empty(Trace); // Delete only marks; the commit runs the hook

        await Commit(space, async);

        Assert.Equal(["deleting D-1 soft=True", "deleting i-1 soft=False"], Before("begin"));
        Assert.Empty(After("begin"));
        Assert.True(DocIsDeleted());
        Assert.Equal(0L, Count("DhItem"));
    }

    [ConformanceFact]
    public void ANewObjectDeletedBeforeItsFirstCommitGetsNoHook()
    {
        var model = Model();
        using var space = model.OpenObjectSpace(Db);
        var dhDoc = space.CreateObject<DhDoc>();
        dhDoc.Number = "never";
        space.Delete(dhDoc);
        var dhItem = space.CreateObject<DhItem>();
        dhItem.Label = "never";
        space.Delete(dhItem);

        space.CommitChanges();

        Assert.Empty(Trace); // nothing to write: no transaction (D-80)
        Assert.Equal(0L, Count("DhDoc") + Count("DhItem"));
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnUnchangedObjectAndARealDeleteGetOnDeletingOnly(bool async)
    {
        var model = Model();
        var (docId, itemId) = Seed(model);
        using var space = model.OpenObjectSpace(Db);
        var doc = space.GetObjectByKey<DhDoc>(docId)!;
        var item = space.GetObjectByKey<DhItem>(itemId)!;
        // A real delete writes no value, so a save rule does not look at the change.
        item.Amount = -5;
        Script.Saving = (_, save) => save.Reject("RULE", "A save rule.");
        space.Delete(doc);
        space.Delete(item);

        await Commit(space, async);

        Assert.DoesNotContain(Trace, line => line.StartsWith("saving", StringComparison.Ordinal) || line.StartsWith("server", StringComparison.Ordinal));
        Assert.True(DocIsDeleted());
        Assert.Equal(0L, Count("DhItem"));
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ASoftDeleteThatSavesChangedValuesPassesTheSaveRulesFirst(bool async)
    {
        var model = Model();
        var (docId, _) = Seed(model);
        using var space = model.OpenObjectSpace(Db);
        var doc = space.GetObjectByKey<DhDoc>(docId)!;
        var total = doc.Total;
        Script.Saving = (entity, save) =>
        {
            if (entity is DhDoc { Total: < 0 })
                save.Reject("TOTAL", "The total must not be negative.", nameof(DhDoc.Total));
        };
        doc.Total = -999;
        space.Delete(doc);

        var refused = await Assert.ThrowsAsync<SpoCommitRejectedException>(() => Commit(space, async));

        var rejection = Assert.Single(refused.Rejections);
        Assert.Equal("TOTAL", rejection.Code);
        Assert.Equal(nameof(DhDoc.Total), rejection.PropertyName);
        Assert.False(DocIsDeleted());
        Assert.Equal((long)total, Number("SELECT \"Total\" FROM \"DhDoc\""));

        // The changes undone, the delete is free of the rule.
        space.Rollback();
        Assert.Equal(total, doc.Total);
        space.Delete(doc);
        await Commit(space, async);
        Assert.True(DocIsDeleted());
        Assert.Equal((long)total, Number("SELECT \"Total\" FROM \"DhDoc\""));
    }

    [ConformanceFact]
    public void ASoftDeleteWithValidChangesGetsOnSavingThenOnDeletingThenOnSavingServer()
    {
        var model = Model();
        var (docId, _) = Seed(model);
        using var space = model.OpenObjectSpace(Db);
        var doc = space.GetObjectByKey<DhDoc>(docId)!;
        doc.Note = "changed first";
        space.Delete(doc);
        Trace.Clear();

        space.CommitChanges();

        Assert.Equal("changed first", Db.Scalar("SELECT \"Note\" FROM \"DhDoc\""));
        Assert.True(DocIsDeleted());
        Assert.StartsWith("saving", Trace[0], StringComparison.Ordinal);
        Assert.StartsWith("deleting", Trace[1], StringComparison.Ordinal);
        Assert.Single(Trace, line => line.StartsWith("saving", StringComparison.Ordinal));
        if (!remote)
            Assert.StartsWith("server", Trace[^1], StringComparison.Ordinal);
    }

    [ConformanceFact]
    public void AServerRuleRefusesASoftDeleteThatSavesAForbiddenValue()
    {
        Db.ServerSharesTheTestFlow = true;
        var model = Model();
        var (docId, _) = Seed(model);
        using var space = model.OpenObjectSpace(Db);
        var doc = space.GetObjectByKey<DhDoc>(docId)!;
        Script.Server = (entity, save) =>
        {
            if (entity is DhDoc { Total: < 0 })
                save.Reject("TOTAL", "The total must not be negative.");
        };
        doc.Total = -1;
        space.Delete(doc);

        var rejection = Assert.Single(Assert.Throws<SpoCommitRejectedException>(() => space.CommitChanges()).Rejections);
        if (!remote) // a server does not send the code of an application's rule
            Assert.Equal("TOTAL", rejection.Code);
        Assert.False(DocIsDeleted());
    }

    [ConformanceFact]
    public void WhatOnDeletingSetsAsksForNoSaveRuleAlsoOnASecondTryAndFromAChild()
    {
        Db.ServerSharesTheTestFlow = true;
        var model = Model();
        var (docId, _) = Seed(model);
        using var space = model.OpenObjectSpace(Db);
        Script.Saving = (_, save) => save.Reject("RULE", "A save rule.");
        Script.Server = (_, save) => save.Reject("RULE", "A save rule.");
        var stop = true;
        Script.Deleting = (entity, delete) =>
        {
            ((DhDoc)entity).Note = "reason";
            if (stop)
                delete.Reject("STOP", "Not yet.");
        };
        using (var child = space.CreateNestedObjectSpace())
        {
            stop = false;
            child.Delete(child.GetObjectByKey<DhDoc>(docId)!);
            child.CommitChanges();
        }
        stop = true;
        Assert.Equal("STOP", Assert.Single(Assert.Throws<SpoCommitRejectedException>(() => space.CommitChanges()).Rejections).Code);
        stop = false;

        space.CommitChanges();

        Assert.True(DocIsDeleted());
        Assert.Equal("reason", Db.Scalar("SELECT \"Note\" FROM \"DhDoc\""));
    }

    [ConformanceFact]
    public void WhatOnDeletingChangesOnItsOwnObjectIsInTheSoftDeletedRow()
    {
        Db.ServerSharesTheTestFlow = true; // in remote mode the server's copies of the hooks run under this test's script
        var model = Model();
        var (docId, itemId) = Seed(model);
        using var space = model.OpenObjectSpace(Db);
        Script.Deleting = (entity, delete) =>
        {
            if (entity is DhDoc doc)
                doc.Note = "cancelled, soft=" + delete.IsSoftDelete;
            else if (entity is DhItem item)
                item.Label = "dropped with the row";
        };
        space.Delete(space.GetObjectByKey<DhDoc>(docId)!);
        space.Delete(space.GetObjectByKey<DhItem>(itemId)!);

        space.CommitChanges();

        Assert.Equal("cancelled, soft=True", Db.Scalar("SELECT \"Note\" FROM \"DhDoc\""));
        Assert.True(DocIsDeleted());
        Assert.Equal(2L, Number("SELECT \"Version\" FROM \"DhDoc\""));
        Assert.Equal(0L, Count("DhItem"));
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WhatOnDeletingChangesOnAnotherObjectRunsThatObjectsOnSaving(bool async)
    {
        var model = Model();
        var (docId, itemId) = Seed(model);
        using var space = model.OpenObjectSpace(Db);
        var doc = space.GetObjectByKey<DhDoc>(docId)!;
        Script.Deleting = (entity, _) =>
        {
            if (entity is DhItem item)
                doc.Total -= item.Amount;
        };
        space.Delete(space.GetObjectByKey<DhItem>(itemId)!);

        await Commit(space, async);

        // The document was not changed before the commit: the delete hook made it part of it, with both of its hooks.
        Assert.Equal(["deleting i-1 soft=False", "saving D-1", "begin", "server D-1"], Trace);
        Assert.Equal(7L, Number("SELECT \"Total\" FROM \"DhDoc\""));
        Assert.Equal(0L, Count("DhItem"));
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AQueuedDeleteChangedByAnotherHookSavesBeforeDeleting(bool async)
    {
        var model = Model();
        var (docId, itemId) = Seed(model);
        using var space = model.OpenObjectSpace(Db);
        var item = space.GetObjectByKey<DhItem>(itemId)!;
        var doc = space.GetObjectByKey<DhDoc>(docId)!;
        Script.Deleting = (entity, _) =>
        {
            if (ReferenceEquals(entity, item))
                doc.Total -= item.Amount;
        };
        space.Delete(item);
        space.Delete(doc);

        await Commit(space, async);

        var saving = Trace.IndexOf("saving D-1");
        Assert.True(saving >= 0);
        Assert.True(saving < Trace.IndexOf("deleting D-1 soft=True"));
        Assert.Equal(7L, Number("SELECT \"Total\" FROM \"DhDoc\""));
        Assert.True(DocIsDeleted());
    }

    [ConformanceFact]
    public void AThrowingDeleteHookKeepsItsOwnChangesExemptOnRetry()
    {
        Db.ServerSharesTheTestFlow = true;
        var model = Model();
        var (docId, _) = Seed(model);
        using var space = model.OpenObjectSpace(Db);
        var doc = space.GetObjectByKey<DhDoc>(docId)!;
        var fail = true;
        Script.Deleting = (entity, _) =>
        {
            ((DhDoc)entity).Note = "delete note";
            if (fail)
                throw new InvalidOperationException("delete failed");
        };
        Script.Saving = (_, save) => save.Reject("RULE", "A save rule.");
        space.Delete(doc);

        Assert.Throws<InvalidOperationException>(space.CommitChanges);
        Assert.Equal("delete note", doc.Note);
        fail = false;
        space.CommitChanges();

        Assert.True(DocIsDeleted());
        Assert.Equal("delete note", Db.Scalar("SELECT \"Note\" FROM \"DhDoc\""));
    }

    [ConformanceFact]
    public void AnEditAfterADeclinedSoftDeleteIsSavedOnRetry()
    {
        Db.ServerSharesTheTestFlow = true;
        var model = Model();
        var (docId, _) = Seed(model);
        using var space = model.OpenObjectSpace(Db);
        var doc = space.GetObjectByKey<DhDoc>(docId)!;
        var reject = true;
        Script.Deleting = (entity, delete) =>
        {
            ((DhDoc)entity).Note = "delete note";
            if (reject)
                delete.Reject("WAIT", "Try later.");
        };
        space.Delete(doc);
        Assert.Throws<SpoCommitRejectedException>(space.CommitChanges);

        doc.Total = 7;
        reject = false;
        space.CommitChanges();

        Assert.Equal(7L, Number("SELECT \"Total\" FROM \"DhDoc\""));
        Assert.True(DocIsDeleted());
    }

    [ConformanceFact]
    public void ASavingAndADeletingRejectionComeTogetherAndNothingIsWritten()
    {
        var model = Model();
        var (docId, itemId) = Seed(model);
        using var space = model.OpenObjectSpace(Db);
        var doc = space.GetObjectByKey<DhDoc>(docId)!;
        var item = space.GetObjectByKey<DhItem>(itemId)!;
        item.Amount = -1;
        space.Delete(doc);
        Script.Deleting = (_, delete) => delete.Reject("LOCKED", "The document is locked.");
        Script.Saving = (entity, save) =>
        {
            if (entity is DhItem { Amount: < 0 })
                save.Reject("NEGATIVE", "An amount cannot be negative.");
        };

        var error = Assert.Throws<SpoCommitRejectedException>(space.CommitChanges);

        Assert.Equal("SPO1081", error.Code);
        Assert.Equal(["LOCKED", "NEGATIVE"], error.Rejections.Select(r => r.Code));
        Assert.Same(doc, error.Rejections[0].Entity);
        Assert.Equal(new SpoKeyValue(docId), error.Rejections[0].Key);
        Assert.Same(item, error.Rejections[1].Entity);
        // Every hook of the pass ran, and no transaction was started.
        Assert.Equal(["deleting D-1 soft=True", "saving i-1"], Trace);
        Assert.False(DocIsDeleted());
        Assert.Equal(3L, Number("SELECT \"Amount\" FROM \"DhItem\""));
        // The tracking state is as it was: the delete is still pending, the change still tracked.
        Assert.Null(space.GetObjectByKey<DhDoc>(docId));
        Assert.Equal(-1, item.Amount);

        Script.Deleting = null;
        item.Amount = 5;
        Trace.Clear();
        space.CommitChanges();

        Assert.Equal(["deleting D-1 soft=True", "saving i-1", "begin", "server i-1"], Trace);
        Assert.True(DocIsDeleted());
        Assert.Equal(2L, Number("SELECT \"Version\" FROM \"DhDoc\""));
        Assert.Equal(5L, Number("SELECT \"Amount\" FROM \"DhItem\""));
    }

    [ConformanceFact]
    public void AnExceptionFromOnDeletingEndsTheCommitAndTheDeleteStaysPending()
    {
        var model = Model();
        var (docId, _) = Seed(model);
        using var space = model.OpenObjectSpace(Db);
        space.Delete(space.GetObjectByKey<DhDoc>(docId)!);
        Script.Deleting = (_, _) => throw new InvalidOperationException("the delete rule failed");

        var error = Assert.Throws<InvalidOperationException>(space.CommitChanges);

        Assert.Equal("the delete rule failed", error.Message);
        Assert.DoesNotContain("begin", Trace);
        Assert.False(DocIsDeleted());
        Assert.Null(space.GetObjectByKey<DhDoc>(docId));

        Script.Deleting = null;
        space.CommitChanges();
        Assert.True(DocIsDeleted());
    }

    [ConformanceFact]
    public async Task AnAsyncOnlyOnDeletingIsRefusedByASyncCommitBeforeAnyHookRuns()
    {
        var model = Model();
        var (docId, _) = Seed(model);
        Guid id;
        using (var seed = model.OpenObjectSpace(Db))
        {
            var dhAsyncDelete = seed.CreateObject<DhAsyncDelete>();
            dhAsyncDelete.Label = "a";
            id = dhAsyncDelete.Id;
            seed.CommitChanges();
            Trace.Clear();
        }

        using var space = model.OpenObjectSpace(Db);
        space.Delete(space.GetObjectByKey<DhDoc>(docId)!);
        space.Delete(space.GetObjectByKey<DhAsyncDelete>(id)!);

        var error = Assert.Throws<SpoObjectSpaceException>(space.CommitChanges);

        Assert.Equal("SPO1082", error.Code);
        Assert.Contains("OnDeleting", error.Message, StringComparison.Ordinal);
        Assert.Empty(Trace); // not even the document's hook, and no transaction
        Assert.Equal(1L, Count("DhAsyncDelete"));
        Assert.False(DocIsDeleted());

        await space.CommitChangesAsync(CancellationToken.None);

        Assert.Equal(["deleting D-1 soft=True", "deleting async a"], Before("begin"));
        Assert.Equal(0L, Count("DhAsyncDelete"));
        Assert.True(DocIsDeleted());
    }

    // ---- OnSavingServer ----

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OnSavingServerRunsOnceInsideTheTransactionBehindEveryOnSaving(bool async)
    {
        var model = Model();
        using var space = model.OpenObjectSpace(Db);
        var doc = space.CreateObject<DhDoc>();
        doc.Number = "A";
        space.CreateObject<DhItem>().Label = "b";
        Script.Server = (entity, save) =>
        {
            if (entity is DhDoc own)
                own.Note = "posted, new=" + save.IsNew;
        };

        await Commit(space, async);

        Assert.Equal(["saving A", "saving b"], Before("begin"));
        Assert.Equal(["server A", "server b"], After("begin"));
        Assert.Equal("posted, new=True", Db.Scalar("SELECT \"Note\" FROM \"DhDoc\""));

        // An update: only the changed object, once; its own change in the hook is saved with it.
        Trace.Clear();
        doc.Total = 5;
        await Commit(space, async);

        Assert.Equal(["saving A", "begin", "server A"], Trace);
        Assert.Equal("posted, new=False", Db.Scalar("SELECT \"Note\" FROM \"DhDoc\""));
        Assert.Equal(2L, Number("SELECT \"Version\" FROM \"DhDoc\""));

        // Nothing changed: no hook, and no transaction (D-80).
        Trace.Clear();
        await Commit(space, async);
        Assert.Empty(Trace);
    }

    [ConformanceTheory]
    [InlineData(false, "sync")]
    [InlineData(true, "async")]
    public async Task TheCommitCallsTheFormThatMatchesIt(bool async, string form)
    {
        var model = Model();
        using var space = model.OpenObjectSpace(Db);
        var both = space.CreateObject<DhBoth>();

        await Commit(space, async);
        Assert.Equal(form, Db.Scalar("SELECT \"Via\" FROM \"DhBoth\""));

        Trace.Clear();
        space.Delete(both);
        await Commit(space, async);
        Assert.Equal(["deleting " + form, "begin"], Trace);
        Assert.Equal(0L, Count("DhBoth"));
    }

    [ConformanceFact]
    public void AServerRejectionRollsBackAfterEveryServerHookRanAndKeepsTheTrackingState()
    {
        var model = Model();
        using var space = model.OpenObjectSpace(Db);
        space.CreateObject<DhDoc>().Number = "A";
        space.CreateObject<DhDoc>().Number = "B";
        Script.Server = (entity, save) =>
        {
            if (entity is DhDoc { Number: "A" })
                save.Reject("PERIOD", "The period is closed.");
        };

        var error = Assert.Throws<SpoCommitRejectedException>(space.CommitChanges);

        Assert.Equal(["PERIOD"], error.Rejections.Select(r => r.Code));
        Assert.Equal(["server A", "server B"], After("begin"));
        Assert.Equal(0L, Count("DhDoc"));

        // Still new: the retried commit inserts each row once, with the first version.
        Script.Server = null;
        space.CommitChanges();
        Assert.Equal(2L, Count("DhDoc"));
        Assert.Equal(2L, Number("SELECT sum(\"Version\") FROM \"DhDoc\""));
    }

    [ConformanceFact]
    public void AnExceptionFromOnSavingServerRollsBack()
    {
        var model = Model();
        var (docId, _) = Seed(model);
        using var space = model.OpenObjectSpace(Db);
        var doc = space.GetObjectByKey<DhDoc>(docId)!;
        doc.Total = 99;
        space.CreateObject<DhItem>().Label = "new";
        Script.Server = (_, _) => throw new InvalidOperationException("the server rule failed");

        var error = Assert.Throws<InvalidOperationException>(space.CommitChanges);

        Assert.Equal("the server rule failed", error.Message);
        Assert.Contains("begin", Trace);
        Assert.Equal(10L, Number("SELECT \"Total\" FROM \"DhDoc\""));
        Assert.Equal(["i-1"], ItemLabels());
        Assert.Equal(99, doc.Total);

        Script.Server = null;
        space.CommitChanges();
        Assert.Equal(99L, Number("SELECT \"Total\" FROM \"DhDoc\""));
        Assert.Equal(2L, Number("SELECT \"Version\" FROM \"DhDoc\""));
        Assert.Equal(["i-1", "new"], ItemLabels());
    }

    // Card P1.F26.41: the remote form is RemoteServerHookTests.AServerHookThatCreatesAnObjectIsSpo1225OfSpo1085WritesNothingAndTheTrackingStateStays.
    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AServerHookThatCreatesAnObjectFailsClosedAndTheTrackingStateStays(bool async)
    {
        var model = Model();
        var (docId, _) = Seed(model);
        using var space = model.OpenObjectSpace(Db);
        var doc = space.GetObjectByKey<DhDoc>(docId)!;
        doc.Total = 20;
        var item = space.CreateObject<DhItem>();
        item.Label = "new";
        Script.Server = (entity, save) =>
        {
            if (entity is DhDoc)
                save.Space.CreateObject<DhItem>().Label = "made by the server";
        };

        var error = await Assert.ThrowsAsync<SpoObjectSpaceException>(() => Commit(space, async));

        Assert.Equal("SPO1085", error.Code);
        Assert.Contains("CreateObject", error.Message, StringComparison.Ordinal);
        Assert.Contains("OnSavingServer", error.Message, StringComparison.Ordinal);
        Assert.Contains("begin", Trace);
        Assert.Equal(10L, Number("SELECT \"Total\" FROM \"DhDoc\""));
        Assert.Equal(1L, Number("SELECT \"Version\" FROM \"DhDoc\""));
        Assert.Equal(["i-1"], ItemLabels());
        // Nothing joined the ObjectSpace and nothing left it: the same two objects are pending.
        Assert.Equal([item, doc], space.ModifiedObjects);
        Assert.True(space.IsNewObject(item));
        Assert.False(space.IsNewObject(doc));
        Assert.Equal((20, 1L), (doc.Total, doc.Version));
        Assert.Equal(10, space.GetOriginalValue(doc, nameof(DhDoc.Total)));

        Script.Server = null;
        await Commit(space, async);
        Assert.Equal(20L, Number("SELECT \"Total\" FROM \"DhDoc\""));
        Assert.Equal(2L, Number("SELECT \"Version\" FROM \"DhDoc\""));
        Assert.Equal(["i-1", "new"], ItemLabels());
    }

    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void AServerHookThatChangesAnotherSavedObjectFailsClosed(bool culpritRunsFirst)
    {
        var model = Model();
        using var space = model.OpenObjectSpace(Db);
        var first = space.CreateObject<DhDoc>();
        first.Number = "first";
        var second = space.CreateObject<DhDoc>();
        second.Number = "second";
        // Whether the other object's own server hook ran before or runs after the change, the change is found.
        var (culprit, victim) = culpritRunsFirst ? (first, second) : (second, first);
        Script.Server = (entity, _) =>
        {
            if (ReferenceEquals(entity, culprit))
                victim.Total = 99;
        };

        var error = Assert.Throws<SpoObjectSpaceException>(space.CommitChanges);

        Assert.Equal("SPO1086", error.Code);
        Assert.Equal(new SpoKeyValue(victim.Id), error.Key);
        Assert.Contains("begin", Trace);
        Assert.Equal(0L, Count("DhDoc"));
        Assert.Equal(99, victim.Total); // nothing a hook did is undone

        Script.Server = null;
        Trace.Clear();
        space.CommitChanges();
        Assert.Equal(2L, Count("DhDoc"));
        Assert.Equal(99L, Number($"SELECT \"Total\" FROM \"DhDoc\" WHERE \"Number\" = '{victim.Number}'"));
    }

    [ConformanceFact]
    public void AServerHookThatChangesAnUnchangedLoadedObjectFailsClosed()
    {
        var model = Model();
        var (docId, _) = Seed(model);
        using var space = model.OpenObjectSpace(Db);
        var loaded = space.GetObjectByKey<DhDoc>(docId)!;
        space.CreateObject<DhItem>().Label = "new";
        Script.Server = (entity, _) =>
        {
            if (entity is DhItem)
                loaded.Total = 500;
        };

        var error = Assert.Throws<SpoObjectSpaceException>(space.CommitChanges);

        Assert.Equal("SPO1086", error.Code);
        Assert.Contains("DhDoc", error.Message, StringComparison.Ordinal);
        Assert.Equal(10L, Number("SELECT \"Total\" FROM \"DhDoc\""));
        Assert.Equal(["i-1"], ItemLabels());
    }

    [ConformanceFact]
    public async Task AnAsyncOnlyOnSavingServerIsRefusedBeforeTheTransactionStarts()
    {
        var model = Model();
        using var space = model.OpenObjectSpace(Db);
        space.CreateObject<DhAsyncServer>();
        space.CreateObject<DhDoc>().Number = "A";

        var error = Assert.Throws<SpoObjectSpaceException>(space.CommitChanges);

        Assert.Equal("SPO1082", error.Code);
        Assert.Contains("OnSavingServer", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("begin", Trace);
        Assert.DoesNotContain("server A", Trace);
        Assert.Equal(0L, Count("DhAsyncServer") + Count("DhDoc"));

        await space.CommitChangesAsync(CancellationToken.None);

        Assert.Equal("async", Db.Scalar("SELECT \"Via\" FROM \"DhAsyncServer\""));
        Assert.Equal(1L, Count("DhDoc"));
    }

    [ConformanceFact]
    public void AnIdSetInTheNewHooksIsTheKeyOfTheWrittenRow()
    {
        var model = Model();
        var (docId, _) = Seed(model);
        var (inServer, inDeleting) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        using var space = model.OpenObjectSpace(Db);
        var own = space.CreateObject<DhItem>();
        own.Label = "own";
        var other = space.CreateObject<DhItem>();
        other.Label = "other";
        space.Delete(space.GetObjectByKey<DhDoc>(docId)!);
        // The setter of a new object's Id is not refused while a hook runs; the key rules behind the hooks take the change.
        Script.Deleting = (_, _) => other.Id = inDeleting;
        Script.Server = (entity, _) =>
        {
            if (ReferenceEquals(entity, own))
                own.Id = inServer;
        };

        space.CommitChanges();

        Assert.Equal(1L, Number($"SELECT count(*) FROM \"DhItem\" WHERE \"Id\" = {Db.GuidLiteral(inServer)} AND \"Label\" = 'own'"));
        Assert.Equal(1L, Number($"SELECT count(*) FROM \"DhItem\" WHERE \"Id\" = {Db.GuidLiteral(inDeleting)} AND \"Label\" = 'other'"));
        Assert.Same(own, space.GetObjectByKey<DhItem>(inServer));
        Assert.Same(other, space.GetObjectByKey<DhItem>(inDeleting));
    }

    // ---- Calls from a hook (D-123) ----

    [ConformanceTheory]
    [InlineData("saving", false)]
    [InlineData("saving", true)]
    [InlineData("deleting", false)]
    [InlineData("deleting", true)]
    public async Task OnSavingAndOnDeletingMayReadCreateAddAndDeleteThroughTheirObjectSpace(string hook, bool async)
    {
        var model = Model();
        var (docId, itemId) = Seed(model);
        using var space = model.OpenObjectSpace(Db);
        var doc = space.GetObjectByKey<DhDoc>(docId)!;
        var done = false;
        long counted = -1;
        var listed = 0;
        ISpoObjectSpace? seen = null;
        void Work(SPOLiteObject entity, ISpoObjectSpace own)
        {
            if (done || entity is not DhDoc)
                return;
            done = true; // safe to repeat: the hook does its work once
            seen = own;
            counted = own.Query<DhItem>().Count();
            listed = own.Query<DhDoc>().ToList().Count;
            var loaded = own.GetObjectByKey<DhItem>(itemId)!;
            own.CreateObject<DhItem>().Label = "made";
            own.CreateObject<DhItem>().Label = "added";
            own.Delete(loaded);
        }

        if (hook == "saving")
        {
            doc.Total = 1;
            Script.Saving = (entity, save) => Work(entity, save.Space);
        }
        else
        {
            space.Delete(doc);
            Script.Deleting = (entity, delete) => Work(entity, delete.Space);
        }

        await Commit(space, async);

        Assert.Same(space, seen);
        // The count looks at the database only; the list hides the document while its delete is pending in this ObjectSpace.
        Assert.Equal((1L, hook == "saving" ? 1 : 0), (counted, listed));
        // The created objects joined the commit and got their own OnSaving, the deleted one its OnDeleting, all before the transaction.
        var before = Before("begin");
        Assert.Single(before, "saving made");
        Assert.Single(before, "saving added");
        Assert.Single(before, "deleting i-1 soft=False");
        Assert.Equal(["added", "made"], ItemLabels());
    }

    [ConformanceTheory]
    [InlineData("saving", "CommitChanges")]
    [InlineData("saving", "CommitChangesAsync")]
    [InlineData("saving", "Dispose")]
    [InlineData("deleting", "CommitChanges")]
    [InlineData("deleting", "Dispose")]
    [InlineData("server", "CommitChanges")]
    [InlineData("server", "Dispose")]
    [InlineData("server", "CreateObject")]
    [InlineData("server", "Delete")]
    public void ACallTheRunningHookMayNotMakeIsRefusedAndNothingIsWritten(string hook, string call)
    {
        var model = Model();
        var (docId, itemId) = Seed(model);
        using var space = model.OpenObjectSpace(Db);
        var doc = space.GetObjectByKey<DhDoc>(docId)!;
        var item = space.GetObjectByKey<DhItem>(itemId)!;
        void Call(ISpoObjectSpace own)
        {
            switch (call)
            {
                case "CommitChanges": own.CommitChanges(); break;
                case "CommitChangesAsync": own.CommitChangesAsync(CancellationToken.None).GetAwaiter().GetResult(); break;
                case "Dispose": own.Dispose(); break;
                case "CreateObject": own.CreateObject<DhItem>(); break;
                default: own.Delete(item); break;
            }
        }

        if (hook == "deleting")
        {
            space.Delete(doc);
            Script.Deleting = (_, delete) => Call(delete.Space);
        }
        else
        {
            doc.Total = 77;
            if (hook == "saving")
                Script.Saving = (_, save) => Call(save.Space);
            else
                Script.Server = (_, save) => Call(save.Space);
        }

        var error = Assert.Throws<SpoObjectSpaceException>(space.CommitChanges);

        Assert.Equal("SPO1085", error.Code);
        // The message names the call and the hook.
        Assert.Contains(call == "CommitChangesAsync" ? "CommitChanges" : call, error.Message, StringComparison.Ordinal);
        Assert.Contains(hook switch { "saving" => "OnSaving", "deleting" => "OnDeleting", _ => "OnSavingServer" }, error.Message, StringComparison.Ordinal);
        Assert.Equal(hook == "server", Trace.Contains("begin"));
        Assert.Equal(10L, Number("SELECT \"Total\" FROM \"DhDoc\""));
        Assert.False(DocIsDeleted());
        Assert.Equal(["i-1"], ItemLabels());

        // The ObjectSpace is neither disposed nor broken: without the call the same commit goes through.
        Script.Saving = null;
        Script.Deleting = null;
        Script.Server = null;
        space.CommitChanges();
        Assert.Equal(hook == "deleting", DocIsDeleted());
        Assert.Equal(hook == "deleting" ? 10L : 77L, Number("SELECT \"Total\" FROM \"DhDoc\""));
        Assert.Equal(["i-1"], ItemLabels());
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OnSavingServerMayReadAndTheReadRunsInsideTheTransaction(bool async)
    {
        DhHooks? script = null;
        var model = Model(onQuery: _ => script?.Trace.Add("query"));
        var (_, itemId) = Seed(model);
        script = Script;
        using var space = model.OpenObjectSpace(Db);
        space.CreateObject<DhDoc>().Number = "A";
        long counted = -1;
        List<DhItem>? items = null;
        Script.Server = (_, save) =>
        {
            counted = save.Space.Query<DhDoc>().Count();
            items = save.Space.Query<DhItem>().ToList();
        };

        await Commit(space, async);

        // Nothing is written yet when the hook reads: it sees the one committed document.
        Assert.Equal(1L, counted);
        Assert.Equal(["saving A", "begin", "server A", "query"], Trace);
        // What it loaded is tracked like any other read.
        Assert.Same(Assert.Single(items!), space.GetObjectByKey<DhItem>(itemId));
        Assert.Equal(2L, Count("DhDoc"));
    }

    [ConformanceFact]
    public void ACallFromBelowAHooksOwnCallIsStillConcurrentUse()
    {
        ISpoObjectSpace? target = null;
        string? code = null;
        var listed = 0;
        var (docId, armed) = (Guid.Empty, false);
        // A provider callback inside the hook's query: it is not the hook, so the call is refused as before (SPO1010).
        var model = Model(onQuery: _ =>
        {
            if (!armed)
                return;
            try
            {
                target!.GetObjectByKey<DhDoc>(docId);
            }
            catch (SpoObjectSpaceException ex)
            {
                code = ex.Code;
            }
        });
        (docId, _) = Seed(model);
        using var space = model.OpenObjectSpace(Db);
        target = space;
        space.CreateObject<DhDoc>().Number = "A";
        Script.Saving = (_, save) =>
        {
            armed = true;
            listed = save.Space.Query<DhItem>().ToList().Count;
            armed = false;
        };

        space.CommitChanges();

        Assert.Equal("SPO1010", code);
        Assert.Equal(1, listed);
        Assert.Equal(2L, Count("DhDoc"));
    }

    [ConformanceFact]
    public void AnObjectAHookForgetsGetsNoHookAndAChangedOneItDeletesGetsBoth()
    {
        var model = Model();
        var (docId, _) = Seed(model);
        using var space = model.OpenObjectSpace(Db);
        var first = space.CreateObject<DhDoc>();
        first.Number = "first";
        var dropped = space.CreateObject<DhDoc>();
        dropped.Number = "dropped";
        var loaded = space.GetObjectByKey<DhDoc>(docId)!;
        loaded.Total = 11;
        // Both objects are listed for this pass when the first hook runs: one is new and is forgotten, one is changed and gets its delete hook later.
        Script.Saving = (entity, save) =>
        {
            if (!ReferenceEquals(entity, first))
                return;
            save.Space.Delete(dropped);
            save.Space.Delete(loaded);
        };

        space.CommitChanges();

        Assert.Equal(["saving first", "saving D-1", "deleting D-1 soft=True", "begin", "server first", "server D-1"], Trace);
        Assert.Equal(1L, Number("SELECT count(*) FROM \"DhDoc\" WHERE \"Number\" = 'first'"));
        Assert.Equal(0L, Number("SELECT count(*) FROM \"DhDoc\" WHERE \"Number\" = 'dropped'"));
        Assert.True(DocIsDeleted());
    }

    [ConformanceTheory]
    [InlineData("saving", false)]
    [InlineData("saving", true)]
    [InlineData("server", false)]
    [InlineData("server", true)]
    public async Task LoadFromAHookFillsTheCollectionAndTracksWhatItLoads(string hook, bool async)
    {
        var model = Model();
        Guid folderId;
        using (var seed = model.OpenObjectSpace(Db))
        {
            var dhFolder = seed.CreateObject<DhFolder>();
            dhFolder.Name = "f";
            folderId = dhFolder.Id;
            var dhNote = seed.CreateObject<DhNote>();
            ReferenceKey.Set(dhNote, "Folder", folderId);
            dhNote.Text = "one";
            var dhNote2 = seed.CreateObject<DhNote>();
            ReferenceKey.Set(dhNote2, "Folder", folderId);
            dhNote2.Text = "two";
            seed.CommitChanges();
            Trace.Clear();
        }

        using var space = model.OpenObjectSpace(Db);
        var folder = space.GetObjectByKey<DhFolder>(folderId)!;
        folder.Name = "renamed";
        List<string>? texts = null;
        void Work(SPOLiteObject entity, ISpoObjectSpace own)
        {
            // Load is a read: OnSaving may call it before the transaction, OnSavingServer inside it (D-123).
            own.Load((DhFolder)entity, f => f.Notes);
            texts = [.. folder.Notes.Select(n => n.Text).Order(StringComparer.Ordinal)];
        }

        if (hook == "saving")
            Script.Saving = (entity, save) => Work(entity, save.Space);
        else
            Script.Server = (entity, save) => Work(entity, save.Space);

        await Commit(space, async);

        Assert.Equal(["one", "two"], texts);
        // The loaded notes are tracked like any other read, and the commit went through.
        Assert.Same(folder.Notes[0], space.GetObjectByKey<DhNote>(folder.Notes[0].Id));
        Assert.Equal("renamed", Db.Scalar("SELECT \"Name\" FROM \"DhFolder\""));
        Assert.Equal(2L, Count("DhNote"));
    }

    // ---- The state after a failed commit (D-123) ----

    [ConformanceTheory]
    [InlineData("reject")]
    [InlineData("throw")]
    [InlineData("server")]
    [InlineData("constraint")]
    public void AFailedCommitUndoesNothingAHookDidAndTheRetryWritesEachRowOnce(string failure)
    {
        var model = Model();
        var (docId, itemId) = Seed(model);
        // A row whose key a new object takes below: that insert fails inside the transaction.
        Guid taken;
        using (var other = model.OpenObjectSpace(Db))
        {
            var dhItem = other.CreateObject<DhItem>();
            dhItem.Label = "taken";
            taken = dhItem.Id;
            other.CommitChanges();
            Trace.Clear();
        }

        using var space = model.OpenObjectSpace(Db);
        var doc = space.GetObjectByKey<DhDoc>(docId)!;
        var victim = space.GetObjectByKey<DhItem>(itemId)!;
        doc.Total = 20;
        DhItem? duplicate = null;
        if (failure == "constraint")
        {
            duplicate = space.CreateObject<DhItem>(taken);
            duplicate.Label = "duplicate";
        }

        DhItem? created = null;
        var (asked, fail) = (false, true);
        Script.Saving = (entity, save) =>
        {
            if (!ReferenceEquals(entity, doc))
                return;
            // Safe to repeat: one object is created and one delete is asked for, however often the hook runs.
            created ??= save.Space.CreateObject<DhItem>();
            created.Label = "made";
            if (!asked)
            {
                save.Space.Delete(victim);
                asked = true;
            }
            if (fail && failure == "reject")
                save.Reject("NOT-YET", "Not yet.");
            if (fail && failure == "throw")
                throw new InvalidOperationException("rule failed");
        };
        Script.Server = (_, _) =>
        {
            if (fail && failure == "server")
                throw new InvalidOperationException("server rule failed");
        };

        var error = Assert.ThrowsAny<Exception>(space.CommitChanges);

        // The provider wrapper of these tests hides the dialect, so the key violation arrives as the driver's own exception.
        if (failure == "constraint")
            Assert.IsAssignableFrom<System.Data.Common.DbException>(error);
        else
            Assert.Equal(failure == "reject" ? typeof(SpoCommitRejectedException) : typeof(InvalidOperationException), error.GetType());
        // The first two end the commit before its transaction, the other two roll it back.
        Assert.Equal(failure is "server" or "constraint", Trace.Contains("begin"));
        // Nothing was written.
        Assert.Equal(["i-1", "taken"], ItemLabels());
        Assert.Equal(10L, Number("SELECT \"Total\" FROM \"DhDoc\""));
        Assert.Equal(1L, Number("SELECT \"Version\" FROM \"DhDoc\""));
        // Nothing the hook did is undone: its object is still tracked as new, its delete still pending, its values still there.
        Assert.NotNull(created);
        Assert.Same(created, space.GetObjectByKey<DhItem>(created.Id));
        Assert.Equal("made", created.Label);
        Assert.Null(space.GetObjectByKey<DhItem>(itemId));
        Assert.Equal(20, doc.Total);

        fail = false;
        if (duplicate is not null)
            space.Delete(duplicate);
        Trace.Clear();
        space.CommitChanges();

        // The hooks ran again and each row was written once.
        Assert.Contains("saving D-1", Trace);
        Assert.Equal(["made", "taken"], ItemLabels());
        Assert.Equal(20L, Number("SELECT \"Total\" FROM \"DhDoc\""));
        Assert.Equal(2L, Number("SELECT \"Version\" FROM \"DhDoc\""));
    }

    // ---- The mask decides; the typed row path ----

    [ConformanceFact]
    public void MetadataWithoutAHookMaskRunsNoDeletingAndNoServerHook()
    {
        _ = Script;
        var model = new SpoModelBuilder().AddModule<MasklessDhModule>().Build(NewProvider());
        using var space = model.OpenObjectSpace(Db);
        var doc = space.CreateObject<DhDoc>();
        doc.Number = "plain";
        space.CommitChanges();
        space.Delete(doc);
        space.CommitChanges();

        Assert.Empty(Trace);
        Assert.Equal(1L, Count("DhDoc"));
    }

    [ConformanceFact]
    public void TheHooksRunOnTheProvidersOwnConnectionToo()
    {
        _ = Script;
        // Without the wrapper the provider's typed row path is used.
        var model = new SpoModelBuilder().AddModule<DhModule>().Build(NewProvider());
        using var space = model.OpenObjectSpace(Db);
        var doc = space.CreateObject<DhDoc>();
        doc.Number = "A";
        var item = space.CreateObject<DhItem>();
        item.Label = "b";
        Script.Server = (entity, _) =>
        {
            if (entity is DhDoc own)
                own.Note = "posted";
        };
        space.CommitChanges();

        Assert.Equal(["saving A", "saving b", "server A", "server b"], Trace);
        Assert.Equal("posted", Db.Scalar("SELECT \"Note\" FROM \"DhDoc\""));

        Trace.Clear();
        space.Delete(doc);
        space.Delete(item);
        space.CommitChanges();

        Assert.Equal(["deleting A soft=True", "deleting b soft=False"], Trace.Order(StringComparer.Ordinal));
        Assert.Equal(0L, Count("DhItem"));
    }

    [ConformanceFact]
    public void GeneratedMaskNamesTheDeletingAndServerHooks()
    {
        Assert.Equal(SpoHookMask.OnSaving | SpoHookMask.OnDeleting | SpoHookMask.OnSavingServer, DhDoc.SpoMetadata.Hooks);
        Assert.Equal(
            SpoHookMask.OnDeleting | SpoHookMask.OnDeletingAsync | SpoHookMask.OnSavingServer | SpoHookMask.OnSavingServerAsync, DhBoth.SpoMetadata.Hooks);
        Assert.Equal(SpoHookMask.OnDeletingAsync, DhAsyncDelete.SpoMetadata.Hooks);
        Assert.Equal(SpoHookMask.OnSavingServerAsync, DhAsyncServer.SpoMetadata.Hooks);
    }
}
