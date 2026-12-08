using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("4d0c1f8e-2a6b-4c3d-9e7f-5a1b2c3d4e51")]
public partial class LiteNote : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); } = "";
    [SpoField(2)] public int Rank { get => field; set => SetPropertyValue(nameof(Rank), ref field, value); }
}

public sealed class LiteNoteModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [LiteNote.SpoMetadata];
}

public sealed class MixedLiteModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [Person.SpoMetadata, LiteNote.SpoMetadata];
}

/// <summary>Saving <c>SPOLiteObject&lt;TKey&gt;</c> rows (D-110): own columns only, partial updates, real deletes, no version check, rollback, and a model that mixes lite and full objects.</summary>
public abstract class LiteObjectSaveTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly FakeTime _time = new(new DateTimeOffset(2026, 11, 2, 9, 0, 0, TimeSpan.Zero));

    private ISpoObjectSpace Open() =>
        new SpoModelBuilder().AddModule<LiteNoteModule>().UseTimeProvider(_time)
            .Build(NewProvider()).OpenObjectSpace(Db);

    private ISpoObjectSpace OpenMixed() =>
        new SpoModelBuilder().AddModule<MixedLiteModule>().UseTimeProvider(_time)
            .Build(NewProvider()).OpenObjectSpace(Db);

    private object? Raw(string sql)
    {
        return Db.Scalar(sql);
    }

    private void Execute(string sql)
    {
        Db.Execute(Db.Ddl(sql));
    }

    private string Key(Guid key) => Db.GuidLiteral(key);

    private static LiteNote NewNote(ISpoObjectSpace space, string text, int rank = 0)
    {
        var created = space.CreateObject<LiteNote>();
        created.Text = text;
        created.Rank = rank;
        return created;
    }

    [ConformanceFact]
    public void LiteTableHasOnlyIdAndItsOwnColumnsAndIdAsPrimaryKey()
    {
        using var space = Open();
        space.CommitChanges();

        Assert.Equal(["Id", "Text", "Rank"], ColumnNames("LiteNote"));
        Assert.Equal("Id", Db.PrimaryKeyColumn("LiteNote"));
    }

    private List<string> ColumnNames(string table) => [.. Db.ColumnNames(table)];

    [ConformanceFact]
    public void AddWithEmptyKeyGetsAUuidV7AndSaves()
    {
        Guid id;
        using (var space = Open())
        {
            var note = NewNote(space, "first", 3);
            id = note.Id;
            Assert.NotEqual(Guid.Empty, id);
            Assert.Equal('7', id.ToString("N")[12]); // the version nibble of a UUIDv7
            space.CommitChanges();
        }

        Assert.Equal(1L, Raw("SELECT count(*) FROM \"LiteNote\""));
        using var check = Open();
        var loaded = check.GetObjectByKey<LiteNote>(id)!;
        Assert.Equal("first", loaded.Text);
        Assert.Equal(3, loaded.Rank);
    }

    [ConformanceFact]
    public void AddWithAnExplicitKeyKeepsIt()
    {
        var key = Guid.Parse("11111111-2222-3333-4444-555555555555");
        using (var space = Open())
        {
            space.CreateObject<LiteNote>(key).Text = "explicit";
            space.CommitChanges();
        }

        using var check = Open();
        Assert.Equal("explicit", check.GetObjectByKey<LiteNote>(key)!.Text);
    }

    [ConformanceFact]
    public void UpdateChangesOnlyTheChangedColumnsAndNeedsNoVersion()
    {
        Guid id;
        using (var space = Open())
        {
            id = NewNote(space, "before", 1).Id;
            space.CommitChanges();
        }

        using (var space = Open())
        {
            space.GetObjectByKey<LiteNote>(id)!.Text = "after";
            space.CommitChanges();
        }

        Assert.Equal("after", Raw($"SELECT \"Text\" FROM \"LiteNote\" WHERE \"Id\" = {Key(id)}"));
        Assert.DoesNotContain("Version", ColumnNames("LiteNote"));
    }

    [ConformanceFact]
    public void TwoUpdatesToDifferentColumnsBothSurviveWithoutAVersionCheck()
    {
        Guid id;
        using (var space = Open())
        {
            id = NewNote(space, "start", 1).Id;
            space.CommitChanges();
        }

        using var first = Open();
        using var second = Open();
        first.GetObjectByKey<LiteNote>(id)!.Text = "from first";
        second.GetObjectByKey<LiteNote>(id)!.Rank = 9;
        first.CommitChanges();
        second.CommitChanges(); // no version to conflict with: only the changed column is written

        using var check = Open();
        var loaded = check.GetObjectByKey<LiteNote>(id)!;
        Assert.Equal("from first", loaded.Text);
        Assert.Equal(9, loaded.Rank);
    }

    [ConformanceFact]
    public void DeleteIsARealDeleteAndTheRowIsGone()
    {
        Guid id;
        using (var space = Open())
        {
            id = NewNote(space, "gone").Id;
            space.CommitChanges();
        }

        using (var space = Open())
        {
            space.Delete(space.GetObjectByKey<LiteNote>(id)!);
            space.CommitChanges();
        }

        Assert.Equal(0L, Raw("SELECT count(*) FROM \"LiteNote\""));
        using var check = Open();
        Assert.Null(check.GetObjectByKey<LiteNote>(id));
        Assert.Empty(check.Query<LiteNote>().ToList());
    }

    [ConformanceFact]
    public void UpdateOfARowDeletedElsewhereIsRejectedAndNothingIsSaved()
    {
        Guid id;
        using (var space = Open())
        {
            id = NewNote(space, "kept").Id;
            space.CommitChanges();
        }

        using var stale = Open();
        var note = stale.GetObjectByKey<LiteNote>(id)!;
        Execute($"DELETE FROM \"LiteNote\" WHERE \"Id\" = {Key(id)}");
        note.Text = "too late";

        var ex = Assert.Throws<SpoObjectSpaceException>(() => stale.CommitChanges());
        Assert.Equal("SPO1021", ex.Code);
        Assert.Equal(0L, Raw("SELECT count(*) FROM \"LiteNote\""));
    }

    [ConformanceFact]
    public void DeleteOfARowDeletedElsewhereIsRejected()
    {
        Guid id;
        using (var space = Open())
        {
            id = NewNote(space, "gone already").Id;
            space.CommitChanges();
        }

        using var stale = Open();
        var note = stale.GetObjectByKey<LiteNote>(id)!;
        Execute($"DELETE FROM \"LiteNote\" WHERE \"Id\" = {Key(id)}");
        stale.Delete(note);

        var ex = Assert.Throws<SpoObjectSpaceException>(() => stale.CommitChanges());
        Assert.Equal("SPO1021", ex.Code);
    }

    [ConformanceFact]
    public async Task SaveChangesAsyncInsertsAndDeletesLiteRows()
    {
        Guid id;
        using (var space = Open())
        {
            id = NewNote(space, "async").Id;
            await space.CommitChangesAsync(CancellationToken.None);
        }

        using (var space = Open())
        {
            var note = await space.GetObjectByKeyAsync<LiteNote>(id, CancellationToken.None);
            space.Delete(note!);
            await space.CommitChangesAsync(CancellationToken.None);
        }

        Assert.Equal(0L, Raw("SELECT count(*) FROM \"LiteNote\""));
    }

    [ConformanceFact]
    public void WhereOrderByAndCountWorkOnLiteObjects()
    {
        using (var space = Open())
        {
            NewNote(space, "a", 2);
            NewNote(space, "b", 5);
            NewNote(space, "c", 1);
            NewNote(space, "d", 7);
            space.CommitChanges();
        }

        using var check = Open();
        Assert.Equal(["b", "d"], check.Query<LiteNote>().Where(n => n.Rank > 4).OrderBy(n => n.Rank).ToList().Select(n => n.Text));
        Assert.Equal(4, check.Query<LiteNote>().Count());
    }

    [ConformanceFact]
    public void IncludeDeletedOnALiteObjectIsNotSupported()
    {
        using var space = Open();
        var ex = Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<LiteNote>().IncludeDeleted().ToList());
        Assert.Equal("SPO1013", ex.Code);
    }

    [ConformanceFact]
    public void AFailedSaveRollsBackLiteInsertsAndDeletes()
    {
        Guid person;
        Guid id;
        using (var space = OpenMixed())
        {
            var person2 = space.CreateObject<Person>();
            person2.Name = "ann";
            person2.Balance = 1m;
            person2.Level = Tier.Basic;
            person2.Joined = DateTimeOffset.UnixEpoch;
            person = person2.Id;
            id = NewNote(space, "kept").Id;
            space.CommitChanges();
        }

        using var first = OpenMixed();
        using var second = OpenMixed();
        first.GetObjectByKey<Person>(person)!.Name = "first";
        second.GetObjectByKey<Person>(person)!.Name = "second";
        second.CommitChanges(); // moves the person's version on, so first's save must conflict

        NewNote(first, "never saved");
        first.Delete(first.GetObjectByKey<LiteNote>(id)!);
        Assert.Throws<SpoConcurrencyException>(() => first.CommitChanges());

        Assert.Equal(1L, Raw("SELECT count(*) FROM \"LiteNote\"")); // the insert was rolled back
        Assert.Equal("kept", Raw("SELECT \"Text\" FROM \"LiteNote\""));
        Assert.Null(first.GetObjectByKey<LiteNote>(id)); // the failed save keeps the pending delete (D-30); the row itself was rolled back
        using var check = OpenMixed();
        Assert.NotNull(check.GetObjectByKey<LiteNote>(id)); // the delete was rolled back too
    }

    [ConformanceFact]
    public void MixedModelSoftDeletesAnSpoBaseObjectAndHardDeletesALiteObjectInOneSave()
    {
        Guid person;
        Guid id;
        using (var space = OpenMixed())
        {
            var person2 = space.CreateObject<Person>();
            person2.Name = "bob";
            person2.Balance = 2m;
            person2.Level = Tier.Gold;
            person2.Joined = DateTimeOffset.UnixEpoch;
            person = person2.Id;
            id = NewNote(space, "both").Id;
            space.CommitChanges();
        }

        using (var space = OpenMixed())
        {
            space.Delete(space.GetObjectByKey<Person>(person)!);
            space.Delete(space.GetObjectByKey<LiteNote>(id)!);
            space.CommitChanges();
        }

        Assert.True(Db.ToBoolean(Raw($"SELECT \"IsDeleted\" FROM \"Person\" WHERE \"Id\" = {Key(person)}")!));
        Assert.Equal(0L, Raw("SELECT count(*) FROM \"LiteNote\""));
    }
}
