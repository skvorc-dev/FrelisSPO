using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("5c6d7e8f-0a1b-4c2d-8e3f-a4b5c6d7e8f1")]
public partial class SwCountry : SPOObject<string>
{
    // D-125: only the entity's own code sets this; the tests use it where an application would have its own method.
    public string OwnId { get => Id; set => Id = value; }

    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

public sealed class BaseSwitchModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [Person.SpoMetadata];
}

public sealed class BaseSwitchStringModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [SwCountry.SpoMetadata];
}

/// <summary>
/// The model-wide <c>UseSoftDelete</c> and <c>UseVersioning</c> switches (D-77, D-52) on <c>SPOBaseObject</c> (Person) and
/// <c>SPOObject&lt;string&gt;</c> (SwCountry). Audit times are not switchable: they are the floor of D-92.
/// </summary>
public abstract class BaseObjectSwitchTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly FakeTime _time = new(new DateTimeOffset(2026, 11, 2, 9, 0, 0, TimeSpan.Zero));

    private static readonly string[] BaseColumns = ["Id", "CreatedAt", "ModifiedAt", "IsDeleted", "DeletedAt", "Version", "CreatedBy", "ModifiedBy", "DeletedBy"];
    private static readonly string[] OwnColumns = ["Name", "Age", "Balance", "Level", "Photo", "Joined"];

    // A null switch leaves the model default (on).
    private ISpoObjectSpace Open(bool? softDelete = null, bool? versioning = null, SpoSchemaMode mode = SpoSchemaMode.CreateOrCheck) =>
        Builder<BaseSwitchModule>(softDelete, versioning, mode).Build(NewProvider()).OpenObjectSpace(Db);

    private ISpoObjectSpace OpenStringKeyed(bool? softDelete = null, bool? versioning = null, SpoSchemaMode mode = SpoSchemaMode.CreateOrCheck) =>
        Builder<BaseSwitchStringModule>(softDelete, versioning, mode).Build(NewProvider()).OpenObjectSpace(Db);

    private SpoModelBuilder Builder<TModule>(bool? softDelete, bool? versioning, SpoSchemaMode mode) where TModule : ISpoModule, new()
    {
        var builder = new SpoModelBuilder().AddModule<TModule>().UseTimeProvider(_time).UseSchemaMode(mode);
        if (softDelete is { } soft)
            builder = builder.UseSoftDelete(soft);
        if (versioning is { } version)
            builder = builder.UseVersioning(version);
        return builder;
    }

    private static Person NewPerson(ISpoObjectSpace space, string name, int age = 0)
    {
        var created = space.CreateObject<Person>();
        created.Name = name;
        created.Age = age;
        created.Balance = 1m;
        created.Level = Tier.Basic;
        created.Joined = DateTimeOffset.UnixEpoch;
        return created;
    }

    private List<string> Columns(string table = "Person") => [.. Db.ColumnNames(table)];

    private object? Raw(string sql)
    {
        return Db.Scalar(sql);
    }

    private void Execute(string sql)
    {
        Db.Execute(Db.Ddl(sql));
    }

    private string Key(Guid key) => Db.GuidLiteral(key);

    // Person without the soft delete and version columns, as hand-written DDL (the audit times stay).
    private const string PersonWithoutSwitchedColumns = """
        CREATE TABLE "Person" ("Id" BLOB NOT NULL, "CreatedAt" TICKS NOT NULL, "ModifiedAt" TICKS NOT NULL, "CreatedBy" TEXT250, "ModifiedBy" TEXT250, "Name" TEXT NOT NULL,
        "Age" INT32, "Balance" DECIMAL NOT NULL, "Level" INT32 NOT NULL, "Photo" BYTES, "Joined" UTCTEXT NOT NULL, PRIMARY KEY ("Id"))
        """;

    // ---- The schema follows the switches (D-52, D-77).

    [ConformanceFact]
    public void DefaultKeepsEveryBaseColumn()
    {
        using (var space = Open()) space.CommitChanges();
        Assert.Equal(BaseColumns.Concat(OwnColumns), Columns());
    }

    [ConformanceFact]
    public void ExplicitTrueIsTheDefault()
    {
        using (var space = Open(softDelete: true, versioning: true)) space.CommitChanges();
        Assert.Equal(BaseColumns.Concat(OwnColumns), Columns());
    }

    [ConformanceFact]
    public void ModelSoftDeleteOffRemovesOnlyTheSoftDeleteColumns()
    {
        using (var space = Open(softDelete: false)) space.CommitChanges();
        Assert.Equal(new[] { "Id", "CreatedAt", "ModifiedAt", "Version", "CreatedBy", "ModifiedBy" }.Concat(OwnColumns), Columns());
    }

    [ConformanceFact]
    public void ModelVersioningOffRemovesOnlyTheVersionColumn()
    {
        using (var space = Open(versioning: false)) space.CommitChanges();
        Assert.Equal(new[] { "Id", "CreatedAt", "ModifiedAt", "IsDeleted", "DeletedAt", "CreatedBy", "ModifiedBy", "DeletedBy" }.Concat(OwnColumns), Columns());
    }

    [ConformanceFact]
    public void BothSwitchesOffLeaveTheKeyTheAuditTimesAndTheOwnColumns()
    {
        using (var space = Open(softDelete: false, versioning: false)) space.CommitChanges();
        Assert.Equal(new[] { "Id", "CreatedAt", "ModifiedAt", "CreatedBy", "ModifiedBy" }.Concat(OwnColumns), Columns());
    }

    [ConformanceFact]
    public void StringKeyedEntityFollowsTheSameSwitches()
    {
        using (var space = OpenStringKeyed(softDelete: false)) space.CommitChanges();
        Assert.Equal(["Id", "CreatedAt", "ModifiedAt", "Version", "CreatedBy", "ModifiedBy", "Name"], Columns("SwCountry"));
    }

    [ConformanceFact]
    public void StringKeyedEntityWithBothSwitchesOffKeepsTheKeyAndTheAuditTimes()
    {
        using (var space = OpenStringKeyed(softDelete: false, versioning: false)) space.CommitChanges();
        Assert.Equal(["Id", "CreatedAt", "ModifiedAt", "CreatedBy", "ModifiedBy", "Name"], Columns("SwCountry"));
    }

    [ConformanceFact]
    public void UseBaseObjectKeepsTheModelSwitchesSetBeforeAndAfterIt()
    {
        var model = new SpoModelBuilder().AddModule<BaseSwitchModule>().UseTimeProvider(_time)
            .UseSoftDelete(false)
            .UseBaseObject(o => o.KeepSuppliedAuditTimes())
            .UseVersioning(false)
            .Build(NewProvider());
        using (var space = model.OpenObjectSpace(Db)) space.CommitChanges();
        Assert.Equal(new[] { "Id", "CreatedAt", "ModifiedAt", "CreatedBy", "ModifiedBy" }.Concat(OwnColumns), Columns());
    }

    // ---- CheckOnly against hand-written DDL and after a flipped switch (D-52, D-109).

    [ConformanceFact]
    public void CheckOnlyAcceptsHandWrittenDdlWithoutTheSwitchedOffColumns()
    {
        Execute(PersonWithoutSwitchedColumns);

        Guid id;
        using (var space = Open(softDelete: false, versioning: false, mode: SpoSchemaMode.CheckOnly))
        {
            id = NewPerson(space, "ann", 30).Id;
            space.CommitChanges();
        }

        using var check = Open(softDelete: false, versioning: false, mode: SpoSchemaMode.CheckOnly);
        var loaded = check.GetObjectByKey<Person>(id)!;
        Assert.Equal("ann", loaded.Name);
        Assert.Equal(30, loaded.Age);
    }

    [ConformanceFact]
    public void CheckOnlyRejectsHandWrittenDdlThatLacksAColumnTheModelStillKeeps()
    {
        Execute(PersonWithoutSwitchedColumns);

        var ex = Assert.Throws<SpoSchemaMismatchException>(() => Open(softDelete: false, mode: SpoSchemaMode.CheckOnly));
        Assert.Equal(SpoSchemaMismatchKind.MissingColumn, ex.Kind);
        Assert.Equal("Version", ex.Column);
    }

    [ConformanceFact]
    public void CheckOnlyNamesTheExtraSoftDeleteColumnAfterTheSwitchIsFlippedOff()
    {
        using (var space = Open()) space.CommitChanges(); // the table is created with every column

        var ex = Assert.Throws<SpoSchemaMismatchException>(() => Open(softDelete: false, mode: SpoSchemaMode.CheckOnly));
        Assert.Equal(SpoSchemaMismatchKind.ExtraColumn, ex.Kind);
        Assert.Equal("Person", ex.Table);
        Assert.Equal("IsDeleted", ex.Column);
    }

    [ConformanceFact]
    public void CheckOnlyNamesTheExtraVersionColumnAfterVersioningIsFlippedOff()
    {
        using (var space = Open()) space.CommitChanges();

        var ex = Assert.Throws<SpoSchemaMismatchException>(() => Open(versioning: false, mode: SpoSchemaMode.CheckOnly));
        Assert.Equal(SpoSchemaMismatchKind.ExtraColumn, ex.Kind);
        Assert.Equal("Version", ex.Column);
    }

    [ConformanceFact]
    public void CheckOnlyNamesTheMissingColumnAfterTheSwitchIsFlippedOn()
    {
        using (var space = Open(softDelete: false, versioning: false)) space.CommitChanges(); // created without the switched columns

        var ex = Assert.Throws<SpoSchemaMismatchException>(() => Open(mode: SpoSchemaMode.CheckOnly));
        Assert.Equal(SpoSchemaMismatchKind.MissingColumn, ex.Kind);
        Assert.Equal("Person", ex.Table);
        Assert.Equal("IsDeleted", ex.Column);
    }

    [ConformanceFact]
    public void CreateOrCheckAfterAFlippedSwitchFailsAndChangesNothing()
    {
        using (var space = Open()) space.CommitChanges();

        Assert.Throws<SpoSchemaMismatchException>(() => Open(softDelete: false));
        Assert.Equal(BaseColumns.Concat(OwnColumns), Columns()); // nothing is migrated (D-109)
    }

    [ConformanceFact]
    public void CheckOnlyNamesTheColumnsOfAStringKeyedTableAfterTheSwitchIsFlipped()
    {
        using (var space = OpenStringKeyed(softDelete: false, versioning: false)) space.CommitChanges();

        var ex = Assert.Throws<SpoSchemaMismatchException>(() => OpenStringKeyed(mode: SpoSchemaMode.CheckOnly));
        Assert.Equal((SpoSchemaMismatchKind.MissingColumn, "SwCountry", "IsDeleted"), (ex.Kind, ex.Table, ex.Column));
    }

    // ---- CRUD and deletes.

    [ConformanceFact]
    public void BothSwitchesOffCreateReadUpdateAndQuery()
    {
        Guid id;
        using (var space = Open(softDelete: false, versioning: false))
        {
            id = NewPerson(space, "ann", 30).Id;
            space.CommitChanges();
        }

        using (var space = Open(softDelete: false, versioning: false))
        {
            space.GetObjectByKey<Person>(id)!.Age = 31;
            space.CommitChanges();
        }

        using var check = Open(softDelete: false, versioning: false);
        Assert.Equal(31, check.GetObjectByKey<Person>(id)!.Age);
        Assert.Single(check.Query<Person>().Where(p => p.Age == 31).ToList());
        Assert.Equal(1, check.Query<Person>().Count());
    }

    [ConformanceFact]
    public void SoftDeleteOffDeleteIsARealDelete()
    {
        Guid id;
        using (var space = Open(softDelete: false))
        {
            id = NewPerson(space, "ann").Id;
            space.CommitChanges();
        }

        using (var space = Open(softDelete: false))
        {
            space.Delete(space.GetObjectByKey<Person>(id)!);
            space.CommitChanges();
        }

        Assert.Equal(0L, Raw("SELECT count(*) FROM \"Person\""));
        using var check = Open(softDelete: false);
        Assert.Null(check.GetObjectByKey<Person>(id));
        Assert.Empty(check.Query<Person>().ToList());
    }

    [ConformanceFact]
    public void SoftDeleteOnDeleteKeepsTheRowAndHidesIt()
    {
        Guid id;
        using (var space = Open(softDelete: true))
        {
            id = NewPerson(space, "ann").Id;
            space.CommitChanges();
        }

        using (var space = Open(softDelete: true))
        {
            space.Delete(space.GetObjectByKey<Person>(id)!);
            space.CommitChanges();
        }

        Assert.Equal(1L, Raw("SELECT count(*) FROM \"Person\""));
        Assert.True(Db.ToBoolean(Raw("SELECT \"IsDeleted\" FROM \"Person\"")!));
        using var check = Open(softDelete: true);
        Assert.Null(check.GetObjectByKey<Person>(id));
        Assert.Single(check.Query<Person>().IncludeDeleted().ToList());
    }

    [ConformanceFact]
    public void SoftDeleteOffOnAStringKeyedEntityDeletesTheRow()
    {
        using (var space = OpenStringKeyed(softDelete: false))
        {
            space.CreateObject<SwCountry>("HR").Name = "Croatia";
            space.CommitChanges();
        }

        using (var space = OpenStringKeyed(softDelete: false))
        {
            space.Delete(space.GetObjectByKey<SwCountry>("HR")!);
            space.CommitChanges();
        }

        Assert.Equal(0L, Raw("SELECT count(*) FROM \"SwCountry\""));
        using var check = OpenStringKeyed(softDelete: false);
        Assert.Null(check.GetObjectByKey<SwCountry>("HR"));
    }

    [ConformanceFact]
    public void SoftDeleteOffIncludeDeletedIsNotSupported()
    {
        using var space = Open(softDelete: false);
        var ex = Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<Person>().IncludeDeleted().ToList());
        Assert.Equal("SPO1013", ex.Code);
    }

    [ConformanceFact]
    public void SoftDeleteOffIncludeDeletedOnAStringKeyedEntityIsNotSupported()
    {
        using var space = OpenStringKeyed(softDelete: false);
        var ex = Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<SwCountry>().IncludeDeleted().ToList());
        Assert.Equal("SPO1013", ex.Code);
    }

    [ConformanceFact]
    public async Task SoftDeleteOffAsyncSaveAndDeleteAreRealDeletes()
    {
        Guid id;
        using (var space = Open(softDelete: false))
        {
            id = NewPerson(space, "ann").Id;
            await space.CommitChangesAsync(CancellationToken.None);
        }

        using (var space = Open(softDelete: false))
        {
            var loaded = await space.GetObjectByKeyAsync<Person>(id, CancellationToken.None);
            space.Delete(loaded!);
            await space.CommitChangesAsync(CancellationToken.None);
        }

        Assert.Equal(0L, Raw("SELECT count(*) FROM \"Person\""));
    }

    // ---- Versioning and audit times.

    [ConformanceFact]
    public void VersioningOffUpdatesWithoutAVersionCheck()
    {
        Guid id;
        using (var space = Open(versioning: false))
        {
            id = NewPerson(space, "ann", 1).Id;
            space.CommitChanges();
        }

        using var first = Open(versioning: false);
        using var second = Open(versioning: false);
        first.GetObjectByKey<Person>(id)!.Name = "from first";
        second.GetObjectByKey<Person>(id)!.Age = 9;
        first.CommitChanges();
        second.CommitChanges(); // no version to conflict with: each save writes only its changed columns

        using var check = Open(versioning: false);
        var loaded = check.GetObjectByKey<Person>(id)!;
        Assert.Equal("from first", loaded.Name);
        Assert.Equal(9, loaded.Age);
    }

    [ConformanceFact]
    public void VersioningOnStillRejectsAConflictingUpdate()
    {
        Guid id;
        using (var space = Open(versioning: true))
        {
            id = NewPerson(space, "ann", 1).Id;
            space.CommitChanges();
        }

        using var first = Open(versioning: true);
        using var second = Open(versioning: true);
        first.GetObjectByKey<Person>(id)!.Name = "from first";
        second.GetObjectByKey<Person>(id)!.Age = 9;
        first.CommitChanges();

        Assert.Throws<SpoConcurrencyException>(() => second.CommitChanges());
    }

    [ConformanceFact]
    public void VersioningOffOnAStringKeyedEntityUpdatesWithoutAVersionCheck()
    {
        using (var space = OpenStringKeyed(versioning: false))
        {
            space.CreateObject<SwCountry>("HR").Name = "Croatia";
            space.CommitChanges();
        }

        using var first = OpenStringKeyed(versioning: false);
        using var second = OpenStringKeyed(versioning: false);
        first.GetObjectByKey<SwCountry>("HR")!.Name = "first";
        second.GetObjectByKey<SwCountry>("HR")!.Name = "second";
        first.CommitChanges();
        second.CommitChanges(); // the last writer wins: there is no version to conflict with

        using var check = OpenStringKeyed(versioning: false);
        Assert.Equal("second", check.GetObjectByKey<SwCountry>("HR")!.Name);
    }

    [ConformanceFact]
    public void VersioningOffUpdateOfARowDeletedElsewhereIsStillAnError()
    {
        Guid id;
        using (var space = Open(versioning: false))
        {
            id = NewPerson(space, "ann").Id;
            space.CommitChanges();
        }

        using var stale = Open(versioning: false);
        var person = stale.GetObjectByKey<Person>(id)!;
        Execute($"DELETE FROM \"Person\" WHERE \"Id\" = {Key(id)}");
        person.Name = "too late";

        var ex = Assert.Throws<SpoObjectSpaceException>(() => stale.CommitChanges());
        Assert.Equal("SPO1021", ex.Code);
    }

    [ConformanceFact]
    public void AuditTimesAreStillSetWhenBothSwitchesAreOff()
    {
        Guid id;
        var created = _time.Now.UtcDateTime;
        using (var space = Open(softDelete: false, versioning: false))
        {
            var person = NewPerson(space, "ann");
            id = person.Id;
            space.CommitChanges();
            Assert.Equal(created, person.CreatedAt);
            Assert.Equal(created, person.ModifiedAt);
        }

        _time.Now = _time.Now.AddHours(1);
        using (var space = Open(softDelete: false, versioning: false))
        {
            space.GetObjectByKey<Person>(id)!.Name = "changed";
            space.CommitChanges();
        }

        using var check = Open(softDelete: false, versioning: false);
        var loaded = check.GetObjectByKey<Person>(id)!;
        Assert.Equal(created, loaded.CreatedAt);
        Assert.Equal(_time.Now.UtcDateTime, loaded.ModifiedAt);
    }

    // ---- Rollback restores the tracking state (D-30).

    [ConformanceFact]
    public void FailedSaveWithBothSwitchesOffRollsBackAndKeepsTheTrackedState()
    {
        Guid kept;
        using (var space = Open(softDelete: false, versioning: false))
        {
            kept = NewPerson(space, "kept").Id;
            space.CommitChanges();
        }

        using var space2 = Open(softDelete: false, versioning: false);
        var person = space2.GetObjectByKey<Person>(kept)!;
        person.Name = "changed";
        var added = NewPerson(space2, "added");
        Execute($"DELETE FROM \"Person\" WHERE \"Id\" = {Key(kept)}");

        var ex = Assert.Throws<SpoObjectSpaceException>(() => space2.CommitChanges());
        Assert.Equal("SPO1021", ex.Code);
        Assert.Equal(0L, Raw("SELECT count(*) FROM \"Person\"")); // the insert was rolled back as well
        Assert.Equal("changed", person.Name); // the user's value stays
        Assert.Same(person, space2.GetObjectByKey<Person>(kept)); // and the entity stays tracked
        Assert.NotEqual(Guid.Empty, added.Id);
    }

    [ConformanceFact]
    public async Task AsyncFailedSaveWithBothSwitchesOffRollsBack()
    {
        Guid kept;
        using (var space = Open(softDelete: false, versioning: false))
        {
            kept = NewPerson(space, "kept").Id;
            await space.CommitChangesAsync(CancellationToken.None);
        }

        using var space2 = Open(softDelete: false, versioning: false);
        var person = await space2.GetObjectByKeyAsync<Person>(kept, CancellationToken.None);
        person!.Age = 77;
        Execute($"DELETE FROM \"Person\" WHERE \"Id\" = {Key(kept)}");

        var ex = await Assert.ThrowsAsync<SpoObjectSpaceException>(() => space2.CommitChangesAsync(CancellationToken.None));
        Assert.Equal("SPO1021", ex.Code);
        Assert.Equal(0L, Raw("SELECT count(*) FROM \"Person\""));
    }

    [ConformanceFact]
    public void DefaultModelStillRoundTripsTheOwnColumns()
    {
        Guid id;
        using (var space = Open())
        {
            id = NewPerson(space, "ann", 5).Id;
            space.CommitChanges();
        }

        using var check = Open();
        var loaded = check.GetObjectByKey<Person>(id)!;
        Assert.Equal("ann", loaded.Name);
        Assert.Equal(5, loaded.Age);
        Assert.Equal(Tier.Basic, loaded.Level);
    }
}
