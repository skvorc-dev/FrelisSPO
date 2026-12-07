using System.Globalization;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

public sealed class InnerCommitModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [Person.SpoMetadata, LiteNote.SpoMetadata, DhDoc.SpoMetadata, DhItem.SpoMetadata, MmPost.SpoMetadata, MmTag.SpoMetadata];
}

/// <summary>
/// Commits inside a transaction block (D-86, card P1.F7.2a): each writes behind its savepoint and is not accepted; the objects keep
/// a record of what the block wrote until the block ends, which then accepts them or puts them back.
/// </summary>
/// <remarks>The write log names the statement, the table and the columns an UPDATE sets, never a value.</remarks>
public abstract class InnerCommitTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly FakeTime _time = new(new DateTimeOffset(2026, 7, 1, 9, 0, 0, TimeSpan.Zero));
    private readonly List<string> _writes = [];
    private SpoModel? _model;

    private sealed class Stop : Exception;

    private SpoModel Model => _model ??= new SpoModelBuilder().AddModule<InnerCommitModule>().UseTimeProvider(_time)
        .Build(new CommitFaultProvider(NewProvider(), onWrite: _writes.Add));

    private ISpoObjectSpace Open() => Model.OpenObjectSpace(Db);

    private static Person NewPerson(ISpoObjectSpace space, string name)
    {
        var created = space.CreateObject<Person>();
        created.Name = name;
        created.Balance = 1m;
        created.Level = Tier.Basic;
        created.Joined = DateTimeOffset.UnixEpoch;
        return created;
    }

    private Guid Seed(string name)
    {
        using var space = Open();
        var id = NewPerson(space, name).Id;
        space.CommitChanges();
        _writes.Clear();
        return id;
    }

    private T Stored<T>(Func<ISpoObjectSpace, T> read)
    {
        using var check = Open();
        return read(check);
    }

    // The columns an UPDATE of the log set, sorted.
    private static string[] Columns(string write) => [.. write[(write.IndexOf(':', StringComparison.Ordinal) + 1)..].Split(',').Select(c => c.Trim()).Order(StringComparer.Ordinal)];

    private void Hour() => _time.Now = _time.Now.AddHours(1);

    [ConformanceFact]
    public void AnInsertThenAChangeInOneBlockIsAnInsertAndAnUpdateOfTheChangedColumns()
    {
        using var space = Open();
        Person? ann = null;
        var (first, second) = (_time.Now.UtcDateTime, _time.Now.AddHours(1).UtcDateTime);

        space.ExecuteInTransaction(_ =>
        {
            ann = NewPerson(space, "ann");
            space.CommitChanges();
            // The values the save set are on the object at once.
            Assert.Equal(1, ann.Version);
            Assert.Equal(first, ann.CreatedAt);
            Assert.Equal(first, ann.ModifiedAt);

            Hour();
            ann.Name = "ann-2";
            space.CommitChanges();
            Assert.Equal(2, ann.Version);
            Assert.Equal(first, ann.CreatedAt);
            Assert.Equal(second, ann.ModifiedAt);
        });

        Assert.Equal(2, _writes.Count);
        Assert.Equal("insert Person", _writes[0]);
        Assert.StartsWith("update Person:", _writes[1], StringComparison.Ordinal);
        // Only what changed since the insert, the stamp that moved and the version; the update expects the version of the block's own insert.
        Assert.Equal(["ModifiedAt", "Name", "Version"], Columns(_writes[1]));
        var stored = Stored(s => s.GetObjectByKey<Person>(ann!.Id)!);
        Assert.Equal(("ann-2", 2L, 1m), (stored.Name, stored.Version, stored.Balance));
        Assert.Equal(first, stored.CreatedAt);
        Assert.Equal(second, stored.ModifiedAt);
    }

    [ConformanceFact]
    public async Task ACommitOfABlockWritesNothingAgainForWhatTheBlockAlreadyWrote()
    {
        var kept = Seed("kept");
        var doomed = Seed("doomed");
        await using var space = Open();
        var (keptObject, doomedObject) = (space.GetObjectByKey<Person>(kept)!, space.GetObjectByKey<Person>(doomed)!);

        await space.ExecuteInTransactionAsync(async _ =>
        {
            NewPerson(space, "new");
            keptObject.Name = "kept-2";
            space.Delete(doomedObject);
            await space.CommitChangesAsync();
            Assert.Equal(3, _writes.Count);

            await space.CommitChangesAsync(); // nothing changed since
            Assert.Equal(3, _writes.Count);

            NewPerson(space, "another");
            await space.CommitChangesAsync();
            Assert.Equal(4, _writes.Count);
            Assert.Equal("insert Person", _writes[3]);
        });

        Assert.Equal(["another", "kept-2", "new"], Stored(s => s.Query<Person>().Select(p => p.Name).ToList().Order(StringComparer.Ordinal).ToList()));
    }

    [ConformanceFact]
    public void TheIdOfAnObjectABlockInsertedCanNoLongerChange()
    {
        using var space = Open();
        LiteNote? note = null;

        Assert.Throws<Stop>(() => space.ExecuteInTransaction(_ =>
        {
            note = space.CreateObject<LiteNote>(Guid.NewGuid());
            note.Text = "note";
            var before = note.Id;
            space.CommitChanges();
            var refused = Assert.Throws<SpoObjectStateException>(() => note.Id = Guid.NewGuid());
            Assert.Equal(SpoObjectStateException.IdLinked, refused.Code);
            Assert.Equal(before, note.Id);
            throw new Stop();
        }));

        // The block was rolled back: the object is a new one again, and a new object's Id may be set.
        var free = Guid.NewGuid();
        note!.Id = free;
        space.CommitChanges();
        Assert.Equal("note", Stored(s => s.GetObjectByKey<LiteNote>(free)!.Text));
    }

    [ConformanceFact]
    public void AVersionConflictInsideABlockLeavesTheBlockUsableAndTheObjectAsItWas()
    {
        var id = Seed("ann");
        using var space = Open();
        var ann = space.GetObjectByKey<Person>(id)!;
        var (version, modified) = (ann.Version, ann.ModifiedAt);
        Db.Execute("UPDATE \"Person\" SET \"Version\" = 7"); // another connection saved the row meanwhile
        Hour();

        space.ExecuteInTransaction(_ =>
        {
            ann.Name = "mine";
            var conflict = Assert.Throws<SpoConcurrencyException>(space.CommitChanges);
            Assert.Equal("SPO1017", conflict.Code);
            // The object is as before the failed commit: its changes pending, nothing the save set left on it.
            Assert.Equal(("mine", version, modified), (ann.Name, ann.Version, ann.ModifiedAt));
            Assert.True(space.IsModifiedObject(ann));
            Assert.Equal("ann", space.GetOriginalValue(ann, nameof(Person.Name)));

            // The transaction is usable: a read and another commit succeed (PostgreSQL would refuse both without the savepoint).
            Assert.Equal(1, space.Query<Person>().Count());
            ann.Name = "ann"; // the change that cannot be saved is taken back by hand
            space.Rollback();
            NewPerson(space, "other");
            space.CommitChanges();
        });

        Assert.Equal(["ann", "other"], Stored(s => s.Query<Person>().Select(p => p.Name).ToList().Order(StringComparer.Ordinal).ToList()));
    }

    [ConformanceFact]
    public void TheOriginalValueStaysTheOneFromBeforeTheBlockUntilTheBlockCommits()
    {
        var script = DhScript.Now;
        Guid id;
        using (var seed = Open())
        {
            var created = seed.CreateObject<DhDoc>();
            (created.Number, created.Total) = ("D-1", 10);
            seed.CommitChanges();
            id = created.Id;
        }
        using var space = Open();
        var doc = space.GetObjectByKey<DhDoc>(id)!;
        var inHook = new List<int>();
        script.Saving = (_, save) => inHook.Add(save.Original<int>(nameof(DhDoc.Total)));

        space.ExecuteInTransaction(_ =>
        {
            doc.Total = 20;
            space.CommitChanges();
            Assert.Equal(2, doc.Version);
            Assert.Equal(10, space.GetOriginalValue(doc, nameof(DhDoc.Total)));
            Assert.True(space.IsModifiedObject(doc));
            Assert.True(space.IsModified);

            doc.Total = 30;
            space.CommitChanges();
            Assert.Equal(3, doc.Version);
            Assert.Equal(10, space.GetOriginalValue(doc, nameof(DhDoc.Total)));
            // A property the block did not touch has no older value.
            Assert.Equal("D-1", space.GetOriginalValue(doc, nameof(DhDoc.Number)));
        });

        Assert.Equal([10, 10], inHook); // the hook of the second commit still sees the value from before the block
        // Committed: the written values are the baseline now.
        Assert.Equal(30, space.GetOriginalValue(doc, nameof(DhDoc.Total)));
        Assert.False(space.IsModifiedObject(doc));
        Assert.False(space.IsModified);
        Assert.Equal((30, 3L), Stored(s => (s.GetObjectByKey<DhDoc>(id)!.Total, s.GetObjectByKey<DhDoc>(id)!.Version)));
    }

    [ConformanceFact]
    public void AnObjectABlockInsertedIsNewUntilTheBlockCommits()
    {
        using var space = Open();
        Person? ann = null;

        space.ExecuteInTransaction(_ =>
        {
            ann = NewPerson(space, "ann");
            space.CommitChanges();
            Assert.True(space.IsNewObject(ann));
            Assert.True(space.IsModifiedObject(ann));
            Assert.True(space.IsModified);
            Assert.Contains(ann, space.ModifiedObjects);
            // The row exists inside the block: the object is found by its key and by a query, as the same instance.
            Assert.Same(ann, space.GetObjectByKey<Person>(ann.Id));
            Assert.Same(ann, space.Query<Person>().Single());
        });

        Assert.False(space.IsNewObject(ann!));
        Assert.False(space.IsModifiedObject(ann!));
        Assert.False(space.IsModified);
        Assert.Empty(space.ModifiedObjects);
    }

    [ConformanceFact]
    public void AnObjectDeletedInABlockIsNotFoundByKeyAndIsStillListedAsModified()
    {
        var personId = Seed("soft");
        Guid noteId;
        using (var seed = Open())
        {
            noteId = seed.CreateObject<LiteNote>(Guid.NewGuid()).Id;
            seed.CommitChanges();
            _writes.Clear();
        }
        using var space = Open();
        var (person, note) = (space.GetObjectByKey<Person>(personId)!, space.GetObjectByKey<LiteNote>(noteId)!);

        space.ExecuteInTransaction(_ =>
        {
            space.Delete(person); // a soft delete
            space.Delete(note); // a real delete
            space.CommitChanges();
            Assert.Equal(2, _writes.Count);

            Assert.Null(space.GetObjectByKey<Person>(personId));
            Assert.Null(space.GetObjectByKey<LiteNote>(noteId));
            Assert.Empty(space.Query<Person>().ToList());
            Assert.Empty(space.Query<LiteNote>().ToList());
            // Still tracked and marked: the block has not committed.
            Assert.True(space.IsObjectToDelete(person));
            Assert.True(space.IsObjectToDelete(note));
            Assert.Equal(2, space.ModifiedObjects.Count);
            Assert.True(person.IsDeleted);

            space.CommitChanges(); // writes neither of them again
            Assert.Equal(2, _writes.Count);
        });

        Assert.Empty(space.ModifiedObjects);
        Assert.False(space.IsModified);
        Assert.Equal(1L, Convert.ToInt64(Db.Scalar("SELECT count(*) FROM \"Person\""), CultureInfo.InvariantCulture)); // the soft-deleted row
        Assert.Equal(0L, Convert.ToInt64(Db.Scalar("SELECT count(*) FROM \"LiteNote\""), CultureInfo.InvariantCulture));
        Assert.Null(space.GetObjectByKey<Person>(personId));
    }

    [ConformanceFact]
    public void ABlockThatRollsBackPutsItsObjectsBackAndAPlainCommitThenWritesEachRowOnce()
    {
        var (existingId, doomedId) = (Seed("ann"), Seed("doomed"));
        using var space = Open();
        var (existing, doomed) = (space.GetObjectByKey<Person>(existingId)!, space.GetObjectByKey<Person>(doomedId)!);
        var (version, modified) = (existing.Version, existing.ModifiedAt);
        Person? fresh = null;
        Hour();

        Assert.Throws<Stop>(() => space.ExecuteInTransaction(_ =>
        {
            existing.Name = "changed";
            fresh = NewPerson(space, "fresh");
            space.Delete(doomed);
            space.CommitChanges();

            existing.Balance = 5m;
            space.CommitChanges();
            Assert.Equal(version + 2, existing.Version);

            existing.Level = Tier.Gold; // changed and not written
            throw new Stop();
        }));

        // What the saves set is back as before the block; the user's values are kept and pending.
        Assert.Equal((version, modified, null), (existing.Version, existing.ModifiedAt, existing.ModifiedBy));
        Assert.Equal(("changed", 5m, Tier.Gold), (existing.Name, existing.Balance, existing.Level));
        Assert.True(space.IsModifiedObject(existing));
        Assert.Equal("ann", space.GetOriginalValue(existing, nameof(Person.Name)));
        Assert.Equal(1m, space.GetOriginalValue(existing, nameof(Person.Balance)));
        Assert.Equal(Tier.Basic, space.GetOriginalValue(existing, nameof(Person.Level)));
        Assert.True(space.IsNewObject(fresh!));
        Assert.Equal((0L, default(DateTime)), (fresh!.Version, fresh.CreatedAt));
        Assert.True(space.IsObjectToDelete(doomed));
        Assert.False(doomed.IsDeleted);
        Assert.Null(doomed.DeletedAt);
        Assert.Equal(["ann", "doomed"], Stored(s => s.Query<Person>().Select(p => p.Name).ToList().Order(StringComparer.Ordinal).ToList()));

        // The same ObjectSpace saves everything with one plain commit: one statement per row.
        _writes.Clear();
        space.CommitChanges();
        Assert.Equal(3, _writes.Count);
        Assert.Single(_writes, w => w == "insert Person");
        Assert.Contains(_writes, w => w.StartsWith("update Person:", StringComparison.Ordinal) && Columns(w).SequenceEqual(["Balance", "Level", "ModifiedAt", "Name", "Version"]));
        Assert.False(space.IsModified);
        Assert.Equal(version + 1, existing.Version);
        Assert.Equal(["changed", "fresh"], Stored(s => s.Query<Person>().Select(p => p.Name).ToList().Order(StringComparer.Ordinal).ToList()));
    }

    [ConformanceFact]
    public void ABlockInsideABlockThatFailsPutsBackOnlyWhatItWrote()
    {
        var id = Seed("ann");
        using var space = Open();
        var ann = space.GetObjectByKey<Person>(id)!;

        space.ExecuteInTransaction(_ =>
        {
            ann.Name = "outer";
            space.CommitChanges();
            Assert.Equal(2, ann.Version);
            var modifiedByOuter = ann.ModifiedAt;
            Hour();

            Person? inner = null;
            Assert.Throws<Stop>(() => space.ExecuteInTransaction(_ =>
            {
                ann.Name = "inner";
                inner = NewPerson(space, "inner-new");
                space.CommitChanges();
                Assert.Equal(3, ann.Version);
                throw new Stop();
            }));

            // Back at what the outer block wrote: its version and stamp, the user's later value still pending.
            Assert.Equal((2L, modifiedByOuter, "inner"), (ann.Version, ann.ModifiedAt, ann.Name));
            Assert.True(space.IsNewObject(inner!));
            Assert.Equal("ann", space.GetOriginalValue(ann, nameof(Person.Name))); // still the value from before the outer block
            Assert.Equal(1, space.Query<Person>().Count()); // the inner block's row is gone

            space.Delete(inner!); // a new object: it just leaves
            space.CommitChanges(); // writes "inner" with the outer block's version as the expected one
            Assert.Equal(3, ann.Version);
        });

        Assert.Equal(("inner", 3L), Stored(s => (s.GetObjectByKey<Person>(id)!.Name, s.GetObjectByKey<Person>(id)!.Version)));
        Assert.False(space.IsModified);
    }

    [ConformanceFact]
    public async Task ABlockInsideABlockThatEndsNormallyStandsOrFallsWithTheOuterBlock()
    {
        var id = Seed("ann");
        await using var space = Open();
        var ann = space.GetObjectByKey<Person>(id)!;
        var (version, modified) = (ann.Version, ann.ModifiedAt);
        Person? inner = null;
        Hour();

        await Assert.ThrowsAsync<Stop>(() => space.ExecuteInTransactionAsync(async _ =>
        {
            ann.Name = "outer";
            await space.CommitChangesAsync();
            await space.ExecuteInTransactionAsync(async _ =>
            {
                ann.Balance = 9m;
                inner = NewPerson(space, "inner-new");
                await space.CommitChangesAsync();
            });
            Assert.Equal(version + 2, ann.Version);
            throw new Stop();
        }));

        // The outer block failed: everything both blocks wrote is put back.
        Assert.Equal((version, modified, "outer", 9m), (ann.Version, ann.ModifiedAt, ann.Name, ann.Balance));
        Assert.Equal("ann", space.GetOriginalValue(ann, nameof(Person.Name)));
        Assert.Equal(1m, space.GetOriginalValue(ann, nameof(Person.Balance)));
        Assert.True(space.IsNewObject(inner!));
        Assert.Equal(["ann"], Stored(s => s.Query<Person>().Select(p => p.Name).ToList()));

        await space.CommitChangesAsync();
        Assert.Equal(["inner-new", "outer"], Stored(s => s.Query<Person>().Select(p => p.Name).ToList().Order(StringComparer.Ordinal).ToList()));
    }

    [ConformanceFact]
    public void AChangeMadeAfterTheLastCommitOfABlockStaysPendingWhenTheBlockCommits()
    {
        using var space = Open();
        Person? ann = null;

        space.ExecuteInTransaction(_ =>
        {
            ann = NewPerson(space, "written");
            space.CommitChanges();
            ann.Name = "later";
        });

        Assert.False(space.IsNewObject(ann!));
        Assert.True(space.IsModifiedObject(ann!));
        Assert.Equal("written", space.GetOriginalValue(ann!, nameof(Person.Name)));
        Assert.Equal("written", Stored(s => s.GetObjectByKey<Person>(ann!.Id)!.Name));

        _writes.Clear();
        space.CommitChanges();
        Assert.StartsWith("update Person:", Assert.Single(_writes), StringComparison.Ordinal);
        Assert.Equal("later", Stored(s => s.GetObjectByKey<Person>(ann!.Id)!.Name));
    }

    [ConformanceFact]
    public void RollbackInsideABlockGoesBackToWhatTheBlockWrote()
    {
        var (annId, doomedId) = (Seed("ann"), Seed("doomed"));
        using var space = Open();
        var (ann, doomed) = (space.GetObjectByKey<Person>(annId)!, space.GetObjectByKey<Person>(doomedId)!);

        space.ExecuteInTransaction(_ =>
        {
            ann.Name = "written";
            space.Delete(doomed);
            space.CommitChanges();

            ann.Name = "scratch";
            var unsaved = NewPerson(space, "unsaved");
            space.Rollback();

            // Only what the block had not written is discarded.
            Assert.Equal("written", ann.Name);
            Assert.True(space.IsObjectToDelete(doomed));
            Assert.DoesNotContain(unsaved, space.ModifiedObjects);
        });

        Assert.Equal(["written"], Stored(s => s.Query<Person>().Select(p => p.Name).ToList()));
        Assert.False(space.IsModified);
    }

    [ConformanceFact]
    public void AnObjectInsertedAndDeletedInABlockThatRollsBackLeavesTheObjectSpace()
    {
        using var space = Open();
        Person? gone = null;

        Assert.Throws<Stop>(() => space.ExecuteInTransaction(_ =>
        {
            gone = NewPerson(space, "gone");
            space.CommitChanges();
            space.Delete(gone);
            space.CommitChanges();
            throw new Stop();
        }));

        // It was never stored and is marked for delete: like a new object that is deleted, it is no longer tracked.
        Assert.Empty(space.ModifiedObjects);
        Assert.False(space.IsModified);
        space.CommitChanges();
        Assert.Empty(Stored(s => s.Query<Person>().IncludeDeleted().ToList()));
    }

    [ConformanceFact]
    public void TheLinksABlockWroteArePendingAgainWhenItRollsBack()
    {
        using var space = Open();
        var post = space.CreateObject<MmPost>();
        post.Title = "post";
        var tag = space.CreateObject<MmTag>();
        tag.Name = "tag";
        space.CommitChanges();

        Assert.Throws<Stop>(() => space.ExecuteInTransaction(_ =>
        {
            post.Tags.Add(tag);
            space.CommitChanges();
            Assert.True(space.IsModified); // written, not committed
            space.CommitChanges(); // the link is not written twice (a second row would violate the link table's key)
            throw new Stop();
        }));

        Assert.True(space.IsModified);
        Assert.Contains(tag, post.Tags);
        space.CommitChanges();
        Assert.False(space.IsModified);
        Assert.Equal("tag", Stored(s => s.Query<MmPost>().Single().Tags.Single().Name));
    }

    [ConformanceFact]
    public async Task TheLinksABlockWroteAreAcceptedWhenItCommits()
    {
        await using var space = Open();
        var post = space.CreateObject<MmPost>();
        post.Title = "post";
        var tag = space.CreateObject<MmTag>();
        tag.Name = "tag";

        await space.ExecuteInTransactionAsync(async _ =>
        {
            await space.CommitChangesAsync();
            post.Tags.Add(tag);
            await space.CommitChangesAsync();
        });

        Assert.False(space.IsModified);
        _writes.Clear();
        await space.CommitChangesAsync();
        Assert.Empty(_writes);
        Assert.Equal("tag", Stored(s => s.Query<MmPost>().Single().Tags.Single().Name));
    }
}
