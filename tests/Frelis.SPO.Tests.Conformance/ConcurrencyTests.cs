using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

public abstract class ConcurrencyTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly FakeTime _time = new(new DateTimeOffset(2026, 7, 1, 9, 0, 0, TimeSpan.Zero));

    private ISpoObjectSpace Open() =>
        new SpoModelBuilder().AddModule<TransactionModule>().UseTimeProvider(_time)
            .Build(NewProvider()).OpenObjectSpace(Db);

    private static Person NewPerson(ISpoObjectSpace space, string name)
    {
        var created = space.CreateObject<Person>();
        created.Name = name;
        created.Balance = 1m;
        created.Level = Tier.Basic;
        created.Joined = DateTimeOffset.UnixEpoch;
        return created;
    }

    private long StoredVersion(Guid id) =>
        Convert.ToInt64(Db.Scalar($"SELECT \"Version\" FROM \"Person\" WHERE \"Id\" = {Db.GuidLiteral(id)}"), System.Globalization.CultureInfo.InvariantCulture);

    private void Raw(string sql)
    {
        Db.Execute(sql);
    }

    private static List<string> Names(ISpoObjectSpace space) => [.. space.Query<Person>().IncludeDeleted().Select(p => p.Name).ToList().Order()];

    [ConformanceFact]
    public void InsertStartsAtVersionOneAndEveryUpdateIncrementsIt()
    {
        Guid id;
        using (var space = Open())
        {
            var ann = NewPerson(space, "ann");
            id = ann.Id;
            space.CommitChanges();
            Assert.Equal(1, ann.Version);
            Assert.Equal(1, StoredVersion(id));

            ann.Name = "anne";
            space.CommitChanges();
            Assert.Equal(2, ann.Version);
            Assert.Equal(2, StoredVersion(id));

            space.Delete(ann);
            space.CommitChanges();
            Assert.Equal(3, ann.Version); // a soft delete is an update too
            Assert.Equal(3, StoredVersion(id));
        }
    }

    [ConformanceFact]
    public void SecondWriterGetsSpoConcurrencyExceptionAndNothingOfItsSaveIsWritten()
    {
        Guid id;
        using (var seed = Open())
        {
            id = NewPerson(seed, "ann").Id;
            seed.CommitChanges();
        }

        using var first = Open();
        using var second = Open();
        var winner = second.GetObjectByKey<Person>(id)!;
        var loser = first.GetObjectByKey<Person>(id)!;
        winner.Name = "winner";
        second.CommitChanges();

        loser.Name = "loser";
        NewPerson(first, "added-by-loser");
        var ex = Assert.Throws<SpoConcurrencyException>(first.CommitChanges);

        Assert.Equal("SPO1017", ex.Code);
        Assert.Equal(SpoKeyValue.FromGuid(id), ex.Key);
        Assert.Equal(typeof(Person).FullName, ex.Entity);
        Assert.Equal(2, StoredVersion(id));
        Assert.Equal(1, loser.Version); // the version advances only after a commit
        Assert.Equal("loser", loser.Name); // the user's change is kept, still pending
        using var check = Open();
        Assert.Equal(["winner"], Names(check)); // neither the loser's name nor its added row was written
    }

    [ConformanceFact]
    public void RetryAfterReloadSucceedsWithTheNewVersion()
    {
        Guid id;
        using (var seed = Open())
        {
            id = NewPerson(seed, "ann").Id;
            seed.CommitChanges();
        }

        using (var first = Open())
        using (var second = Open())
        {
            var loser = first.GetObjectByKey<Person>(id)!; // read before the other writer saves
            second.GetObjectByKey<Person>(id)!.Name = "winner";
            second.CommitChanges();
            loser.Name = "loser";
            Assert.Throws<SpoConcurrencyException>(first.CommitChanges);
        }

        using var retry = Open();
        var reloaded = retry.GetObjectByKey<Person>(id)!;
        Assert.Equal(2, reloaded.Version);
        reloaded.Name = "retried";
        retry.CommitChanges();
        Assert.Equal(3, reloaded.Version);
        Assert.Equal(3, StoredVersion(id));
    }

    [ConformanceFact]
    public async Task AsyncSaveReportsAConflictedRowAndRollsBackTheWholeBatch()
    {
        Guid id;
        using (var seed = Open())
        {
            id = NewPerson(seed, "ann").Id;
            seed.CommitChanges();
        }

        using var first = Open();
        using var second = Open();
        var loser = first.GetObjectByKey<Person>(id)!;
        second.GetObjectByKey<Person>(id)!.Name = "winner";
        second.CommitChanges();

        loser.Name = "loser";
        NewPerson(first, "added-by-loser");
        await Assert.ThrowsAsync<SpoConcurrencyException>(() => first.CommitChangesAsync(CancellationToken.None));

        Assert.Equal(1, loser.Version);
        Assert.Equal(["winner"], Names(second));
    }

    [ConformanceFact]
    public void ConflictWithASoftDeleteFromAnotherObjectSpaceKeepsTheRow()
    {
        Guid id;
        using (var seed = Open())
        {
            id = NewPerson(seed, "ann").Id;
            seed.CommitChanges();
        }

        using var deleter = Open();
        using var stale = Open();
        var doomed = stale.GetObjectByKey<Person>(id)!;
        var edit = deleter.GetObjectByKey<Person>(id)!;
        edit.Name = "edited";
        deleter.CommitChanges();

        stale.Delete(doomed);
        Assert.Throws<SpoConcurrencyException>(stale.CommitChanges);

        using var check = Open();
        var row = check.Query<Person>().IncludeDeleted().Single();
        Assert.False(row.IsDeleted);
        Assert.Equal("edited", row.Name);
    }

    [ConformanceTheory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void ATrackedDeleteInvalidatesAPreviousVersion(bool restoreAfterDelete, bool staleDelete)
    {
        Guid id;
        using (var seed = Open())
        {
            id = NewPerson(seed, "original").Id;
            seed.CommitChanges();
        }

        using var winner = Open();
        using var stale = Open();
        var winningRow = winner.GetObjectByKey<Person>(id)!;
        var staleRow = stale.GetObjectByKey<Person>(id)!;
        var staleVersion = staleRow.Version;

        winner.Delete(winningRow);
        winner.CommitChanges();
        if (restoreAfterDelete)
        {
            using var restorer = Open();
            var deletedRow = restorer.Query<Person>().OnlyDeleted().Single();
            restorer.Restore(deletedRow);
            deletedRow.Name = "restored";
            restorer.CommitChanges();
        }

        if (staleDelete)
            stale.Delete(staleRow);
        else
            staleRow.Name = "stale edit";

        var conflict = Assert.Throws<SpoConcurrencyException>(stale.CommitChanges);
        Assert.Equal("SPO1017", conflict.Code);
        Assert.Equal(SpoKeyValue.FromGuid(id), conflict.Key);
        Assert.Equal(staleVersion, staleRow.Version);

        using var reader = Open();
        var stored = reader.Query<Person>().IncludeDeleted().Single();
        Assert.Equal(id, stored.Id);
        Assert.Equal(!restoreAfterDelete, stored.IsDeleted);
        Assert.Equal(restoreAfterDelete ? "restored" : "original", stored.Name);
        Assert.Equal(staleVersion + (restoreAfterDelete ? 2 : 1), stored.Version);
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ATrackedRestoreInvalidatesAPreviousDeletedVersion(bool deleteAfterRestore)
    {
        Guid id;
        using (var seed = Open())
        {
            var row = NewPerson(seed, "original");
            id = row.Id;
            seed.CommitChanges();
            seed.Delete(row);
            seed.CommitChanges();
        }

        using var winner = Open();
        using var stale = Open();
        var winningRow = winner.Query<Person>().OnlyDeleted().Single();
        var staleRow = stale.Query<Person>().OnlyDeleted().Single();
        var staleVersion = staleRow.Version;

        winner.Restore(winningRow);
        winningRow.Name = "restored";
        winner.CommitChanges();
        if (deleteAfterRestore)
        {
            winner.Delete(winningRow);
            winner.CommitChanges();
        }

        stale.Restore(staleRow);
        staleRow.Name = "stale restore";
        var conflict = Assert.Throws<SpoConcurrencyException>(stale.CommitChanges);
        Assert.Equal("SPO1017", conflict.Code);
        Assert.Equal(SpoKeyValue.FromGuid(id), conflict.Key);
        Assert.Equal(staleVersion, staleRow.Version);
        Assert.True(staleRow.IsDeleted);
        Assert.True(stale.IsModifiedObject(staleRow));

        using var reader = Open();
        var stored = reader.Query<Person>().IncludeDeleted().Single();
        Assert.Equal(id, stored.Id);
        Assert.Equal(deleteAfterRestore, stored.IsDeleted);
        Assert.Equal("restored", stored.Name);
        Assert.Equal(staleVersion + (deleteAfterRestore ? 2 : 1), stored.Version);
    }

    [ConformanceFact]
    public void RowDeletedElsewhereIsAConflictNotASilentNoOp()
    {
        Guid id;
        using (var seed = Open())
        {
            id = NewPerson(seed, "ann").Id;
            seed.CommitChanges();
        }

        using var space = Open();
        space.GetObjectByKey<Person>(id)!.Name = "changed";
        Raw("DELETE FROM \"Person\"");
        var ex = Assert.Throws<SpoConcurrencyException>(space.CommitChanges);
        Assert.Equal(SpoKeyValue.FromGuid(id), ex.Key);
    }

    [ConformanceFact]
    public void VersionIsStillTheOldOneWhileTheSaveRunsAndTheNewOneAfterCommit()
    {
        // The Label getter runs while the save reads the entity, before the commit.
        var seen = new List<long>();
        using var space = Open();
        var trigger = space.CreateObject<Trigger>();
        trigger.OnRead = () => seen.Add(trigger.Version);
        trigger.Label = "first";
        space.CommitChanges();

        Assert.Equal(1L, trigger.Version);
        Assert.NotEmpty(seen);
        Assert.All(seen, v => Assert.Equal(0L, v));
    }
}
