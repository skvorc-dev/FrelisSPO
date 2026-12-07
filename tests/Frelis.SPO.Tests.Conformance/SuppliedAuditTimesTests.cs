using System.Globalization;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

public sealed class SuppliedAuditModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [Person.SpoMetadata];
}

// AUD-01: the audit times the application supplies are kept only when the model opts in; the default stamps them as before.
public abstract class SuppliedAuditTimesTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly DateTime Supplied = new(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
    private static readonly DateTime Save = new(2026, 11, 6, 10, 0, 0, DateTimeKind.Utc);
    private readonly FakeTime _time = new(new DateTimeOffset(Save, TimeSpan.Zero));

    private ISpoObjectSpace Open(bool keep, SpoDateTimeFormat format = SpoDateTimeFormat.Ticks)
    {
        var builder = new SpoModelBuilder().AddModule<SuppliedAuditModule>().UseTimeProvider(_time).UseStorageFormats(new SpoStorageFormats { DateTime = format });
        if (keep)
            builder = builder.UseBaseObject(o => o.KeepSuppliedAuditTimes());
        return builder.Build(NewProvider()).OpenObjectSpace(Db);
    }

    private static Person NewPerson(ISpoObjectSpace space, DateTime createdAt, DateTime modifiedAt)
    {
        var created = space.CreateObject<Person>();
        created.Name = "Imported";
        created.Balance = 1m;
        created.Level = Tier.Basic;
        created.Joined = DateTimeOffset.UnixEpoch;
        created.OwnCreatedAt = createdAt;
        created.OwnModifiedAt = modifiedAt;
        return created;
    }

    private long Count() => Convert.ToInt64(Db.Scalar("SELECT count(*) FROM \"Person\""), CultureInfo.InvariantCulture);

    // ---- Add

    [ConformanceFact]
    public void DefaultStampsSuppliedAuditTimesOnAdd()
    {
        Guid id;
        using (var space = Open(keep: false))
        {
            id = NewPerson(space, Supplied, Supplied).Id;
            space.CommitChanges();
        }

        using var check = Open(keep: false);
        var loaded = check.GetObjectByKey<Person>(id)!;
        Assert.Equal((Save, Save), (loaded.CreatedAt, loaded.ModifiedAt));
    }

    [ConformanceFact]
    public void KeptSuppliedAuditTimesOnAdd()
    {
        Guid id;
        using (var space = Open(keep: true))
        {
            id = NewPerson(space, Supplied, Supplied.AddDays(1)).Id;
            space.CommitChanges();
        }

        using var check = Open(keep: true);
        var loaded = check.GetObjectByKey<Person>(id)!;
        Assert.Equal((DateTimeKind.Utc, Supplied, Supplied.AddDays(1)), (loaded.CreatedAt.Kind, loaded.CreatedAt, loaded.ModifiedAt));
    }

    [ConformanceFact]
    public void DefaultAuditTimesAreStillStampedOnAddWhenKept()
    {
        Guid bothDefault;
        Guid createdOnly;
        using (var space = Open(keep: true))
        {
            bothDefault = NewPerson(space, default, default).Id;
            createdOnly = NewPerson(space, Supplied, default).Id;
            space.CommitChanges();
        }

        using var check = Open(keep: true);
        Assert.Equal((Save, Save), (check.GetObjectByKey<Person>(bothDefault)!.CreatedAt, check.GetObjectByKey<Person>(bothDefault)!.ModifiedAt));
        Assert.Equal((Supplied, Save), (check.GetObjectByKey<Person>(createdOnly)!.CreatedAt, check.GetObjectByKey<Person>(createdOnly)!.ModifiedAt));
    }

    // ---- Update

    [ConformanceFact]
    public void DefaultStampsAModifiedAtTheApplicationChangedOnUpdate()
    {
        Guid id;
        using (var seed = Open(keep: false))
        {
            id = NewPerson(seed, Save, Save).Id;
            seed.CommitChanges();
        }

        using (var space = Open(keep: false))
        {
            var person = space.GetObjectByKey<Person>(id)!;
            person.OwnModifiedAt = Supplied;
            person.Name = "Changed";
            space.CommitChanges();
        }

        using var check = Open(keep: false);
        Assert.Equal((Save, "Changed"), (check.GetObjectByKey<Person>(id)!.ModifiedAt, check.GetObjectByKey<Person>(id)!.Name));
    }

    [ConformanceFact]
    public void KeptModifiedAtTheApplicationChangedOnUpdate()
    {
        Guid id;
        using (var seed = Open(keep: true))
        {
            id = NewPerson(seed, Save, Save).Id;
            seed.CommitChanges();
        }

        using (var space = Open(keep: true))
        {
            var person = space.GetObjectByKey<Person>(id)!;
            person.OwnModifiedAt = Supplied;
            person.Name = "Changed";
            space.CommitChanges();
        }

        using var check = Open(keep: true);
        var loaded = check.GetObjectByKey<Person>(id)!;
        Assert.Equal((Supplied, "Changed"), (loaded.ModifiedAt, loaded.Name));
    }

    [ConformanceFact]
    public void UnchangedModifiedAtIsStampedOnUpdateWhenKept()
    {
        Guid id;
        using (var seed = Open(keep: true))
        {
            id = NewPerson(seed, Supplied, Supplied).Id;
            seed.CommitChanges();
        }

        using (var space = Open(keep: true))
        {
            var person = space.GetObjectByKey<Person>(id)!;
            person.Name = "Changed";
            space.CommitChanges();
        }

        using var check = Open(keep: true);
        var loaded = check.GetObjectByKey<Person>(id)!;
        Assert.Equal((Supplied, Save, "Changed"), (loaded.CreatedAt, loaded.ModifiedAt, loaded.Name));
    }

    [ConformanceFact]
    public void ModifiedAtChangedToDefaultIsStampedOnUpdateWhenKept()
    {
        Guid id;
        using (var seed = Open(keep: true))
        {
            id = NewPerson(seed, Supplied, Supplied).Id;
            seed.CommitChanges();
        }

        using (var space = Open(keep: true))
        {
            var person = space.GetObjectByKey<Person>(id)!;
            person.OwnModifiedAt = default;
            space.CommitChanges();
        }

        using var check = Open(keep: true);
        Assert.Equal(Save, check.GetObjectByKey<Person>(id)!.ModifiedAt);
    }

    // ---- Storage rules still apply to a kept value

    [ConformanceFact]
    public void KeptNonUtcTimeFailsWithSpo1007AndNothingIsWritten()
    {
        using (var space = Open(keep: true))
        {
            NewPerson(space, new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Local), Supplied);
            var failure = ThrowsValueError(() => space.CommitChanges());
            Assert.Equal(("SPO1007", "Person", "CreatedAt"), (failure.Code, failure.Table, failure.Column));
        }

        Assert.Equal(0, Count());
    }

    [ConformanceFact]
    public void KeptSubMicrosecondTimeFailsWithSpo1022AndNothingIsChanged()
    {
        Guid id;
        // The text format rejects finer ticks on every provider; the ticks format does not on SQLite (SPO1022 is for text and PostgreSQL).
        using (var seed = Open(keep: true, SpoDateTimeFormat.TextUtc))
        {
            id = NewPerson(seed, Save, Save).Id;
            seed.CommitChanges();
        }

        using (var space = Open(keep: true, SpoDateTimeFormat.TextUtc))
        {
            var person = space.GetObjectByKey<Person>(id)!;
            person.OwnModifiedAt = Supplied.AddTicks(1);
            var failure = ThrowsValueError(() => space.CommitChanges());
            Assert.Equal(("SPO1022", "Person", "ModifiedAt"), (failure.Code, failure.Table, failure.Column));
        }

        using var check = Open(keep: true, SpoDateTimeFormat.TextUtc);
        Assert.Equal(Save, check.GetObjectByKey<Person>(id)!.ModifiedAt);
    }
}
