using System.Globalization;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>What the hooks of one test do, and the trace of what ran. It flows with the test, so tests can run in parallel.</summary>
public sealed class ShHooks
{
    public List<string> Trace { get; } = [];

    public Action<SPOLiteObject, SpoSavingContext>? Saving { get; set; }

    public Action<SPOLiteObject>? Saved { get; set; }

    public Action<SPOLiteObject>? Deleted { get; set; }
}

public static class ShScript
{
    private static readonly AsyncLocal<ShHooks?> Current = new();

    /// <summary>The script of the running test; a test reads it before its first commit, so it is created in the test's own flow.</summary>
    public static ShHooks Now => Current.Value ??= new ShHooks();

    public static void Saved(SPOLiteObject entity, string name)
    {
        Now.Trace.Add("saved " + name);
        Now.Saved?.Invoke(entity);
    }

    public static void Deleted(SPOLiteObject entity, string name)
    {
        Now.Trace.Add("deleted " + name);
        Now.Deleted?.Invoke(entity);
    }
}

// Soft delete and a version.
[SpoEntity("b8d2f3a4-5c6e-4f70-9b1c-1d2e3f405101")]
public partial class ShDoc : SPOBaseObject
{
    [SpoField(1)] public string Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); } = "";
    [SpoField(2)] public int Total { get => field; set => SetPropertyValue(nameof(Total), ref field, value); }
    [SpoField(3)] public string Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); } = "";

    protected override void OnSaving(SpoSavingContext save) => ShScript.Now.Saving?.Invoke(this, save);

    protected override void OnSaved() => ShScript.Saved(this, Number);

    protected override void OnDeleted() => ShScript.Deleted(this, Number);
}

// No soft delete: a delete removes the row.
[SpoEntity("b8d2f3a4-5c6e-4f70-9b1c-1d2e3f405102")]
public partial class ShItem : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = "";

    protected override void OnSaved() => ShScript.Saved(this, Label);

    protected override void OnDeleted() => ShScript.Deleted(this, Label);
}

// Both forms of both hooks: the commit calls the one that matches it.
[SpoEntity("b8d2f3a4-5c6e-4f70-9b1c-1d2e3f405103")]
public partial class ShBoth : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = "";

    protected override void OnSaved() => ShScript.Now.Trace.Add("saved sync");

    protected override async ValueTask OnSavedAsync()
    {
        await Task.Yield();
        ShScript.Now.Trace.Add("saved async");
    }

    protected override void OnDeleted() => ShScript.Now.Trace.Add("deleted sync");

    protected override async ValueTask OnDeletedAsync()
    {
        await Task.Yield();
        ShScript.Now.Trace.Add("deleted async");
    }
}

// Only the async forms, which a sync commit cannot call (the build warns with SPO0044; that is the case under test).
#pragma warning disable SPO0044
[SpoEntity("b8d2f3a4-5c6e-4f70-9b1c-1d2e3f405104")]
public partial class ShAsyncSaved : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = "";

    protected override async ValueTask OnSavedAsync()
    {
        await Task.Yield();
        ShScript.Now.Trace.Add("saved async " + Label);
    }
}

[SpoEntity("b8d2f3a4-5c6e-4f70-9b1c-1d2e3f405105")]
public partial class ShAsyncDeleted : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = "";

    protected override async ValueTask OnDeletedAsync()
    {
        await Task.Yield();
        ShScript.Now.Trace.Add("deleted async " + Label);
    }
}
#pragma warning restore SPO0044

public sealed class ShModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
        [ShDoc.SpoMetadata, ShItem.SpoMetadata, ShBoth.SpoMetadata, ShAsyncSaved.SpoMetadata, ShAsyncDeleted.SpoMetadata];
}

// As hand-written metadata is: no row code and no hook mask.
public sealed class MasklessShModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => new ShModule().Entities.Select(m =>
        new EntityMetadata(m.Id, m.ClrName, m.Properties, m.CreateInstance, m.TableName, m.BaseObject, m.TablePrefix) { Associations = m.Associations });
}

/// <summary>
/// Phase 5 of a commit (D-78, D-124, card P1.F4.5): <c>OnSaved</c> and <c>OnDeleted</c> run after the commit, all of them, and their
/// failures leave the commit standing. In a trace "begin" is the start of the transaction and "committed" the commit that came back.
/// </summary>
public abstract class SavedHookTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    // A whole-second clock: the provider wrapper below hides the provider's own timestamp resolution from the model.
    private readonly FakeTime _time = new(new DateTimeOffset(2026, 11, 11, 15, 0, 0, TimeSpan.Zero));

    private static ShHooks Script => ShScript.Now;

    private static List<string> Trace => Script.Trace;

    private SpoModel Model(Action? afterCommit = null)
    {
        var script = Script; // created here, in the test's own flow: the commit runs as an async method even when it is called sync
        var builder = new SpoModelBuilder().AddModule<ShModule>().UseTimeProvider(_time);
        return builder.Build(new CommitFaultProvider(NewProvider(), onBegin: () => script.Trace.Add("begin"), afterCommit: () =>
        {
            script.Trace.Add("committed");
            afterCommit?.Invoke();
        }));
    }

    private (Guid Doc, Guid Item) Seed(SpoModel model)
    {
        using var space = model.OpenObjectSpace(Db);
        var doc = space.CreateObject<ShDoc>();
        doc.Number = "D-1";
        doc.Total = 10;
        var item = space.CreateObject<ShItem>();
        item.Label = "i-1";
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

    private long Number(string sql) => Convert.ToInt64(Db.Scalar(sql), CultureInfo.InvariantCulture);

    private long Count(string table) => Number($"SELECT count(*) FROM \"{table}\"");

    private List<string> ItemLabels() => [.. Db.Rows("SELECT \"Label\" FROM \"ShItem\"").Select(r => (string)r[0]!).Order(StringComparer.Ordinal)];

    private static List<string> After(string marker) => [.. Trace.Skip(Trace.IndexOf(marker) + 1).Order(StringComparer.Ordinal)];

    // ---- When the hooks run ----

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OnSavedRunsOnceAfterTheCommitForAnInsertAndAnUpdateOnTheCommittedObject(bool async)
    {
        var model = Model();
        using var space = model.OpenObjectSpace(Db);
        var doc = space.CreateObject<ShDoc>();
        doc.Number = "A";
        var seen = new List<string>();
        // A second connection reads the row: it is committed when the hook runs. The object has its new version by then.
        Script.Saved = entity => seen.Add($"rows={Count("ShDoc")} version={((ShDoc)entity).Version} total={Number("SELECT \"Total\" FROM \"ShDoc\"")}");

        await Commit(space, async);

        Assert.Equal(["begin", "committed", "saved A"], Trace);
        Assert.Equal(["rows=1 version=1 total=0"], seen);

        Trace.Clear();
        doc.Total = 5;
        await Commit(space, async);

        Assert.Equal(["begin", "committed", "saved A"], Trace);
        Assert.Equal("rows=1 version=2 total=5", seen[1]);

        // No changes left behind the commit: the next one writes nothing for the object and calls no hook.
        Trace.Clear();
        await Commit(space, async);
        Assert.Empty(Trace); // nothing to write: no transaction (D-80)
        Assert.Equal(2L, Number("SELECT \"Version\" FROM \"ShDoc\""));
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OnDeletedRunsOnceAfterTheCommitForASoftAndAHardDelete(bool async)
    {
        var model = Model();
        var (docId, itemId) = Seed(model);
        using var space = model.OpenObjectSpace(Db);
        var doc = space.GetObjectByKey<ShDoc>(docId)!;
        doc.Note = "changed, then deleted";
        space.Delete(doc);
        space.Delete(space.GetObjectByKey<ShItem>(itemId)!);
        var seen = new List<string>();
        Script.Deleted = entity => seen.Add(entity is ShDoc
            ? $"doc deleted={Db.ToBoolean(Db.Scalar("SELECT \"IsDeleted\" FROM \"ShDoc\"")!)} tracked={space.GetObjectByKey<ShDoc>(docId) is not null}"
            : $"item rows={Count("ShItem")} tracked={space.GetObjectByKey<ShItem>(itemId) is not null}");

        await Commit(space, async);

        // A deleted object gets OnDeleted, not OnSaved, also when the soft delete wrote its changes.
        Assert.Equal(["deleted D-1", "deleted i-1"], After("committed"));
        Assert.Equal(["begin", "committed"], Trace.Take(2));
        // The delete is committed and the object has left the ObjectSpace: a read finds nothing.
        Assert.Equal(["doc deleted=True tracked=False", "item rows=0 tracked=False"], seen.Order(StringComparer.Ordinal));
    }

    [ConformanceTheory]
    [InlineData(false, "sync")]
    [InlineData(true, "async")]
    public async Task TheCommitCallsTheFormThatMatchesIt(bool async, string form)
    {
        var model = Model();
        using var space = model.OpenObjectSpace(Db);
        var both = space.CreateObject<ShBoth>();
        both.Label = "b";

        await Commit(space, async);
        Assert.Equal(["begin", "committed", "saved " + form], Trace);

        Trace.Clear();
        space.Delete(both);
        await Commit(space, async);
        Assert.Equal(["begin", "committed", "deleted " + form], Trace);
    }

    [ConformanceFact]
    public void InsideTheApplicationsTransactionTheHooksRunWhenTheSaveJoinedIt()
    {
        _ = Script;
        var model = new SpoModelBuilder().AddModule<ShModule>().Build(NewProvider());
        using (model.OpenObjectSpace(Db)) { } // creates the tables
        CheckSchemaOnApplicationConnection(model);
        using var app = Db.OpenApplicationConnection();
        app.Begin();
        using var space = app.OpenObjectSpace(model, inTransaction: true);
        space.CreateObject<ShDoc>().Number = "A";

        space.CommitChanges();

        // The save is in the application's transaction; whether that commits is the application's business, and the hook has run.
        Assert.Equal(["saved A"], Trace);
        app.Rollback();
        Assert.Equal(0L, Count("ShDoc"));
    }

    // ---- Never without a commit ----

    [ConformanceTheory]
    [InlineData("reject")]
    [InlineData("throw")]
    [InlineData("constraint")]
    public void NoHookRunsAfterACommitThatWroteNothing(string failure)
    {
        var model = Model();
        var (docId, itemId) = Seed(model);
        using var space = model.OpenObjectSpace(Db);
        var doc = space.GetObjectByKey<ShDoc>(docId)!;
        doc.Total = 20;
        space.Delete(space.GetObjectByKey<ShItem>(itemId)!);
        // "constraint": a new row with the key of an existing one fails inside the transaction, which is rolled back.
        Guid taken;
        using (var other = model.OpenObjectSpace(Db))
        {
            var shItem = other.CreateObject<ShItem>();
            shItem.Label = "taken";
            taken = shItem.Id;
            other.CommitChanges();
            Trace.Clear();
        }

        ShItem? duplicate = null;
        if (failure == "constraint")
        {
            duplicate = space.CreateObject<ShItem>(taken);
            duplicate.Label = "duplicate";
        }

        Script.Saving = (_, save) =>
        {
            if (failure == "reject")
                save.Reject("NOT-YET", "Not yet.");
            if (failure == "throw")
                throw new InvalidOperationException("rule failed");
        };

        Assert.ThrowsAny<Exception>(space.CommitChanges);

        Assert.DoesNotContain(Trace, line => line.StartsWith("saved", StringComparison.Ordinal) || line.StartsWith("deleted", StringComparison.Ordinal));
        Assert.DoesNotContain("committed", Trace);
        Assert.Equal(failure == "constraint", Trace.Contains("begin"));
        Assert.Equal(10L, Number("SELECT \"Total\" FROM \"ShDoc\""));
        Assert.Equal(["i-1", "taken"], ItemLabels());

        // The tracking state is as it was: the retried commit writes each change once and then calls the hooks, once each.
        Script.Saving = null;
        if (duplicate is not null)
            space.Delete(duplicate);
        Trace.Clear();
        space.CommitChanges();

        Assert.Equal(["deleted i-1", "saved D-1"], After("committed"));
        Assert.Equal(20L, Number("SELECT \"Total\" FROM \"ShDoc\""));
        Assert.Equal(2L, Number("SELECT \"Version\" FROM \"ShDoc\""));
        Assert.Equal(["taken"], ItemLabels());
    }

    [ConformanceFact]
    public void NoHookRunsAfterACommitWhoseOutcomeIsUnknown()
    {
        var model = Model(afterCommit: () => throw new IOException("connection lost"));
        using var space = model.OpenObjectSpace(Db);
        space.CreateObject<ShDoc>().Number = "A";

        Assert.Throws<SpoCommitUncertainException>(space.CommitChanges);

        Assert.Equal(["begin", "committed"], Trace);
        Assert.Equal("SPO1015", Assert.Throws<SpoObjectSpaceException>(space.CommitChanges).Code);
    }

    // ---- All run, one exception (D-124) ----

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EveryHookRunsAndOneExceptionCarriesAllFailuresWhileTheCommitStands(bool async)
    {
        var model = Model();
        var (_, itemId) = Seed(model);
        using var space = model.OpenObjectSpace(Db);
        var a = space.CreateObject<ShDoc>();
        a.Number = "A";
        var b = space.CreateObject<ShDoc>();
        b.Number = "B";
        space.CreateObject<ShDoc>().Number = "C";
        space.Delete(space.GetObjectByKey<ShItem>(itemId)!);
        Script.Saved = entity =>
        {
            if (entity is ShDoc { Number: "A" or "C" } doc)
                throw new InvalidOperationException("after " + doc.Number);
        };
        Script.Deleted = _ => throw new NotSupportedException("after delete");

        var error = async
            ? await Assert.ThrowsAsync<SpoAfterCommitException>(() => space.CommitChangesAsync(CancellationToken.None))
            : Assert.Throws<SpoAfterCommitException>(space.CommitChanges);

        Assert.Equal("SPO1087", error.Code);
        Assert.Equal(["after A", "after C", "after delete"], error.InnerExceptions.Select(e => e.Message).Order(StringComparer.Ordinal));
        Assert.Same(error.InnerExceptions[0], error.InnerException);
        Assert.Contains("3", error.Message, StringComparison.Ordinal);
        // Every hook ran, the clean one too.
        Assert.Equal(["deleted i-1", "saved A", "saved B", "saved C"], After("committed"));
        // The commit stands: the rows are there, the delete is done, and the objects are in their committed state.
        Assert.Equal(4L, Count("ShDoc"));
        Assert.Equal(0L, Count("ShItem"));
        Assert.Equal((1L, 1L), (a.Version, b.Version));
        // Nothing of the commit is taken back in memory either: the stamped time is the one in the row.
        Assert.Equal(_time.GetUtcNow().UtcDateTime, a.CreatedAt);

        // The ObjectSpace stays usable and writes only what changes now.
        Script.Saved = null;
        Trace.Clear();
        b.Total = 7;
        await Commit(space, async);

        Assert.Equal(["begin", "committed", "saved B"], Trace);
        Assert.Equal(2L, Number("SELECT \"Version\" FROM \"ShDoc\" WHERE \"Number\" = 'B'"));
        Assert.Equal(4L, Count("ShDoc"));
    }

    [ConformanceFact]
    public void ASingleFailureIsStillTheAfterCommitException()
    {
        var model = Model();
        using var space = model.OpenObjectSpace(Db);
        space.CreateObject<ShDoc>().Number = "A";
        var thrown = new InvalidOperationException("only one");
        Script.Saved = _ => throw thrown;

        var error = Assert.Throws<SpoAfterCommitException>(space.CommitChanges);

        Assert.Same(thrown, Assert.Single(error.InnerExceptions));
        Assert.Same(thrown, error.InnerException);
        Assert.Equal(1L, Count("ShDoc"));
    }

    // ---- Sync and async ----

    [ConformanceFact]
    public async Task AnAsyncOnlyOnSavedIsRefusedByASyncCommitBeforeAnythingIsWritten()
    {
        var model = Model();
        using var space = model.OpenObjectSpace(Db);
        space.CreateObject<ShAsyncSaved>().Label = "a";
        space.CreateObject<ShDoc>().Number = "A";

        var error = Assert.Throws<SpoObjectSpaceException>(space.CommitChanges);

        Assert.Equal("SPO1082", error.Code);
        Assert.Contains("OnSaved", error.Message, StringComparison.Ordinal);
        Assert.Empty(Trace); // no transaction, no hook
        Assert.Equal(0L, Count("ShAsyncSaved") + Count("ShDoc"));

        await space.CommitChangesAsync(CancellationToken.None);

        Assert.Equal(["saved A", "saved async a"], After("committed"));
        Assert.Equal(1L, Count("ShAsyncSaved"));
    }

    [ConformanceFact]
    public async Task AnAsyncOnlyOnDeletedIsRefusedByASyncCommitBeforeAnythingIsWritten()
    {
        var model = Model();
        Guid id;
        using (var seed = model.OpenObjectSpace(Db))
        {
            // The class has no saved hook, so a sync commit inserts it.
            var shAsyncDeleted = seed.CreateObject<ShAsyncDeleted>();
            shAsyncDeleted.Label = "a";
            id = shAsyncDeleted.Id;
            seed.CommitChanges();
            Trace.Clear();
        }

        using var space = model.OpenObjectSpace(Db);
        space.Delete(space.GetObjectByKey<ShAsyncDeleted>(id)!);

        var error = Assert.Throws<SpoObjectSpaceException>(space.CommitChanges);

        Assert.Equal("SPO1082", error.Code);
        Assert.Contains("OnDeleted", error.Message, StringComparison.Ordinal);
        Assert.Empty(Trace);
        Assert.Equal(1L, Count("ShAsyncDeleted"));

        await space.CommitChangesAsync(CancellationToken.None);

        Assert.Equal(["begin", "committed", "deleted async a"], Trace);
        Assert.Equal(0L, Count("ShAsyncDeleted"));
    }

    // ---- Calls from the two hooks (D-124) ----

    [ConformanceTheory]
    [InlineData("saved", false)]
    [InlineData("saved", true)]
    [InlineData("deleted", false)]
    [InlineData("deleted", true)]
    public async Task TheHooksMayReadAndChangeAndTheChangeWaitsForTheNextCommit(string hook, bool async)
    {
        var model = Model();
        var (docId, itemId) = Seed(model);
        using var space = model.OpenObjectSpace(Db);
        var doc = space.GetObjectByKey<ShDoc>(docId)!;
        var done = false;
        long counted = -1;
        void Work()
        {
            if (done)
                return;
            done = true;
            counted = space.Query<ShItem>().Count();
            var loaded = space.GetObjectByKey<ShItem>(itemId)!;
            space.CreateObject<ShItem>().Label = "made";
            space.CreateObject<ShItem>().Label = "added";
            space.Delete(loaded);
            if (hook == "saved")
                doc.Note = "set after the commit";
        }

        if (hook == "saved")
        {
            doc.Total = 1;
            Script.Saved = _ => Work();
        }
        else
        {
            space.Delete(doc);
            Script.Deleted = _ => Work();
        }

        await Commit(space, async);

        Assert.Equal(1L, counted);
        // Nothing of what the hook did is written now, and no hook ran for it.
        Assert.Equal([hook + " D-1"], After("committed"));
        Assert.Equal(["i-1"], ItemLabels());
        Assert.Equal("", Db.Scalar("SELECT \"Note\" FROM \"ShDoc\""));

        Trace.Clear();
        await Commit(space, async);

        // The next commit writes it, with its own hooks.
        var expected = new List<string> { "deleted i-1", "saved added", "saved made" };
        if (hook == "saved")
            expected.Add("saved D-1");
        Assert.Equal(expected.Order(StringComparer.Ordinal), After("committed"));
        Assert.Equal(["added", "made"], ItemLabels());
        if (hook == "saved")
            Assert.Equal("set after the commit", Db.Scalar("SELECT \"Note\" FROM \"ShDoc\""));
    }

    [ConformanceTheory]
    [InlineData("saved", "CommitChanges")]
    [InlineData("saved", "Dispose")]
    [InlineData("deleted", "CommitChanges")]
    [InlineData("deleted", "Dispose")]
    public void ACommitOrADisposeFromTheHooksIsRefusedAndTheCommitStands(string hook, string call)
    {
        var model = Model();
        var (docId, _) = Seed(model);
        using var space = model.OpenObjectSpace(Db);
        var doc = space.GetObjectByKey<ShDoc>(docId)!;
        void Call()
        {
            if (call == "CommitChanges")
                space.CommitChanges();
            else
                space.Dispose();
        }

        if (hook == "saved")
        {
            doc.Total = 77;
            Script.Saved = _ => Call();
        }
        else
        {
            space.Delete(doc);
            Script.Deleted = _ => Call();
        }

        var error = Assert.Throws<SpoAfterCommitException>(space.CommitChanges);

        var refused = Assert.IsType<SpoObjectSpaceException>(Assert.Single(error.InnerExceptions));
        Assert.Equal("SPO1085", refused.Code);
        Assert.Contains(call, refused.Message, StringComparison.Ordinal);
        Assert.Contains(hook == "saved" ? "OnSaved" : "OnDeleted", refused.Message, StringComparison.Ordinal);
        // The commit stands, and the ObjectSpace is neither disposed nor broken.
        Assert.Equal(hook == "saved" ? 77L : 10L, Number("SELECT \"Total\" FROM \"ShDoc\""));
        Assert.Equal(hook == "deleted", Db.ToBoolean(Db.Scalar("SELECT \"IsDeleted\" FROM \"ShDoc\"")!));
        Script.Saved = null;
        Script.Deleted = null;
        space.CreateObject<ShItem>().Label = "still works";
        space.CommitChanges();
        Assert.Equal(["i-1", "still works"], ItemLabels());
    }

    // ---- The mask decides; the typed row path ----

    [ConformanceFact]
    public void MetadataWithoutAHookMaskRunsNeitherHook()
    {
        _ = Script;
        var model = new SpoModelBuilder().AddModule<MasklessShModule>().Build(NewProvider());
        using var space = model.OpenObjectSpace(Db);
        var doc = space.CreateObject<ShDoc>();
        doc.Number = "plain";
        space.CommitChanges();
        space.Delete(doc);
        space.CommitChanges();

        Assert.Empty(Trace);
        Assert.Equal(1L, Count("ShDoc"));
    }

    [ConformanceFact]
    public void TheHooksRunOnTheProvidersOwnConnectionToo()
    {
        _ = Script;
        // Without the wrapper the provider's typed row path is used.
        var model = new SpoModelBuilder().AddModule<ShModule>().Build(NewProvider());
        using var space = model.OpenObjectSpace(Db);
        var doc = space.CreateObject<ShDoc>();
        doc.Number = "A";
        var item = space.CreateObject<ShItem>();
        item.Label = "b";
        space.CommitChanges();
        Assert.Equal(["saved A", "saved b"], Trace);

        Trace.Clear();
        space.Delete(doc);
        space.Delete(item);
        space.CommitChanges();
        Assert.Equal(["deleted A", "deleted b"], Trace.Order(StringComparer.Ordinal));
    }

    [ConformanceFact]
    public void GeneratedMaskNamesTheAfterCommitHooks()
    {
        Assert.Equal(SpoHookMask.OnSaving | SpoHookMask.OnSaved | SpoHookMask.OnDeleted, ShDoc.SpoMetadata.Hooks);
        Assert.Equal(SpoHookMask.OnSaved | SpoHookMask.OnSavedAsync | SpoHookMask.OnDeleted | SpoHookMask.OnDeletedAsync, ShBoth.SpoMetadata.Hooks);
        Assert.Equal(SpoHookMask.OnSavedAsync, ShAsyncSaved.SpoMetadata.Hooks);
        Assert.Equal(SpoHookMask.OnDeletedAsync, ShAsyncDeleted.SpoMetadata.Hooks);
    }
}
