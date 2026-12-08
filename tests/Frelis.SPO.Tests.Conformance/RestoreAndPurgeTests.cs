using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>What the hooks of the entities below saw and do, per test.</summary>
public sealed class RpHooks
{
    public List<string> Trace { get; } = [];

    public Action<SpoSavingContext>? Saving { get; set; }
}

public static class RpScript
{
    private static readonly AsyncLocal<RpHooks?> Current = new();

    /// <summary>The script of the running test; a test reads it before its first commit, so it is created in the test's own flow.</summary>
    public static RpHooks Now => Current.Value ??= new RpHooks();
}

// Soft delete and a version.
[SpoEntity("c4f6161a-da1e-4da3-bb0e-58be93ec17e5")]
public partial class RpDoc : SPOBaseObject
{
    [SpoField(1)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";

    protected override void OnSaving(SpoSavingContext save)
    {
        RpScript.Now.Trace.Add($"saving {Title} deleted={IsDeleted}");
        RpScript.Now.Saving?.Invoke(save);
    }

    protected override void OnSavingServer(SpoSavingContext save) => RpScript.Now.Trace.Add("server " + Title);

    protected override void OnSaved() => RpScript.Now.Trace.Add($"saved {Title} deleted={IsDeleted}");

    protected override void OnDeleting(SpoDeletingContext delete) => RpScript.Now.Trace.Add($"deleting {Title} soft={delete.IsSoftDelete} purge={delete.IsPurge}");

    protected override void OnDeleted() => RpScript.Now.Trace.Add("deleted " + Title);
}

// Soft delete without a version: a purge that finds no row is "row missing".
[SpoEntity("e7638c53-1ba2-4e6b-91d8-84fbfa696a7a")]
[SpoVersioning(false)]
public partial class RpMemo : SPOBaseObject
{
    [SpoField(1)] public string Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); } = "";
}

// A lite class: no soft delete at all.
[SpoEntity("44d28618-8caf-47d0-bf93-96aeecdfdc9c")]
public partial class RpNote : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); } = "";
}

// A full class with soft delete switched off.
[SpoEntity("d28219dd-7402-4569-8643-09608da9e08e")]
[SpoSoftDelete(false)]
public partial class RpPlain : SPOBaseObject
{
    [SpoField(1)] public string Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); } = "";
}

public sealed class RestoreModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [RpDoc.SpoMetadata, RpMemo.SpoMetadata, RpNote.SpoMetadata, RpPlain.SpoMetadata];
}

/// <summary><c>Restore</c>, <c>Purge</c> and <c>OnlyDeleted()</c> (card P1.F5.6, D-80, D-77, D-110, D-123).</summary>
public abstract class RestoreAndPurgeTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly List<string> _writes = [];
    private readonly FakeTime _time = new(new DateTimeOffset(2026, 11, 13, 9, 0, 0, TimeSpan.Zero));

    private SpoModel Model() => new SpoModelBuilder().AddModule<RestoreModule>().UseTimeProvider(_time)
        .Build(CommitFaultProvider.Wrap(NewProvider(), onWrite: _writes.Add));

    private static RpHooks Script => RpScript.Now;

    private static Guid K(int n) => Guid.Parse($"0198a7c2-5b1e-7c3d-9a4f-00000000004{n}");

    // Docs "live" (key 1) and "gone" (key 2, soft-deleted by user "del"); a memo, soft-deleted.
    private void Seed(SpoModel model)
    {
        _ = Script;
        using (var space = Db.OpenObjectSpace(model, SpoExecutionContext.Create(b => b.UserId = "del")))
        {
            space.CreateObject<RpDoc>(K(1)).Title = "live";
            var gone = space.CreateObject<RpDoc>(K(2));
            gone.Title = "gone";
            var memo = space.CreateObject<RpMemo>(K(3));
            memo.Text = "memo";
            space.CommitChanges();
            space.Delete(gone);
            space.Delete(memo);
            space.CommitChanges();
        }

        _time.Now = _time.Now.AddHours(1);
        _writes.Clear();
        Script.Trace.Clear();
    }

    private IReadOnlyList<object?> Raw(Guid id) => Db.Rows(
        $"SELECT \"IsDeleted\", \"DeletedAt\", \"DeletedBy\", \"Version\", \"ModifiedAt\", \"ModifiedBy\" FROM \"RpDoc\" WHERE \"Id\" = {Db.GuidLiteral(id)}").Single();

    private long Count(string table) => Convert.ToInt64(Db.Scalar($"SELECT count(*) FROM \"{table}\""), System.Globalization.CultureInfo.InvariantCulture);

    // ---- OnlyDeleted ----

    [ConformanceFact]
    public async Task OnlyDeletedReturnsOnlyTheDeletedRows()
    {
        var model = Model();
        Seed(model);
        await using var space = Open(model);

        Assert.Equal(["gone"], space.Query<RpDoc>().OnlyDeleted().Select(d => d.Title).ToList());
        Assert.Equal(["live"], space.Query<RpDoc>().Select(d => d.Title).ToList());
        Assert.Equal(["gone", "live"], space.Query<RpDoc>().IncludeDeleted().OrderBy(d => d.Title).Select(d => d.Title).ToList());
        var gone = (await space.Query<RpDoc>().OnlyDeleted().ToListAsync()).Single();
        Assert.True(gone.IsDeleted);
        Assert.Same(space, gone.SpoOwner); // tracked like any query result
        Assert.Equal(1, space.Query<RpDoc>().OnlyDeleted().Count());
        Assert.Same(gone, space.Query<RpDoc>().OnlyDeleted().Single(d => d.Title == "gone"));
        Assert.Null(space.Query<RpDoc>().OnlyDeleted().FirstOrDefault(d => d.Title == "live"));
        // With both markers the narrower one wins.
        Assert.Same(gone, space.Query<RpDoc>().IncludeDeleted().OnlyDeleted().Single());
    }

    [ConformanceFact]
    public void OnlyDeletedOnAClassWithoutSoftDeleteIsNotSupported()
    {
        using var space = Open(Model());

        Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<RpNote>().OnlyDeleted().ToList()).Code);
        Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<RpPlain>().OnlyDeleted().ToList()).Code);
        Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<RpPlain>().IncludeDeleted().ToList()).Code);
    }

    // ---- Restore ----

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RestoreMakesTheRowLiveAgainAsAChangeWithItsHooks(bool async)
    {
        var model = Model();
        Seed(model);
        await using var space = Db.OpenObjectSpace(model, SpoExecutionContext.Create(b => b.UserId = "res"));
        var gone = space.Query<RpDoc>().OnlyDeleted().Single();
        Assert.Equal((true, 2L, "del"), (gone.IsDeleted, gone.Version, gone.DeletedBy));

        space.Restore(gone);

        // It is a pending change, and nothing moved in memory yet.
        Assert.True(space.IsModified);
        Assert.True(space.IsModifiedObject(gone));
        Assert.False(space.IsObjectToDelete(gone));
        Assert.True(gone.IsDeleted);
        if (async)
            await space.CommitChangesAsync();
        else
            space.CommitChanges();

        Assert.Equal((false, null, null, 3L), (gone.IsDeleted, gone.DeletedAt, gone.DeletedBy, gone.Version));
        Assert.Equal(_time.Now.UtcDateTime, gone.ModifiedAt);
        Assert.Equal("res", gone.ModifiedBy);
        var row = Raw(K(2));
        Assert.False(Db.ToBoolean(row[0]!));
        Assert.Null(row[1]);
        Assert.Null(row[2]);
        Assert.Equal(3L, Convert.ToInt64(row[3], System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal("res", row[5]);
        // One UPDATE; the saving hooks ran for it, not the deleting ones.
        var write = Assert.Single(_writes);
        Assert.StartsWith("update RpDoc: ", write, StringComparison.Ordinal);
        Assert.Contains("IsDeleted", write, StringComparison.Ordinal);
        Assert.Equal(["saving gone deleted=True", "server gone", "saved gone deleted=False"], Script.Trace);
        Assert.False(space.IsModified);
        // A query without IncludeDeleted returns it again.
        Assert.Equal(["gone", "live"], space.Query<RpDoc>().OrderBy(d => d.Title).Select(d => d.Title).ToList());
        using var read = Open(model);
        Assert.NotNull(read.GetObjectByKey<RpDoc>(K(2)));
    }

    [ConformanceFact]
    public void RestoreSavesOtherChangesOfTheObjectInTheSameUpdate()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var gone = space.Query<RpDoc>().OnlyDeleted().Single();
        gone.Title = "back";

        space.Restore(gone);
        space.CommitChanges();

        Assert.Single(_writes);
        Assert.Equal("back", Db.Scalar($"SELECT \"Title\" FROM \"RpDoc\" WHERE \"Id\" = {Db.GuidLiteral(K(2))}"));
        Assert.False(Db.ToBoolean(Raw(K(2))[0]!));
    }

    [ConformanceFact]
    public void ARestoreWithAVersionConflictWritesNothingAndStaysPending()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var gone = space.Query<RpDoc>().OnlyDeleted().Single();
        space.Restore(gone);
        Db.Execute($"UPDATE \"RpDoc\" SET \"Version\" = 9 WHERE \"Id\" = {Db.GuidLiteral(K(2))}");

        Assert.Equal("SPO1017", Assert.Throws<SpoConcurrencyException>(space.CommitChanges).Code);

        Assert.True(Db.ToBoolean(Raw(K(2))[0]!));
        Assert.True(gone.IsDeleted); // what the commit stamped was taken back
        Assert.Equal("del", gone.DeletedBy);
        Assert.True(space.IsModifiedObject(gone)); // the mark is still pending
        Db.Execute($"UPDATE \"RpDoc\" SET \"Version\" = 2 WHERE \"Id\" = {Db.GuidLiteral(K(2))}");
        space.CommitChanges();
        Assert.False(Db.ToBoolean(Raw(K(2))[0]!));
    }

    // ---- Purge ----

    [ConformanceTheory]
    [InlineData("deleted", false)]
    [InlineData("deleted", true)]
    [InlineData("marked", false)]
    [InlineData("marked", true)]
    public async Task PurgeRemovesTheRowWithOneDeleteAndRunsTheDeleteHooks(string state, bool async)
    {
        var model = Model();
        Seed(model);
        await using var space = Open(model);
        RpDoc doc;
        if (state == "deleted")
        {
            doc = space.Query<RpDoc>().OnlyDeleted().Single();
        }
        else
        {
            doc = space.GetObjectByKey<RpDoc>(K(1))!;
            space.Delete(doc); // marked for delete in this unit
        }

        space.Purge(doc);

        Assert.True(space.IsObjectToDelete(doc));
        Assert.True(space.IsModified);
        if (async)
            await space.CommitChangesAsync();
        else
            space.CommitChanges();

        // One DELETE and no UPDATE before it.
        Assert.Equal(["delete RpDoc"], _writes);
        Assert.Equal(1, Count("RpDoc"));
        Assert.Equal([$"deleting {doc.Title} soft=False purge=True", "deleted " + doc.Title], Script.Trace);
        Assert.Null(doc.SpoOwner);
        Assert.Equal(state == "deleted" ? ["live"] : ["gone"], space.Query<RpDoc>().IncludeDeleted().Select(d => d.Title).ToList());
    }

    [ConformanceFact]
    public void APurgeWithAVersionConflictRollsBackAndStaysPending()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var gone = space.Query<RpDoc>().OnlyDeleted().Single();
        var live = space.GetObjectByKey<RpDoc>(K(1))!;
        live.Title = "changed";
        space.Purge(gone);
        Db.Execute($"UPDATE \"RpDoc\" SET \"Version\" = 9 WHERE \"Id\" = {Db.GuidLiteral(K(2))}");

        var conflict = Assert.Throws<SpoConcurrencyException>(space.CommitChanges);

        Assert.Equal("SPO1017", conflict.Code);
        Assert.Equal(2, Count("RpDoc"));
        Assert.Equal("live", Db.Scalar($"SELECT \"Title\" FROM \"RpDoc\" WHERE \"Id\" = {Db.GuidLiteral(K(1))}")); // the update before it was rolled back
        Assert.True(space.IsObjectToDelete(gone));
        Assert.Same(space, gone.SpoOwner);
    }

    [ConformanceFact]
    public void APurgeThatFindsNoRowIsRowMissingForAClassWithoutAVersion()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var memo = space.Query<RpMemo>().OnlyDeleted().Single();
        space.Purge(memo);
        Db.Execute("DELETE FROM \"RpMemo\"");

        var missing = Assert.Throws<SpoObjectSpaceException>(space.CommitChanges);

        Assert.Equal("SPO1021", missing.Code);
        Assert.Equal((SpoKeyValue)K(3), missing.Key);
        Assert.True(space.IsObjectToDelete(memo));
    }

    // ---- errors ----

    [ConformanceFact]
    public void RestoreAndPurgeRefuseAnObjectThatIsNotDeleted()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var live = space.GetObjectByKey<RpDoc>(K(1))!;
        var created = space.CreateObject<RpDoc>(K(5));
        created.Title = "secret-title";

        var restoreLive = Assert.Throws<SpoObjectSpaceException>(() => space.Restore(live));
        var purgeLive = Assert.Throws<SpoObjectSpaceException>(() => space.Purge(live));

        Assert.Equal("SPO1094", restoreLive.Code);
        Assert.Equal(SpoObjectSpaceException.NotDeleted, purgeLive.Code);
        Assert.Contains(nameof(RpDoc), restoreLive.Message, StringComparison.Ordinal);
        Assert.Equal("SPO1094", Assert.Throws<SpoObjectSpaceException>(() => space.Restore(created)).Code);
        var purgeNew = Assert.Throws<SpoObjectSpaceException>(() => space.Purge(created));
        Assert.Equal("SPO1094", purgeNew.Code);
        Assert.DoesNotContain("secret-title", purgeNew.Message, StringComparison.Ordinal);
        // A delete mark alone is nothing to restore: Rollback undoes it.
        space.Delete(live);
        Assert.Equal("SPO1094", Assert.Throws<SpoObjectSpaceException>(() => space.Restore(live)).Code);
        Assert.True(space.IsObjectToDelete(live));
        // Not tracked.
#pragma warning disable SPO0047 // on purpose: the test needs an object that belongs to no ObjectSpace
        Assert.Equal("SPO1012", Assert.Throws<SpoObjectSpaceException>(() => space.Restore(new RpDoc())).Code);
#pragma warning restore SPO0047
        Assert.Equal("SPO1012", Assert.Throws<SpoObjectSpaceException>(() => space.Purge(space.Query<RpDoc>().ReadOnly().OnlyDeleted().Single())).Code);
        Assert.Throws<ArgumentNullException>(() => space.Restore(null!));
        Assert.Throws<ArgumentNullException>(() => space.Purge(null!));
    }

    [ConformanceFact]
    public void RestoreAndPurgeOnAClassWithoutSoftDeleteNameTheCallAndTheClass()
    {
        var model = Model();
        using var space = Open(model);
        var note = space.CreateObject<RpNote>();
        note.Text = "secret-text";
        var plain = space.CreateObject<RpPlain>();
        space.CommitChanges();

        foreach (var (obj, name) in new (SPOLiteObject, string)[] { (note, nameof(RpNote)), (plain, nameof(RpPlain)) })
        {
            var restore = Assert.Throws<SpoQueryNotSupportedException>(() => space.Restore(obj));
            var purge = Assert.Throws<SpoQueryNotSupportedException>(() => space.Purge(obj));
            Assert.Equal(("SPO1013", "Restore"), (restore.Code, restore.Operator));
            Assert.Equal(("SPO1013", "Purge"), (purge.Code, purge.Operator));
            Assert.Contains(name, restore.Message, StringComparison.Ordinal);
            Assert.Contains(name, purge.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("secret-text", purge.Message, StringComparison.Ordinal);
        }

        // Also when the object is marked for delete: its Delete already removes the row.
        space.Delete(note);
        Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() => space.Purge(note)).Code);
    }

    // ---- the marks ----

    [ConformanceFact]
    public void ARejectedOrFailedCommitKeepsTheMarkAndRollbackClearsIt()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var gone = space.Query<RpDoc>().OnlyDeleted().Single();
        var live = space.GetObjectByKey<RpDoc>(K(1))!;
        space.Restore(gone);
        space.Delete(live);
        space.Purge(live);

        Script.Saving = save => save.Reject("no", "not now");
        Assert.Equal("SPO1081", Assert.Throws<SpoCommitRejectedException>(space.CommitChanges).Code);
        Script.Saving = _ => throw new InvalidOperationException("fails");
        Assert.Throws<InvalidOperationException>(space.CommitChanges);

        // Both marks are still pending, and listed.
        Assert.Empty(_writes);
        Assert.True(space.IsModifiedObject(gone));
        Assert.True(space.IsObjectToDelete(live));
        Assert.Equal(2, space.ModifiedObjects.Count);
        Assert.True(gone.IsDeleted);

        space.Rollback();

        Assert.False(space.IsModified);
        Assert.False(space.IsObjectToDelete(live));
        Assert.False(space.IsModifiedObject(gone));
        Script.Saving = null;
        space.CommitChanges();
        Assert.Empty(_writes);
        Assert.Equal(2, Count("RpDoc"));
        Assert.True(Db.ToBoolean(Raw(K(2))[0]!));
    }

    [ConformanceFact]
    public void TheLaterOfRestorePurgeAndDeleteDecides()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var gone = space.Query<RpDoc>().OnlyDeleted().Single();

        space.Purge(gone);
        space.Restore(gone);
        Assert.False(space.IsObjectToDelete(gone));
        space.Restore(gone); // twice is the same
        space.Purge(gone);
        Assert.True(space.IsObjectToDelete(gone));
        space.Restore(gone);
        space.CommitChanges();

        Assert.StartsWith("update RpDoc", Assert.Single(_writes), StringComparison.Ordinal);
        Assert.False(gone.IsDeleted);
        Assert.Same(space, gone.SpoOwner);
    }

    [ConformanceTheory]
    [InlineData("en", "is not deleted: Restore needs an object that was loaded as deleted", "'Purge' is not supported for")]
    [InlineData("de", "ist nicht gelöscht: Restore braucht ein Objekt", "'Purge' wird für")]
    [InlineData("es", "no está eliminado: Restore necesita un objeto", "'Purge' no se admite para")]
    [InlineData("hr", "nije obrisan: Restore treba objekt", "'Purge' nije podržan za")]
    public void TheMessagesAreLocalized(string culture, string notDeleted, string noSoftDelete)
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var live = space.GetObjectByKey<RpDoc>(K(1))!;
        var note = space.CreateObject<RpNote>();
        var previous = System.Globalization.CultureInfo.CurrentUICulture;
        System.Globalization.CultureInfo.CurrentUICulture = new System.Globalization.CultureInfo(culture);
        try
        {
            Assert.Contains(notDeleted, Assert.Throws<SpoObjectSpaceException>(() => space.Restore(live)).Message, StringComparison.Ordinal);
            Assert.Contains(noSoftDelete, Assert.Throws<SpoQueryNotSupportedException>(() => space.Purge(note)).Message, StringComparison.Ordinal);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentUICulture = previous;
        }
    }
}
