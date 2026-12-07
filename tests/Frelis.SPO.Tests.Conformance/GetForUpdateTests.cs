using System.Globalization;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

public sealed class GetForUpdateModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [Person.SpoMetadata, LiteNote.SpoMetadata, FoCode.SpoMetadata, DhDoc.SpoMetadata, DhItem.SpoMetadata];
}

/// <summary>
/// <c>GetForUpdate</c> (D-86, card P1.F7.3): where it may be called, what it returns, and what it does to an object the ObjectSpace
/// already tracks. What two transactions do to each other is in <see cref="RowLockTests"/>, on the providers that lock rows.
/// </summary>
/// <remarks>The write log has one entry "lock &lt;mode&gt; &lt;table&gt;" per locked read; a read without a lock leaves none.</remarks>
public abstract class GetForUpdateTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly FakeTime _time = new(new DateTimeOffset(2026, 7, 1, 9, 0, 0, TimeSpan.Zero));
    private readonly List<string> _log = [];
    private SpoModel? _model;

    private SpoModel Model => _model ??= new SpoModelBuilder().AddModule<GetForUpdateModule>().UseTimeProvider(_time)
        .Build(new CommitFaultProvider(NewProvider(), onWrite: _log.Add));

    private ISpoObjectSpace Open() => Model.OpenObjectSpace(Db);

    private Guid Seed(string name)
    {
        using var space = Open();
        var created = space.CreateObject<Person>();
        (created.Name, created.Balance, created.Level, created.Joined) = (name, 1m, Tier.Basic, DateTimeOffset.UnixEpoch);
        space.CommitChanges();
        _log.Clear();
        return created.Id;
    }

    private List<string> Locks => [.. _log.Where(entry => entry.StartsWith("lock ", StringComparison.Ordinal))];

    [ConformanceTheory]
    [InlineData(SpoLockMode.None)]
    [InlineData(SpoLockMode.Shared)]
    [InlineData(SpoLockMode.Exclusive)]
    public async Task InsideABlockTheRowIsReadInEveryModeAndTracked(SpoLockMode mode)
    {
        var id = Seed("ann");
        await using var space = Open();
        Person? sync = null, async = null;

        space.ExecuteInTransaction(_ =>
        {
            sync = space.GetForUpdate<Person>(id, mode);
            Assert.Same(sync, space.GetObjectByKey<Person>(id));
        });
        await space.ExecuteInTransactionAsync(async _ => async = await space.GetForUpdateAsync<Person>(id, mode, TimeSpan.FromSeconds(2)));

        Assert.Equal("ann", sync!.Name);
        Assert.Same(sync, async);
        Assert.False(space.IsModified);
        // A locked read asks the provider for the lock; a read without a lock is a plain read.
        Assert.Equal(mode == SpoLockMode.None ? [] : [$"lock {mode} Person", $"lock {mode} Person"], Locks);
    }

    [ConformanceFact]
    public void AMissingOrSoftDeletedRowIsNull()
    {
        var deleted = Seed("deleted");
        using (var remove = Open())
        {
            remove.Delete(remove.GetObjectByKey<Person>(deleted)!);
            remove.CommitChanges();
        }
        using var space = Open();

        space.ExecuteInTransaction(_ =>
        {
            Assert.Null(space.GetForUpdate<Person>(Guid.NewGuid(), SpoLockMode.Exclusive));
            Assert.Null(space.GetForUpdate<Person>(deleted, SpoLockMode.Exclusive));
            Assert.Null(space.GetForUpdate<Person>(deleted, SpoLockMode.None));
            Assert.Null(space.GetForUpdate<LiteNote>(Guid.NewGuid(), SpoLockMode.Shared));
        });

        Assert.Empty(space.ModifiedObjects);
    }

    [ConformanceTheory]
    [InlineData("en", "GetForUpdate needs an open transaction")]
    [InlineData("de", "GetForUpdate braucht eine offene Transaktion")]
    [InlineData("es", "GetForUpdate necesita una transacción abierta")]
    [InlineData("hr", "GetForUpdate treba otvorenu transakciju")]
    public async Task OutsideATransactionTheCallIsRefusedAndNothingIsRead(string culture, string expected)
    {
        var id = Seed("ann");
        await using var space = Open();
        var previous = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = new CultureInfo(culture);
        try
        {
            var error = Assert.Throws<SpoObjectSpaceException>(() => space.GetForUpdate<Person>(id, SpoLockMode.Exclusive));
            Assert.Equal("SPO1112", error.Code);
            Assert.Equal(SpoObjectSpaceException.LockOutsideTransaction, error.Code);
            Assert.StartsWith(expected, error.Message, StringComparison.Ordinal);
            Assert.Equal("SPO1112", (await Assert.ThrowsAsync<SpoObjectSpaceException>(() => space.GetForUpdateAsync<Person>(id, SpoLockMode.None))).Code);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }

        Assert.Empty(_log);
        Assert.Empty(space.ModifiedObjects);
    }

    [ConformanceFact]
    public void ATrackedObjectWithoutChangesIsRefreshedFromTheLockedRow()
    {
        var id = Seed("ann");
        using var space = Open();
        var ann = space.GetObjectByKey<Person>(id)!;
        Db.Execute("UPDATE \"Person\" SET \"Name\" = 'changed elsewhere', \"Version\" = 5"); // another connection saved the row meanwhile

        space.ExecuteInTransaction(_ =>
        {
            Assert.Same(ann, space.GetForUpdate<Person>(id, SpoLockMode.Exclusive));
            Assert.Equal(("changed elsewhere", 5L), (ann.Name, ann.Version));
            Assert.False(space.IsModifiedObject(ann));
            // What the locked read showed can be changed and saved in the same block.
            ann.Name = "mine";
            space.CommitChanges();
        });

        using var check = Open();
        Assert.Equal(("mine", 6L), (check.GetObjectByKey<Person>(id)!.Name, check.GetObjectByKey<Person>(id)!.Version));
    }

    [ConformanceFact]
    public void ATrackedObjectWithChangesKeepsThemWhenTheRowIsStillTheOneItRead()
    {
        var id = Seed("ann");
        using var space = Open();
        var ann = space.GetObjectByKey<Person>(id)!;
        ann.Name = "pending";

        space.ExecuteInTransaction(_ =>
        {
            Assert.Same(ann, space.GetForUpdate<Person>(id, SpoLockMode.Exclusive));
            // Not reloaded: the change is still there and still pending.
            Assert.Equal("pending", ann.Name);
            Assert.True(space.IsModifiedObject(ann));
            Assert.Equal("ann", space.GetOriginalValue(ann, nameof(Person.Name)));
            space.CommitChanges();
        });

        using var check = Open();
        Assert.Equal("pending", check.GetObjectByKey<Person>(id)!.Name);
    }

    [ConformanceFact]
    public void ATrackedObjectWithChangesAndANewerRowIsAConflictAndNeverASilentReload()
    {
        var id = Seed("ann");
        using var space = Open();
        var ann = space.GetObjectByKey<Person>(id)!;
        ann.Name = "pending";
        Db.Execute("UPDATE \"Person\" SET \"Name\" = 'changed elsewhere', \"Version\" = 5");

        space.ExecuteInTransaction(_ =>
        {
            var conflict = Assert.Throws<SpoConcurrencyException>(() => space.GetForUpdate<Person>(id, SpoLockMode.Exclusive));
            Assert.Same(ann, conflict.Object);
            // The object is untouched: the user's value and the version it was read with.
            Assert.Equal(("pending", 1L), (ann.Name, ann.Version));
            Assert.True(space.IsModifiedObject(ann));
            // The transaction is usable.
            Assert.Equal(1, space.Query<Person>().Count());
        });

        using var check = Open();
        Assert.Equal("changed elsewhere", check.GetObjectByKey<Person>(id)!.Name);
    }

    [ConformanceFact]
    public void AnObjectTheBlockWroteIsOnlyLocked()
    {
        var id = Seed("ann");
        using var space = Open();
        var ann = space.GetObjectByKey<Person>(id)!;
        Person? fresh = null;

        space.ExecuteInTransaction(_ =>
        {
            ann.Name = "written";
            fresh = space.CreateObject<Person>();
            (fresh.Name, fresh.Joined) = ("fresh", DateTimeOffset.UnixEpoch);
            space.CommitChanges();
            _log.Clear();

            // The rows have the block's values and the block's version: no conflict, no reload.
            Assert.Same(ann, space.GetForUpdate<Person>(id, SpoLockMode.Exclusive));
            Assert.Same(fresh, space.GetForUpdate<Person>(fresh.Id, SpoLockMode.Shared));
            Assert.Equal(("written", 2L), (ann.Name, ann.Version));
            Assert.Equal("ann", space.GetOriginalValue(ann, nameof(Person.Name))); // still the value from before the block
            Assert.True(space.IsNewObject(fresh));
            Assert.Equal(2, Locks.Count);

            // Written and changed again: still no reload.
            ann.Name = "again";
            Assert.Same(ann, space.GetForUpdate<Person>(id, SpoLockMode.Exclusive));
            Assert.Equal("again", ann.Name);
        });
    }

    [ConformanceFact]
    public void ANewObjectAndAnObjectMarkedForDeleteNeedNoRow()
    {
        var doomedId = Seed("doomed");
        using var space = Open();
        var doomed = space.GetObjectByKey<Person>(doomedId)!;
        var unsaved = space.CreateObject<Person>();
        (unsaved.Name, unsaved.Joined) = ("unsaved", DateTimeOffset.UnixEpoch);
        space.Delete(doomed);

        space.ExecuteInTransaction(_ =>
        {
            // A new object has no row to lock: it is returned as it is, and nothing is read.
            Assert.Same(unsaved, space.GetForUpdate<Person>(unsaved.Id, SpoLockMode.Exclusive));
            Assert.Empty(Locks);
            // An object marked for delete is not found, as for GetObjectByKey.
            Assert.Null(space.GetForUpdate<Person>(doomedId, SpoLockMode.Exclusive));
        });

        Assert.True(space.IsNewObject(unsaved));
        Assert.True(space.IsObjectToDelete(doomed));
    }

    [ConformanceFact]
    public void ATrackedObjectWhoseRowIsGoneLeavesTheObjectSpace()
    {
        using var seed = Open();
        var noteId = seed.CreateObject<LiteNote>(Guid.NewGuid()).Id;
        seed.CommitChanges();
        using var space = Open();
        var note = space.GetObjectByKey<LiteNote>(noteId)!;
        var changedId = Guid.NewGuid();
        var changed = space.CreateObject<LiteNote>(changedId);
        space.CommitChanges();
        changed.Text = "pending";
        Db.Execute("DELETE FROM \"LiteNote\""); // another connection deleted both rows

        space.ExecuteInTransaction(_ =>
        {
            // Without changes: nothing is lost, the object just leaves.
            Assert.Null(space.GetForUpdate<LiteNote>(noteId, SpoLockMode.Exclusive));
            Assert.Null(space.GetObjectByKey<LiteNote>(noteId));
            // With changes: an error, never a silent discard. A class without a version reports the missing row.
            var missing = Assert.Throws<SpoObjectSpaceException>(() => space.GetForUpdate<LiteNote>(changedId, SpoLockMode.Exclusive));
            Assert.Equal(SpoObjectSpaceException.RowMissing, missing.Code);
            Assert.Equal("pending", changed.Text);
        });

        Assert.NotNull(note);
    }

    [ConformanceFact]
    public void AHostileKeyStaysAValue()
    {
        const string Hostile = "x'; DROP TABLE \"FoCode\"; --";
        using var space = Open();
        var code = space.CreateObject<FoCode>(Hostile);
        code.Label = "kept";
        space.CommitChanges();

        using var other = Open();
        other.ExecuteInTransaction(_ =>
        {
            Assert.Equal("kept", other.GetForUpdate<FoCode>(Hostile, SpoLockMode.Exclusive)!.Label);
            Assert.Null(other.GetForUpdate<FoCode>("' OR '1'='1", SpoLockMode.Shared, SpoLockWait.NoWait));
            Assert.Null(other.GetForUpdate<FoCode>("x\"; --", SpoLockMode.None));
        });

        Assert.Equal(1L, Convert.ToInt64(Db.Scalar("SELECT count(*) FROM \"FoCode\""), CultureInfo.InvariantCulture));
    }

    [ConformanceFact]
    public void AServerHookMayLockInThePlainCommitsTransactionAndASavingHookMayNot()
    {
        var script = DhScript.Now;
        using var space = Open();
        var item = space.CreateObject<DhItem>();
        item.Label = "counter";
        space.CommitChanges();
        _log.Clear();
        var doc = space.CreateObject<DhDoc>();
        doc.Number = "D-1";
        DhItem? locked = null;
        Exception? refused = null;
        // OnSaving runs before the transaction exists; OnSavingServer runs inside it (D-123).
        script.Saving = (_, save) => refused ??= Record.Exception(() => save.Space.GetForUpdate<DhItem>(item.Id, SpoLockMode.Exclusive));
        script.Server = (_, save) => locked = save.Space.GetForUpdate<DhItem>(item.Id, SpoLockMode.Exclusive);

        space.CommitChanges();

        Assert.Equal(SpoObjectSpaceException.LockOutsideTransaction, (refused as SpoObjectSpaceException)?.Code);
        Assert.Same(item, locked);
        Assert.Equal(["lock Exclusive DhItem"], Locks);
        Assert.False(space.IsModified);
    }

    [ConformanceFact]
    public void InsideABlockASavingHookMayLockToo()
    {
        var script = DhScript.Now;
        using var space = Open();
        var item = space.CreateObject<DhItem>();
        item.Label = "counter";
        space.CommitChanges();
        DhItem? locked = null;
        script.Saving = (_, save) => locked = save.Space.GetForUpdate<DhItem>(item.Id, SpoLockMode.Shared);

        space.ExecuteInTransaction(_ =>
        {
            space.CreateObject<DhDoc>().Number = "D-1";
            space.CommitChanges(); // the block's transaction is open while the hook runs
        });

        Assert.Same(item, locked);
    }

    [ConformanceFact]
    public void AWaitMustBeBoundedAndAModeMustBeOne()
    {
        using var space = Open();
        Assert.Throws<ArgumentException>(() => new SpoLockWait(Timeout.InfiniteTimeSpan));
        Assert.Throws<ArgumentException>(() => new SpoLockWait(TimeSpan.FromMilliseconds(int.MaxValue + 1d)));
        Assert.Throws<ArgumentOutOfRangeException>(() => space.GetForUpdate<Person>(Guid.NewGuid(), (SpoLockMode)9));
        Assert.Throws<ArgumentNullException>(() => space.GetForUpdate<Person>(null!, SpoLockMode.None));
        Assert.True(SpoLockWait.NoWait.IsNoWait);
        Assert.True(((SpoLockWait)TimeSpan.Zero).IsNoWait);
        Assert.Throws<InvalidOperationException>(() => SpoLockWait.NoWait.Milliseconds);
        Assert.Equal(1L, new SpoLockWait(TimeSpan.FromTicks(1)).Milliseconds); // never 0, which a database may read as "for ever"
        Assert.Equal(1500L, ((SpoLockWait)TimeSpan.FromSeconds(1.5)).Milliseconds);
        Assert.Equal(int.MaxValue, new SpoLockWait(TimeSpan.FromMilliseconds(int.MaxValue)).Milliseconds);
    }
}
