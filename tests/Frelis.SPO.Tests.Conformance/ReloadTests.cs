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

/// <summary>What the hooks of <see cref="RlItem"/> saw and do, per test.</summary>
public sealed class RlHooks
{
    public List<string> Trace { get; } = [];

    public Action<SpoSavingContext>? Saving { get; set; }

    /// <summary>The hook that throws, or null.</summary>
    public string? Fault { get; set; }

    public string? FaultItem { get; set; }

    public bool Fails(string hook, string item) => Fault == hook && (FaultItem is null || FaultItem == item);
}

public static class RlScript
{
    private static readonly AsyncLocal<RlHooks?> Current = new();

    /// <summary>The script of the running test; a test reads it before its first call, so it is created in the test's own flow.</summary>
    public static RlHooks Now => Current.Value ??= new RlHooks();
}

[SpoEntity("1b207a8c-70fe-4f18-9acf-255f6bd4232e")]
public partial class RlItem : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2)] public int Rank { get => field; set => SetPropertyValue(nameof(Rank), ref field, value); }

    protected override void OnLoading()
    {
        RlScript.Now.Trace.Add($"loading {Name}");
        if (RlScript.Now.Fails(nameof(OnLoading), Name))
            throw new InvalidOperationException("fault in OnLoading");
    }

    protected override void OnLoaded()
    {
        RlScript.Now.Trace.Add($"loaded {Name} v{Version}");
        if (RlScript.Now.Fails(nameof(OnLoaded), Name))
            throw new InvalidOperationException("fault in OnLoaded");
    }

    protected override void OnSaving(SpoSavingContext save) => RlScript.Now.Saving?.Invoke(save);
}

[SpoEntity("ee1829c8-b2ff-4422-868f-7ce6ffd2722f")]
public partial class RlTag : SPOLiteObject<int>
{
    [SpoField(1)] public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = "";
}

[SpoEntity("0419db73-465c-4650-a93c-17cbece51154")]
public partial class RlLink : SPOLiteObject<int>
{
    [SpoField(1), SpoAssociation("RlLink-Item")]
    public partial RlItem? Item { get; set; }
}

public sealed class ReloadModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [RlItem.SpoMetadata, RlTag.SpoMetadata, RlLink.SpoMetadata];
}

/// <summary><c>ReloadObject</c> (read first) and the space-wide <c>Refresh</c> (card P1.F5.5, D-80, D-106, D-110).</summary>
public abstract class ReloadTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly List<SpoQuery> _queries = [];

    private SpoModel Model(int? maxParameters = null) => new SpoModelBuilder().AddModule<ReloadModule>()
        .Build(CommitFaultProvider.Wrap(NewProvider(), onQuery: _queries.Add, maxParameters: maxParameters));

    private static RlHooks Script => RlScript.Now;

    private static Guid K(int n) => Guid.Parse($"0198a7c2-5b1e-7c3d-9a4f-00000000003{n}");

    // Items "a" (rank 1) and "b" (rank 2), tags 1 and 2.
    private void Seed(SpoModel model)
    {
        _ = Script;
        using var space = Open(model);
        var a = space.CreateObject<RlItem>(K(1));
        a.Name = "a";
        a.Rank = 1;
        var b = space.CreateObject<RlItem>(K(2));
        b.Name = "b";
        b.Rank = 2;
        space.CreateObject<RlTag>(1).Label = "one";
        space.CreateObject<RlTag>(2).Label = "two";
        space.CommitChanges();
        Script.Trace.Clear();
        _queries.Clear();
    }

    // Another connection changes a row behind the ObjectSpace's back.
    private void ChangeItem(int key, string name, int rank, long version) =>
        Db.Execute($"UPDATE \"RlItem\" SET \"Name\" = '{name}', \"Rank\" = {rank}, \"Version\" = {version} WHERE \"Id\" = {Db.GuidLiteral(K(key))}");

    // ---- ReloadObject ----

    [ConformanceTheory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ReloadShowsTheDatabaseValuesClearsTheChangesAndRunsTheLoadHooksOnce(bool changed, bool async)
    {
        var model = Model();
        Seed(model);
        await using var space = Open(model);
        var a = space.GetObjectByKey<RlItem>(K(1))!;
        if (changed)
        {
            a.Name = "mine";
            a.Rank = 99;
        }
        ChangeItem(1, "db", 5, 7);
        Script.Trace.Clear();
        var raised = new List<string?>();
        a.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        if (async)
            await space.ReloadObjectAsync(a);
        else
            space.ReloadObject(a);

        Assert.Equal(("db", 5, 7L), (a.Name, a.Rank, a.Version));
        Assert.False(a.SpoHasChanges);
        Assert.False(space.IsModified);
        // OnLoading saw the object before the row was applied, OnLoaded with the row and its version; once each.
        Assert.Equal([changed ? "loading mine" : "loading a", "loaded db v7"], Script.Trace);
        Assert.Equal([""], raised); // one notification for all properties
        Assert.Same(a, space.GetObjectByKey<RlItem>(K(1)));
        // The version is the row's: the next change saves against it.
        a.Rank = 6;
        space.CommitChanges();
        Assert.Equal(8L, a.Version);
    }

    [ConformanceFact]
    public void ReloadClearsADeleteMarkAndAnObjectLoadedAsDeletedStaysVisibleToItself()
    {
        var model = Model();
        Seed(model);
        using (var delete = Open(model))
        {
            delete.Delete(delete.GetObjectByKey<RlItem>(K(2))!);
            delete.CommitChanges();
        }

        using var space = Open(model);
        var a = space.GetObjectByKey<RlItem>(K(1))!;
        space.Delete(a);
        space.ReloadObject(a);
        Assert.False(space.IsObjectToDelete(a));
        Assert.False(space.IsModified);

        // Loaded with IncludeDeleted: its own deleted row is the row it reloads.
        var deleted = space.Query<RlItem>().IncludeDeleted().Single(i => i.Name == "b");
        Assert.True(deleted.IsDeleted);
        space.ReloadObject(deleted);
        Assert.True(deleted.IsDeleted);
        Assert.Same(space, deleted.SpoOwner);
    }

    [ConformanceTheory]
    [InlineData("hard")]
    [InlineData("soft")]
    public async Task ARowThatIsGoneIsATypedErrorAndTheObjectLeavesTheObjectSpace(string kind)
    {
        var model = Model();
        Seed(model);
        await using var space = Open(model);
        var a = space.GetObjectByKey<RlItem>(K(1))!;
        a.Name = "mine";
        if (kind == "hard")
        {
            Db.Execute($"DELETE FROM \"RlItem\" WHERE \"Id\" = {Db.GuidLiteral(K(1))}");
        }
        else
        {
            using var other = Open(model);
            other.Delete(other.GetObjectByKey<RlItem>(K(1))!);
            other.CommitChanges();
        }

        var gone = kind == "hard"
            ? Assert.Throws<SpoObjectSpaceException>(() => space.ReloadObject(a))
            : await Assert.ThrowsAsync<SpoObjectSpaceException>(() => space.ReloadObjectAsync(a));

        Assert.Equal("SPO1092", gone.Code);
        Assert.Equal(SpoObjectSpaceException.ReloadRowGone, gone.Code);
        Assert.Equal((SpoKeyValue)K(1), gone.Key);
        Assert.Contains(nameof(RlItem), gone.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("mine", gone.Message, StringComparison.Ordinal);
        // Untracked, with its changes dropped.
        Assert.Null(a.SpoOwner);
        Assert.Equal("a", a.Name);
        Assert.False(a.SpoHasChanges);
        Assert.Equal("SPO1012", Assert.Throws<SpoObjectSpaceException>(() => space.ReloadObject(a)).Code);
        Assert.Null(space.GetObjectByKey<RlItem>(K(1)));
        Assert.False(space.IsModified);
        space.CommitChanges();
    }

    [ConformanceFact]
    public async Task ACancelledOrFailedReadLeavesTheObjectExactlyAsItWas()
    {
        var model = Model();
        Seed(model);
        await using var space = Open(model);
        var a = space.GetObjectByKey<RlItem>(K(1))!;
        a.Name = "mine";
        space.Delete(a);
        Db.Execute($"DELETE FROM \"RlItem\" WHERE \"Id\" = {Db.GuidLiteral(K(1))}"); // the row is even gone: the read never gets to see it
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        Script.Trace.Clear();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => space.ReloadObjectAsync(a, cancelled.Token));
        space.Cancel();
        Assert.Throws<OperationCanceledException>(() => space.ReloadObject(a));

        Assert.Equal("mine", a.Name);
        Assert.True(a.SpoHasChanges);
        Assert.True(space.IsObjectToDelete(a));
        Assert.Same(space, a.SpoOwner);
        Assert.Empty(Script.Trace);

        // A read that fails: the table is not there.
        var b = space.GetObjectByKey<RlItem>(K(2))!;
        b.Rank = 50;
        Db.Execute("ALTER TABLE \"RlItem\" RENAME TO \"RlItemMoved\"");
        Assert.ThrowsAny<Exception>(() => space.ReloadObject(b));
        Assert.Equal(50, b.Rank);
        Assert.True(b.SpoHasChanges);
        Assert.Same(space, b.SpoOwner);
    }

    [ConformanceFact]
    public async Task ANewObjectHasNoRowToReloadAndStaysTrackedAsNew()
    {
        var model = Model();
        Seed(model);
        await using var space = Open(model);
        var created = space.CreateObject<RlItem>(K(3));
        created.Name = "new";
        _queries.Clear();

        var sync = Assert.Throws<SpoObjectSpaceException>(() => space.ReloadObject(created));
        var asyncError = await Assert.ThrowsAsync<SpoObjectSpaceException>(() => space.ReloadObjectAsync(created));

        Assert.Equal("SPO1093", sync.Code);
        Assert.Equal(SpoObjectSpaceException.ReloadNewObject, asyncError.Code);
        Assert.True(space.IsNewObject(created));
        Assert.Equal("new", created.Name);
        Assert.Empty(_queries);
        space.CommitChanges();
        space.ReloadObject(created); // committed: now it has a row
    }

    [ConformanceFact]
    public void ReloadRefusesAnObjectThatIsNotTrackedAndACallFromAHook()
    {
        var model = Model();
        Seed(model);
        using var other = Open(model);
        var foreign = other.GetObjectByKey<RlItem>(K(1))!;
        using var space = Open(model);
        var a = space.GetObjectByKey<RlItem>(K(1))!;
        var readOnly = space.Query<RlItem>().ReadOnly().First();

        Assert.Equal("SPO1012", Assert.Throws<SpoObjectSpaceException>(() => space.ReloadObject(foreign)).Code);
        Assert.Equal("SPO1012", Assert.Throws<SpoObjectSpaceException>(() => space.ReloadObject(readOnly)).Code);
        Assert.Throws<ArgumentNullException>(() => space.ReloadObject(null!));

        a.Rank = 10;
        Script.Saving = save => save.Space.ReloadObject(a);
        var reload = Assert.Throws<SpoObjectSpaceException>(space.CommitChanges);
        Assert.Equal("SPO1085", reload.Code);
        Assert.Contains("ReloadObject", reload.Message, StringComparison.Ordinal);
        Script.Saving = save => save.Space.Refresh();
        var refresh = Assert.Throws<SpoObjectSpaceException>(space.CommitChanges);
        Assert.Equal("SPO1085", refresh.Code);
        Assert.Contains("Refresh", refresh.Message, StringComparison.Ordinal);
        Assert.Equal(10, a.Rank);
    }

    [ConformanceFact]
    public void AReloadThatFailsInOnLoadingKeepsTheObjectTrackedWithItsChanges()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var a = space.GetObjectByKey<RlItem>(K(1))!;
        a.Rank = 10;
        ChangeItem(1, "db", 5, 7);
        Script.Fault = "OnLoading";

        Assert.Throws<InvalidOperationException>(() => space.ReloadObject(a));

        Assert.False(a.IsLoading);
        Assert.Same(space, a.SpoOwner);
        Assert.Equal(("a", 10), (a.Name, a.Rank));
        Assert.True(a.SpoHasChanges);
        Script.Fault = null;
        space.ReloadObject(a);
        Assert.Equal(("db", 5), (a.Name, a.Rank));
    }

    [ConformanceFact]
    public void RefreshNotifiesObjectsAppliedBeforeALaterLoadingHookThrows()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var first = space.GetObjectByKey<RlItem>(K(1))!;
        var second = space.GetObjectByKey<RlItem>(K(2))!;
        var notes = new List<string?>();
        first.PropertyChanged += (_, e) => notes.Add(e.PropertyName);
        ChangeItem(1, "changed", 5, 7);
        Script.Fault = "OnLoading";
        Script.FaultItem = second.Name;

        var failure = Assert.Throws<InvalidOperationException>(space.Refresh);

        Assert.Equal("fault in OnLoading", failure.Message);
        Assert.Equal(("changed", 5), (first.Name, first.Rank));
        Assert.Contains(string.Empty, notes);
        Assert.Equal(("b", 2), (second.Name, second.Rank));
    }

    [ConformanceFact]
    public void ReloadNotifiesReferencesRepairedBeforeALoadedHookThrows()
    {
        var model = Model();
        Seed(model);
        using (var seed = Open(model))
        {
            seed.CreateObject<RlLink>(1).Item = seed.GetObjectByKey<RlItem>(K(1));
            seed.CommitChanges();
        }

        using var space = Open(model);
        var item = space.GetObjectByKey<RlItem>(K(1))!;
        space.Delete(item);
        var link = space.GetObjectByKey<RlLink>(1)!;
        Assert.Null(link.Item);
        var notes = new List<string?>();
        link.PropertyChanged += (_, e) => notes.Add(e.PropertyName);
        Script.Fault = "OnLoaded";

        var failure = Assert.Throws<InvalidOperationException>(() => space.ReloadObject(item));

        Assert.Equal("fault in OnLoaded", failure.Message);
        Assert.Same(item, link.Item);
        Assert.Contains(nameof(RlLink.Item), notes);
    }

    // ---- Refresh ----

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RefreshDiscardsEveryChangeAndReadsEveryStoredObjectWithOneQueryPerType(bool async)
    {
        var model = Model();
        Seed(model);
        await using var space = Open(model);
        var a = space.GetObjectByKey<RlItem>(K(1))!;
        var b = space.GetObjectByKey<RlItem>(K(2))!;
        var one = space.GetObjectByKey<RlTag>(1)!;
        var two = space.GetObjectByKey<RlTag>(2)!;
        a.Name = "mine";                              // changed
        one.Label = "mine";                           // changed, another type
        var created = space.CreateObject<RlItem>(K(3)); // new
        space.Delete(two);                            // a delete mark
        ChangeItem(2, "db", 20, 4);
        Db.Execute("UPDATE \"RlTag\" SET \"Label\" = 'db' WHERE \"Id\" = 2");
        _queries.Clear();
        Script.Trace.Clear();

        if (async)
            await space.RefreshAsync();
        else
            space.Refresh();

        // All changes are gone and every stored object has the database values.
        Assert.Equal(("a", 1, 1L), (a.Name, a.Rank, a.Version));
        Assert.Equal(("db", 20, 4L), (b.Name, b.Rank, b.Version));
        Assert.Equal(("one", "db"), (one.Label, two.Label));
        Assert.False(space.IsModified);
        Assert.False(space.IsObjectToDelete(two));
        Assert.Null(created.SpoOwner);
        Assert.Equal("SPO1012", Assert.Throws<SpoObjectSpaceException>(() => space.IsNewObject(created)).Code);
        // One keyed query per entity type.
        Assert.Equal(2, _queries.Count);
        Assert.Equal(["RlItem", "RlTag"], _queries.Select(q => q.Table.Name).Order(StringComparer.Ordinal));
        Assert.All(_queries, q => Assert.IsType<SpoKeyInPredicate>(q.Where));
        // The loading hooks ran for both items.
        Assert.Equal(4, Script.Trace.Count);
        Assert.Contains("loaded db v4", Script.Trace);
        space.CommitChanges();
    }

    [ConformanceFact]
    public void ARowDeletedMeanwhileLeavesTheObjectSpaceWithoutAnError()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var a = space.GetObjectByKey<RlItem>(K(1))!;
        var b = space.GetObjectByKey<RlItem>(K(2))!;
        var one = space.GetObjectByKey<RlTag>(1)!;
        a.Name = "mine";
        Db.Execute($"DELETE FROM \"RlItem\" WHERE \"Id\" = {Db.GuidLiteral(K(1))}");
        using (var other = Open(model))
        {
            other.Delete(other.GetObjectByKey<RlItem>(K(2))!); // soft-deleted: not visible either
            other.CommitChanges();
        }

        space.Refresh();

        Assert.Null(a.SpoOwner);
        Assert.Null(b.SpoOwner);
        Assert.Equal("a", a.Name); // its changes were dropped
        Assert.Same(space, one.SpoOwner);
        Assert.Empty(space.Query<RlItem>().ToList());
        Assert.Equal("SPO1012", Assert.Throws<SpoObjectSpaceException>(() => space.IsModifiedObject(a)).Code);
        space.Refresh(); // nothing of that type is tracked any more: one query, for the tag
        Assert.False(space.IsModified);
    }

    [ConformanceFact]
    public async Task ACancelledOrFailedRefreshChangesNothing()
    {
        var model = Model();
        Seed(model);
        await using var space = Open(model);
        var a = space.GetObjectByKey<RlItem>(K(1))!;
        var one = space.GetObjectByKey<RlTag>(1)!;
        a.Name = "mine";
        var created = space.CreateObject<RlItem>(K(3));
        space.Delete(one);
        ChangeItem(1, "db", 5, 7);
        Script.Trace.Clear();
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => space.RefreshAsync(cancelled.Token));
        space.Cancel();
        Assert.Throws<OperationCanceledException>(space.Refresh);
        // A failure on the second type: the first type's rows were read, and still nothing is applied.
        Db.Execute("ALTER TABLE \"RlTag\" RENAME TO \"RlTagMoved\"");
        Assert.ThrowsAny<Exception>(space.Refresh);
        Db.Execute("ALTER TABLE \"RlTagMoved\" RENAME TO \"RlTag\"");

        Assert.Equal("mine", a.Name);
        Assert.True(a.SpoHasChanges);
        Assert.True(space.IsNewObject(created));
        Assert.True(space.IsObjectToDelete(one));
        Assert.Empty(Script.Trace);

        space.Refresh();
        Assert.Equal("db", a.Name);
    }

    [ConformanceFact]
    public void ManyTrackedObjectsRefreshInChunksUnderTheParameterLimit()
    {
        const int Count = 2_500;
        const int Limit = 600;
        var model = Model(maxParameters: Limit);
        _ = Script;
        using (var seed = Open(model))
        {
            for (var i = 1; i <= Count; i++)
                seed.CreateObject<RlTag>(i).Label = "t" + i;
            seed.CommitChanges();
        }

        using var space = Open(model);
        var tags = space.Query<RlTag>().ToList();
        Assert.Equal(Count, tags.Count);
        tags[0].Label = "mine";
        Db.Execute("UPDATE \"RlTag\" SET \"Label\" = 'db' WHERE \"Id\" = 2500");
        Db.Execute("DELETE FROM \"RlTag\" WHERE \"Id\" = 1300");
        _queries.Clear();

        space.Refresh();

        // 2 500 keys in chunks of at most 600: five statements, none over the limit.
        Assert.Equal(5, _queries.Count);
        Assert.All(_queries, q => Assert.InRange(Assert.IsType<SpoKeyInPredicate>(q.Where).Keys.Count, 1, Limit));
        Assert.Equal(Count, _queries.Sum(q => ((SpoKeyInPredicate)q.Where!).Keys.Count));
        Assert.Equal("t1", tags[0].Label);
        Assert.Equal("db", tags[Count - 1].Label);
        Assert.Null(tags[1299].SpoOwner);
        Assert.Equal(Count - 1, tags.Count(t => t.SpoOwner is not null));
        Assert.False(space.IsModified);
    }

    [ConformanceTheory]
    [InlineData("en", "no longer exists or is deleted, so it cannot be reloaded", "is new and was never committed, so there is no row to reload")]
    [InlineData("de", "existiert nicht mehr oder ist gelöscht", "ist neu und wurde nie gespeichert")]
    [InlineData("es", "ya no existe o está eliminada", "es nuevo y nunca se confirmó")]
    [InlineData("hr", "više ne postoji ili je obrisan", "je nov i nikad nije spremljen")]
    public void TheMessagesAreLocalized(string culture, string rowGone, string newObject)
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var a = space.GetObjectByKey<RlItem>(K(1))!;
        var created = space.CreateObject<RlItem>(K(3));
        Db.Execute($"DELETE FROM \"RlItem\" WHERE \"Id\" = {Db.GuidLiteral(K(1))}");
        var previous = System.Globalization.CultureInfo.CurrentUICulture;
        System.Globalization.CultureInfo.CurrentUICulture = new System.Globalization.CultureInfo(culture);
        try
        {
            Assert.Contains(rowGone, Assert.Throws<SpoObjectSpaceException>(() => space.ReloadObject(a)).Message, StringComparison.Ordinal);
            Assert.Contains(newObject, Assert.Throws<SpoObjectSpaceException>(() => space.ReloadObject(created)).Message, StringComparison.Ordinal);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentUICulture = previous;
        }
    }
}
