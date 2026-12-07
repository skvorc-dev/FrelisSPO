using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>The basic "who" columns <c>CreatedBy</c>, <c>ModifiedBy</c> and <c>DeletedBy</c> come from the execution context's user id (P1.F2.11).</summary>
public abstract class AuditByColumnsTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly FakeTime _time = new(new DateTimeOffset(2026, 11, 9, 8, 0, 0, TimeSpan.Zero));

    private ISpoObjectSpace Open(string? user, bool keep = false)
    {
        var builder = new SpoModelBuilder().AddModule<SuppliedAuditModule>().UseTimeProvider(_time);
        if (keep)
            builder = builder.UseBaseObject(o => o.KeepSuppliedAuditTimes());
        return Db.OpenObjectSpace(builder.Build(NewProvider()), SpoExecutionContext.Create(b => b.UserId = user));
    }

    private static Person NewPerson(ISpoObjectSpace space)
    {
        var created = space.CreateObject<Person>();
        created.Name = "Ann";
        created.Balance = 1m;
        created.Joined = DateTimeOffset.UnixEpoch;
        return created;
    }

    private (string?, string?, string?) RawBy(Guid id)
    {
        var row = Db.Rows($"SELECT \"CreatedBy\", \"ModifiedBy\", \"DeletedBy\" FROM \"Person\" WHERE \"Id\" = {Db.GuidLiteral(id)}").Single();
        return (row[0] as string, row[1] as string, row[2] as string);
    }

    private Guid Save(string? user)
    {
        using var space = Open(user);
        var id = NewPerson(space).Id;
        space.CommitChanges();
        return id;
    }

    [ConformanceFact]
    public void InsertSetsCreatedByAndModifiedByFromTheUser()
    {
        var id = Save("u-1");
        Assert.Equal(("u-1", "u-1", null), RawBy(id));
    }

    [ConformanceFact]
    public void UpdateSetsOnlyModifiedBy()
    {
        var id = Save("u-1");
        using (var space = Open("u-2"))
        {
            space.GetObjectByKey<Person>(id)!.Name = "Anna";
            space.CommitChanges();
        }
        Assert.Equal(("u-1", "u-2", null), RawBy(id));
    }

    [ConformanceFact]
    public void SoftDeleteSetsDeletedByAndModifiedBy()
    {
        var id = Save("u-1");
        using (var space = Open("u-3"))
        {
            space.Delete(space.GetObjectByKey<Person>(id)!);
            space.CommitChanges();
        }
        Assert.Equal(("u-1", "u-3", "u-3"), RawBy(id));
    }

    [ConformanceFact]
    public void NoUserStoresNull()
    {
        var id = Save(null);
        Assert.Equal((null, null, null), RawBy(id));

        using (var space = Open(null))
        {
            space.Delete(space.GetObjectByKey<Person>(id)!);
            space.CommitChanges();
        }
        Assert.Equal((null, null, null), RawBy(id));
    }

    [ConformanceFact]
    public void TheValuesLoadBackIntoTheProperties()
    {
        var id = Save("u-1");
        using var space = Open("u-9");
        var person = space.GetObjectByKey<Person>(id)!;
        Assert.Equal(("u-1", "u-1", null), (person.CreatedBy, person.ModifiedBy, person.DeletedBy));
    }

    [ConformanceFact]
    public void AnUpdateWithNoChangeWritesNothing()
    {
        var id = Save("u-1");
        using (var space = Open("u-2"))
        {
            _ = space.GetObjectByKey<Person>(id);
            space.CommitChanges();
        }
        Assert.Equal(("u-1", "u-1", null), RawBy(id));
    }

    [ConformanceFact]
    public void TwoHundredFiftyCharactersAreStoredAndTwoHundredFiftyOneAreRefused()
    {
        var id = Save(new string('x', 250));
        Assert.Equal(250, RawBy(id).Item1!.Length);

        using var space = Open(new string('y', 251));
        NewPerson(space);
        var ex = Assert.Throws<SpoValueException>(() => space.CommitChanges());
        Assert.Equal(SpoValueException.TextTooLongCode, ex.Code);
        Assert.Equal("CreatedBy", ex.Column);
        Assert.DoesNotContain("yyy", ex.Message);
        Assert.Equal(1L, Convert.ToInt64(Db.Scalar("SELECT count(*) FROM \"Person\""), System.Globalization.CultureInfo.InvariantCulture));
    }

    [ConformanceFact]
    public void ADefaultModelOverwritesSuppliedByValues()
    {
        Guid id;
        using (var space = Open("u-1"))
        {
            var person = NewPerson(space);
            person.OwnCreatedBy = "import";
            person.OwnModifiedBy = "import";
            id = person.Id;
            space.CommitChanges();
        }
        Assert.Equal(("u-1", "u-1", null), RawBy(id));
    }

    [ConformanceFact]
    public void KeepSuppliedAuditTimesAlsoKeepsSuppliedByValues()
    {
        Guid id;
        using (var space = Open("u-1", keep: true))
        {
            var person = NewPerson(space);
            person.OwnCreatedBy = "import";
            person.OwnModifiedBy = "import-mod";
            id = person.Id;
            space.CommitChanges();
        }
        Assert.Equal(("import", "import-mod", null), RawBy(id));

        using (var space = Open("u-2", keep: true))
        {
            var person = space.GetObjectByKey<Person>(id)!;
            person.OwnModifiedBy = "sync";
            space.Delete(person);
            space.CommitChanges();
        }
        Assert.Equal(("import", "sync", "u-2"), RawBy(id));
    }

    [ConformanceFact]
    public async Task FailedOrCancelledSaveRestoresEverySystemField()
    {
        var updatedId = Save("u-1");
        var deletedId = Save("u-1");
        var initialTime = _time.Now.UtcDateTime;
        _time.Now = _time.Now.AddHours(2);

        using var space = Open("u-2");
        var added = NewPerson(space);
        var updated = space.GetObjectByKey<Person>(updatedId)!;
        var deleted = space.GetObjectByKey<Person>(deletedId)!;
        updated.Name = "Changed";
        space.Delete(deleted);

        Db.Execute("ALTER TABLE \"Person\" RENAME TO \"PersonMoved\"");
        Assert.ThrowsAny<Exception>(() => space.CommitChanges());
        Db.Execute("ALTER TABLE \"PersonMoved\" RENAME TO \"Person\"");

        Assert.Equal((default, default, null, null, false, null, null),
            (added.CreatedAt, added.ModifiedAt, added.CreatedBy, added.ModifiedBy, added.IsDeleted, added.DeletedAt, added.DeletedBy));
        Assert.Equal((initialTime, initialTime, "u-1", "u-1", false, null, null),
            (updated.CreatedAt, updated.ModifiedAt, updated.CreatedBy, updated.ModifiedBy, updated.IsDeleted, updated.DeletedAt, updated.DeletedBy));
        Assert.Equal((initialTime, initialTime, "u-1", "u-1", false, null, null),
            (deleted.CreatedAt, deleted.ModifiedAt, deleted.CreatedBy, deleted.ModifiedBy, deleted.IsDeleted, deleted.DeletedAt, deleted.DeletedBy));

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => space.CommitChangesAsync(cts.Token));

        Assert.Equal((default, default, null, null, false, null, null),
            (added.CreatedAt, added.ModifiedAt, added.CreatedBy, added.ModifiedBy, added.IsDeleted, added.DeletedAt, added.DeletedBy));
        Assert.Equal((initialTime, initialTime, "u-1", "u-1", false, null, null),
            (updated.CreatedAt, updated.ModifiedAt, updated.CreatedBy, updated.ModifiedBy, updated.IsDeleted, updated.DeletedAt, updated.DeletedBy));
        Assert.Equal((initialTime, initialTime, "u-1", "u-1", false, null, null),
            (deleted.CreatedAt, deleted.ModifiedAt, deleted.CreatedBy, deleted.ModifiedBy, deleted.IsDeleted, deleted.DeletedAt, deleted.DeletedBy));
    }
}
