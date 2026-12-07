using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("3c8e5a17-6b2d-4f90-a1c4-9d7e2b0f5a33")]
public partial class Trigger : SPOBaseObject
{
    [SpoField(1)]
    public string Label
    {
        // Lets a test act while the save is reading the entity, before the commit. The `field` keyword keeps the generated row code
        // going through this getter (D-76); a setter that names its own backing field would have that field read directly (D-107).
        get
        {
            OnRead?.Invoke();
            return field;
        }
        set => SetPropertyValue(ref field, value);
    } = "";

    public Action? OnRead { get; set; }
}

public sealed class TransactionModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [Person.SpoMetadata, Trigger.SpoMetadata];
}

public abstract class TransactionTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly FakeTime _time = new(new DateTimeOffset(2026, 7, 1, 9, 0, 0, TimeSpan.Zero));

    private ISpoObjectSpace Open(Action? beforeCommit = null, Action? afterCommit = null) =>
        new SpoModelBuilder().AddModule<TransactionModule>().UseTimeProvider(_time)
            .Build(new CommitFaultProvider(NewProvider(), beforeCommit, afterCommit)).OpenObjectSpace(Db);

    private static Person NewPerson(ISpoObjectSpace space, string name, Guid? id = null)
    {
        var created = space.CreateObject<Person>(id ?? Guid.Empty);
        created.Name = name;
        created.Balance = 1m;
        created.Level = Tier.Basic;
        created.Joined = DateTimeOffset.UnixEpoch;
        return created;
    }

    private void Raw(string sql)
    {
        Db.Execute(sql);
    }

    private static List<string> Names(ISpoObjectSpace space) => [.. space.Query<Person>().IncludeDeleted().Select(p => p.Name).ToList().Order()];

    [ConformanceFact]
    public void AllChangesOfOneSaveAreCommittedTogether()
    {
        Guid keep, remove;
        using (var space = Open())
        {
            keep = NewPerson(space, "keep").Id;
            remove = NewPerson(space, "remove").Id;
            space.CommitChanges();
            space.GetObjectByKey<Person>(keep)!.Name = "kept";
            space.Delete(space.GetObjectByKey<Person>(remove)!);
            NewPerson(space, "new");
            space.CommitChanges();
        }
        using var check = Open();
        Assert.Equal(["kept", "new", "remove"], Names(check));
        Assert.True(check.Query<Person>().IncludeDeleted().Single(p => p.Name == "remove").IsDeleted);
    }

    [ConformanceFact]
    public void ConstraintFailureInTheMiddleOfABatchRollsBackEarlierRowsAndKeepsEverythingPending()
    {
        var clash = Guid.CreateVersion7();
        using (var seed = Open())
        {
            NewPerson(seed, "existing", clash);
            seed.CommitChanges();
        }

        using var space = Open();
        var first = NewPerson(space, "first");
        NewPerson(space, "clash", clash);
        var last = NewPerson(space, "last");
        Assert.ThrowsAny<Exception>(space.CommitChanges);

        using (var check = Open())
            Assert.Equal(["existing"], Names(check)); // "first" was inserted before the failure and is gone again
        Assert.Equal(default, first.CreatedAt); // timestamps are back as before the call
        Assert.Equal(default, last.ModifiedAt);

        // The cause goes away: the same pending changes can be saved by retrying.
        Raw("DELETE FROM \"Person\" WHERE \"Name\" = 'existing'");
        space.CommitChanges();
        using var after = Open();
        Assert.Equal(["clash", "first", "last"], Names(after));
        Assert.NotEqual(default, first.CreatedAt);
    }

    [ConformanceFact]
    public async Task AsyncSaveRollsBackAndRetriesLikeTheSyncOne()
    {
        var clash = Guid.CreateVersion7();
        using (var seed = Open())
        {
            NewPerson(seed, "existing", clash);
            await seed.CommitChangesAsync(CancellationToken.None);
        }

        using var space = Open();
        NewPerson(space, "first");
        NewPerson(space, "clash", clash);
        await Assert.ThrowsAnyAsync<Exception>(() => space.CommitChangesAsync(CancellationToken.None));
        using (var check = Open())
            Assert.Equal(["existing"], Names(check));
        Raw("DELETE FROM \"Person\" WHERE \"Name\" = 'existing'");
        await space.CommitChangesAsync(CancellationToken.None);
        using var after = Open();
        Assert.Equal(["clash", "first"], Names(after));
    }

    [ConformanceFact]
    public void FailedUpdateKeepsChangesPendingAndRestoresTimestamps()
    {
        using var space = Open();
        var ann = NewPerson(space, "ann");
        space.CommitChanges();
        var modifiedBefore = ann.ModifiedAt;
        _time.Now = _time.Now.AddHours(1);

        ann.Name = "renamed";
        NewPerson(space, "added");
        Raw("DELETE FROM \"Person\" WHERE \"Name\" = 'ann'");
        var ex = Assert.Throws<SpoConcurrencyException>(space.CommitChanges);
        Assert.Equal(SpoConcurrencyException.ErrorCode, ex.Code);
        Assert.Equal(modifiedBefore, ann.ModifiedAt);
        Assert.Equal("renamed", ann.Name); // the user's change is not undone

        using (var check = Open())
            Assert.Empty(Names(check)); // "added" was inserted first and rolled back

    }

    [ConformanceFact]
    public void UncertainCommitThrowsWithAChangeSummaryAndDiscardsTheObjectSpace()
    {
        var space = Open(beforeCommit: () => throw new IOException("disk gone"));
        var secret = "secret-value-123";
        var added = NewPerson(space, secret);
        var ex = Assert.Throws<SpoCommitUncertainException>(space.CommitChanges);
        Assert.Equal("SPO1014", ex.Code);
        Assert.IsType<IOException>(ex.InnerException);
        var change = Assert.Single(ex.Changes);
        Assert.Equal(new SpoChangeSummary(typeof(Person).FullName!, added.Id, SpoChangeOperation.Added), change);
        Assert.DoesNotContain(secret, ex.Message + string.Join(",", ex.Changes));
        AssertDiscarded(space);
        space.Dispose(); // releasing the connection still works
        using var check = Open();
        Assert.Empty(Names(check)); // the failed commit never reached the database
    }

    [ConformanceFact]
    public async Task UncertainCommitAfterTheDatabaseCommittedStillDiscardsTheObjectSpaceAsync()
    {
        Guid keep, remove;
        using (var seed = Open())
        {
            keep = NewPerson(seed, "keep").Id;
            remove = NewPerson(seed, "remove").Id;
            seed.CommitChanges();
        }
        var space = Open(afterCommit: () => throw new IOException("ack lost"));
        space.GetObjectByKey<Person>(keep)!.Name = "kept";
        space.Delete(space.GetObjectByKey<Person>(remove)!);
        var added = NewPerson(space, "new");
        var ex = await Assert.ThrowsAsync<SpoCommitUncertainException>(() => space.CommitChangesAsync(CancellationToken.None));
        Assert.Equal(3, ex.Changes.Count);
        Assert.Contains(new SpoChangeSummary(typeof(Person).FullName!, added.Id, SpoChangeOperation.Added), ex.Changes);
        Assert.Contains(new SpoChangeSummary(typeof(Person).FullName!, keep, SpoChangeOperation.Updated), ex.Changes);
        Assert.Contains(new SpoChangeSummary(typeof(Person).FullName!, remove, SpoChangeOperation.Deleted), ex.Changes);
        AssertDiscarded(space);
        await Assert.ThrowsAsync<SpoObjectSpaceException>(() => space.CommitChangesAsync(CancellationToken.None));
        await space.DisposeAsync();
        using var check = Open();
        Assert.Equal(["kept", "new", "remove"], Names(check)); // it was in fact stored
    }

    private static void AssertDiscarded(ISpoObjectSpace space)
    {
        static void Rejected(Action call) => Assert.Equal(SpoObjectSpaceException.Discarded, Assert.Throws<SpoObjectSpaceException>(call).Code);
        Rejected(() => NewPerson(space, "late"));
        Rejected(() => space.GetObjectByKey<Person>(Guid.NewGuid()));
#pragma warning disable SPO0047 // on purpose: the test needs an object that belongs to no ObjectSpace
        Rejected(() => space.Delete(new Person()));
#pragma warning restore SPO0047
        Rejected(() => space.Query<Person>());
        Rejected(() => space.CommitChanges());
    }

    [ConformanceFact]
    public async Task CancellationBeforeTheCommitRollsBackLikeAFailure()
    {
        using var space = Open();
        using var cts = new CancellationTokenSource();
        var trigger = space.CreateObject<Trigger>();
        trigger.Label = "x";
        trigger.OnRead = () => cts.Cancel(); // the save reads the entity before it writes
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => space.CommitChangesAsync(cts.Token));
        trigger.OnRead = null;
        using (var check = Open())
            Assert.Empty(check.Query<Trigger>().ToList());
        Assert.Equal(default, trigger.CreatedAt);
        await space.CommitChangesAsync(CancellationToken.None); // still pending, so it can be saved afterwards
        using var after = Open();
        Assert.Single(after.Query<Trigger>().ToList());
    }

    [ConformanceFact]
    public async Task CancellationAfterTheCommitStartedIsNotObserved()
    {
        using var cts = new CancellationTokenSource();
        using var space = Open(beforeCommit: () => cts.Cancel());
        space.CreateObject<Trigger>().Label = "x";
        await space.CommitChangesAsync(cts.Token);
        using var check = Open();
        Assert.Single(check.Query<Trigger>().ToList());
    }
}
