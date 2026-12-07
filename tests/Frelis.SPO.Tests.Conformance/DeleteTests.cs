using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

public abstract class DeleteTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly FakeTime _time = new(new DateTimeOffset(2026, 6, 1, 8, 0, 0, TimeSpan.Zero));

    private ISpoObjectSpace Open() =>
        new SpoModelBuilder().AddModule<SampleModule>().UseTimeProvider(_time).Build(NewProvider()).OpenObjectSpace(Db);

    private ISpoObjectSpace OpenWithoutSoftDelete() =>
        new SpoModelBuilder().AddModule<SampleModule>().UseSoftDelete(false).UseTimeProvider(_time).Build(NewProvider()).OpenObjectSpace(Db);

    private static Person NewPerson(ISpoObjectSpace space, string name = "Ann")
    {
        var created = space.CreateObject<Person>();
        created.Name = name;
        created.Balance = 1.5m;
        created.Joined = DateTimeOffset.UnixEpoch;
        return created;
    }

    private (bool IsDeleted, DateTime? DeletedAt, DateTime ModifiedAt, long Count) RawRow(Guid id)
    {
        var row = Db.Rows($"SELECT \"IsDeleted\", \"DeletedAt\", \"ModifiedAt\", (SELECT count(*) FROM \"Person\") FROM \"Person\" WHERE \"Id\" = {Db.GuidLiteral(id)}").Single();
        return (Db.ToBoolean(row[0]!), row[1] is { } deleted ? Db.ToUtc(deleted) : null, Db.ToUtc(row[2]!), Convert.ToInt64(row[3], System.Globalization.CultureInfo.InvariantCulture));
    }

    private Guid SavePerson()
    {
        using var space = Open();
        var id = NewPerson(space).Id;
        space.CommitChanges();
        return id;
    }

    [ConformanceFact]
    public void DeleteAndSaveHidesTheRowButKeepsItWithFlagsSet()
    {
        var id = SavePerson();
        _time.Now = _time.Now.AddHours(2);
        using (var space = Open())
        {
            var person = space.GetObjectByKey<Person>(id)!;
            space.Delete(person);
            Assert.Null(space.GetObjectByKey<Person>(id)); // hidden before the save
            space.CommitChanges();
            Assert.True(person.IsDeleted);
            Assert.Equal(_time.Now.UtcDateTime, person.DeletedAt);
            Assert.Null(space.GetObjectByKey<Person>(id)); // and after
        }

        var row = RawRow(id);
        Assert.Equal((true, _time.Now.UtcDateTime, _time.Now.UtcDateTime, 1L), (row.IsDeleted, row.DeletedAt, row.ModifiedAt, row.Count));
        using var reopened = Open();
        Assert.Null(reopened.GetObjectByKey<Person>(id));
    }

    [ConformanceFact]
    public void DeleteOfAnAddedEntityInsertsNothing()
    {
        using var space = Open();
        var person = NewPerson(space);
        space.Delete(person);
        space.CommitChanges();
        Assert.Null(space.GetObjectByKey<Person>(person.Id));
        Assert.Equal(0L, Db.Scalar("SELECT count(*) FROM \"Person\""));
    }

    [ConformanceFact]
    public void DeleteOfAnUntrackedEntityFailsWithSpo1012()
    {
        var id = SavePerson();
        using var first = Open();
        var loaded = first.GetObjectByKey<Person>(id)!;
        using var second = Open();
        Assert.Equal("SPO1012", Assert.Throws<SpoObjectSpaceException>(() => second.Delete(loaded)).Code);
#pragma warning disable SPO0047 // on purpose: the test needs an object that belongs to no ObjectSpace
        Assert.Equal("SPO1012", Assert.Throws<SpoObjectSpaceException>(() => second.Delete(new Person { Name = "Ann" })).Code);
        Assert.Equal("SPO1012", Assert.Throws<SpoObjectSpaceException>(() => second.Delete(new Person { OwnId = id })).Code);
#pragma warning restore SPO0047
    }

    [ConformanceFact]
    public void FailedSaveKeepsTheEntityPendingDeletionAndRestoresTheFlags()
    {
        var id = SavePerson();
        _time.Now = _time.Now.AddHours(1);
        using var space = Open();
        var person = space.GetObjectByKey<Person>(id)!;
        var modified = person.ModifiedAt;
        space.Delete(person);
        Db.Execute("ALTER TABLE \"Person\" RENAME TO \"PersonMoved\"");

        Assert.ThrowsAny<Exception>(() => space.CommitChanges());
        Assert.False(person.IsDeleted);
        Assert.Null(person.DeletedAt);
        Assert.Equal(modified, person.ModifiedAt);
        Assert.Null(space.GetObjectByKey<Person>(id)); // still pending deletion

        Db.Execute("ALTER TABLE \"PersonMoved\" RENAME TO \"Person\"");

        space.CommitChanges();
        Assert.True(RawRow(id).IsDeleted);
    }

    [ConformanceFact]
    public void DeletingTwiceIsHarmless()
    {
        var id = SavePerson();
        using var space = Open();
        var person = space.GetObjectByKey<Person>(id)!;
        space.Delete(person);
        space.Delete(person);
        space.CommitChanges();
        Assert.True(RawRow(id).IsDeleted);
    }

    [ConformanceFact]
    public async Task AsyncDeleteAndGet()
    {
        var id = SavePerson();
        await using (var space = Open())
        {
            var person = (await space.GetObjectByKeyAsync<Person>(id, CancellationToken.None))!;
            space.Delete(person);
            await space.CommitChangesAsync(CancellationToken.None);
        }
        await using var reopened = Open();
        Assert.Null(await reopened.GetObjectByKeyAsync<Person>(id, CancellationToken.None));
    }

    [ConformanceFact]
    public void ScaleOnlyChangeOfADecimalIsNotSavedButTheScaleOfARealChangeIs()
    {
        // Only a decimal that declares no size keeps the scale of each value; a declared scale is the stored one. SQL Server
        // requires the declaration (SPO1103), so there is nothing to test there.
        if (NewProvider().Name == "SQL Server")
            return;

        var model = new SpoModelBuilder().AddModule<FreeAmountModule>().Build(NewProvider());
        Guid id;
        using (var space = model.OpenObjectSpace(Db))
        {
            var created = space.CreateObject<FreeAmount>();
            created.Amount = 1.5m;
            id = created.Id;
            space.CommitChanges();
        }

        using (var space = model.OpenObjectSpace(Db))
        {
            var loaded = space.GetObjectByKey<FreeAmount>(id)!;
            Assert.Equal(1, (decimal.GetBits(loaded.Amount)[3] >> 16) & 0xFF);
            loaded.Amount = 1.50m; // the same value: not a change, the stored scale stays
            Assert.False(loaded.SpoHasChanges);
            space.CommitChanges();
        }

        using (var space = model.OpenObjectSpace(Db))
        {
            var loaded = space.GetObjectByKey<FreeAmount>(id)!;
            Assert.Equal(1, (decimal.GetBits(loaded.Amount)[3] >> 16) & 0xFF);
            loaded.Amount = 1.75m;
            space.CommitChanges();
        }

        using var check = model.OpenObjectSpace(Db);
        var saved = check.GetObjectByKey<FreeAmount>(id)!.Amount;
        Assert.Equal(1.75m, saved);
        Assert.Equal(2, (decimal.GetBits(saved)[3] >> 16) & 0xFF);
    }

    [ConformanceFact]
    public void ByteArrayWithEqualContentIsNotAChange()
    {
        Guid id;
        using (var space = Open())
        {
            var person = NewPerson(space);
            person.Photo = [1, 2];
            id = person.Id;
            space.CommitChanges();
        }

        _time.Now = _time.Now.AddHours(1);
        using var again = Open();
        var loaded = again.GetObjectByKey<Person>(id)!;
        var modified = loaded.ModifiedAt;
        loaded.Photo = [1, 2];
        again.CommitChanges();
        Assert.Equal(modified, loaded.ModifiedAt);
        loaded.Photo = [1, 3];
        again.CommitChanges();
        Assert.Equal(_time.Now.UtcDateTime, loaded.ModifiedAt);
    }

    [ConformanceFact]
    public void CommittedHardDeleteDetachesTheEntityAndFreesItsKeyForAnotherObjectSpace()
    {
        using var first = OpenWithoutSoftDelete();
        var person = NewPerson(first);
        var id = person.Id;
        first.CommitChanges();

        first.Delete(person);
        first.CommitChanges();
        Assert.Equal(0L, Db.Scalar("SELECT count(*) FROM \"Person\""));

        Assert.Null(person.SpoOwner);

        using var second = OpenWithoutSoftDelete();
        second.CreateObject<Person>(id).Joined = DateTimeOffset.UnixEpoch;
        second.CommitChanges();

        using var check = OpenWithoutSoftDelete();
        Assert.NotNull(check.GetObjectByKey<Person>(id));
    }

    [ConformanceFact]
    public void CommittedSoftDeleteDetachesTheEntityAndItsKeyStaysTaken()
    {
        var id = SavePerson();
        _time.Now = _time.Now.AddHours(1);
        var deletedTime = _time.Now.UtcDateTime;

        using var first = Open();
        var person = first.GetObjectByKey<Person>(id)!;
        first.Delete(person);
        first.CommitChanges();

        Assert.Null(person.SpoOwner);
        Assert.True(person.IsDeleted);

        // The deleted row keeps its key: a new object with it cannot be inserted (SPO1071), in another ObjectSpace ...
        using (var second = Open())
        {
            second.CreateObject<Person>(id).Joined = DateTimeOffset.UnixEpoch;
            var secondEx = Assert.Throws<SpoObjectSpaceException>(() => second.CommitChanges());
            Assert.Equal("SPO1071", secondEx.Code);
        }

        using var third = Open();
        var loadedInThird = third.GetObjectByKey<Person>(id);
        Assert.Null(loadedInThird);

        // Also when re-added to the same ObjectSpace after another delete+save cycle.
        var secondId = SavePerson();
        var secondPerson = first.GetObjectByKey<Person>(secondId)!;
        first.Delete(secondPerson);
        first.CommitChanges();

        // ... and in the one that deleted it.
        Assert.Null(secondPerson.SpoOwner);
        var again = first.CreateObject<Person>(secondId);
        again.Joined = DateTimeOffset.UnixEpoch;
        var firstEx = Assert.Throws<SpoObjectSpaceException>(() => first.CommitChanges());
        Assert.Equal("SPO1071", firstEx.Code);
        first.Delete(again);

        var row = RawRow(id);
        Assert.Equal((true, deletedTime, 2L), (row.IsDeleted, row.DeletedAt, row.Count));
    }

    [ConformanceFact]
    public async Task FailedOrCancelledDeleteKeepsTheEntityTrackedAndAttached()
    {
        var id = SavePerson();
        await using var first = Open();
        var person = first.GetObjectByKey<Person>(id)!;
        first.Delete(person);

        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first.CommitChangesAsync(cts.Token));

        await using var second = Open();
        Assert.Same(first, person.SpoOwner);
        Assert.Equal("SPO1012", Assert.Throws<SpoObjectSpaceException>(() => second.Delete(person)).Code);
        Assert.Null(first.GetObjectByKey<Person>(id)); // still pending deletion in first

        Db.Execute("ALTER TABLE \"Person\" RENAME TO \"PersonMoved\"");
        Assert.ThrowsAny<Exception>(() => first.CommitChanges());
        Assert.Same(first, person.SpoOwner);
        Assert.Null(first.GetObjectByKey<Person>(id));

        Db.Execute("ALTER TABLE \"PersonMoved\" RENAME TO \"Person\"");
        first.CommitChanges();
        Assert.True(RawRow(id).IsDeleted);
    }
}

