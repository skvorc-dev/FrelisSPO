using System.Globalization;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>A class with a generated key that records what its hooks see; the name is unique, so a second one makes a commit fail.</summary>
[SpoDatabaseKey]
[SpoIndex(nameof(Title), Unique = true)]
[SpoEntity("9b1c4e20-6a7d-4f31-8c52-1d0e9a7b3c21")]
public partial class DkNote : SPOObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";

    public List<string> Seen { get; } = [];

    protected override void OnSaving(SpoSavingContext save) => Seen.Add("saving " + Id.ToString(CultureInfo.InvariantCulture));

    protected override void OnSavingServer(SpoSavingContext save) => Seen.Add("server " + Id.ToString(CultureInfo.InvariantCulture));

    protected override void OnSaved() => Seen.Add("saved " + Id.ToString(CultureInfo.InvariantCulture));
}

/// <summary>A class with a generated key and no other column: its insert names no value at all.</summary>
[SpoDatabaseKey]
[SpoEntity("9b1c4e20-6a7d-4f31-8c52-1d0e9a7b3c22")]
public partial class DkTicket : SPOLiteObject<long>;

/// <summary>A class with a generated key whose soft delete is a legacy marker (cards P1.F20.2a and P1.F20.3a).</summary>
[SpoDatabaseKey]
[SpoLegacyColumns(SoftDeleteMarker = "DeletedMark")]
[SpoEntity("9b1c4e20-6a7d-4f31-8c52-1d0e9a7b3c2f")]
public partial class DkMarked : SPOObject<long>
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

public sealed class DkMarkedModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [DkMarked.SpoMetadata];
}

public sealed class DkNoteModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [DkNote.SpoMetadata, DkTicket.SpoMetadata, DkEntry.SpoMetadata];
}

/// <summary>Inserting objects whose key the database generates (card P1.F20.2a, D-135): pending, read back, failures and the refusals.</summary>
public abstract class DatabaseKeyTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private SpoModel Model<TModule>() where TModule : ISpoModule, new() => new SpoModelBuilder().AddModule<TModule>().Build(NewProvider());

    private long Count(string table) => Convert.ToInt64(Db.Scalar($"SELECT count(*) FROM \"{table}\""), CultureInfo.InvariantCulture);

    private static DkEntry Entry(ISpoObjectSpace space, string name)
    {
        var entry = space.CreateObject<DkEntry>();
        entry.Name = name;
        return entry;
    }

    private static DkNote Note(ISpoObjectSpace space, string title)
    {
        var note = space.CreateObject<DkNote>();
        note.Title = title;
        return note;
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OneObjectAndAThousandMoreGetKeysThatTheIdentityMapFinds(bool async)
    {
        var model = Model<DkNoteModule>();
        using var space = Open(model);
        var first = Entry(space, "first");
        Assert.Equal(0L, first.Id);
        Assert.True(space.IsNewObject(first));
        await Commit(space, async);
        Assert.True(first.Id > 0);
        Assert.Same(first, space.GetObjectByKey<DkEntry>(first.Id));

        var more = Enumerable.Range(0, 1000).Select(i => Entry(space, "n" + i.ToString(CultureInfo.InvariantCulture))).ToList();
        // Every one is pending with the same Id, and none of them collides with another.
        Assert.All(more, e => Assert.Equal(0L, e.Id));
        Assert.Equal(1000, space.ModifiedObjects.Count);
        await Commit(space, async);

        Assert.Equal(1000, more.Select(static e => e.Id).Distinct().Count());
        Assert.All(more, e => Assert.Same(e, space.GetObjectByKey<DkEntry>(e.Id)));
        Assert.All(more, e => Assert.False(space.IsNewObject(e)));
        Assert.Empty(space.ModifiedObjects);
        Assert.Equal(1001L, Count("DkEntry"));
        using var check = Open(model);
        Assert.Equal(more[500].Name, check.GetObjectByKey<DkEntry>(more[500].Id)!.Name);

        // The saved object is an ordinary one afterwards: changed and deleted by its key.
        more[0].Name = "changed";
        space.Delete(more[1]);
        await Commit(space, async);
        Assert.Equal(1000L, Count("DkEntry"));
        using var again = Open(model);
        Assert.Equal("changed", again.GetObjectByKey<DkEntry>(more[0].Id)!.Name);
    }

    private static async Task Commit(ISpoObjectSpace space, bool async)
    {
        if (async)
            await space.CommitChangesAsync();
        else
            space.CommitChanges();
    }

    [ConformanceFact]
    public void AClassWithOnlyAKeyIsInserted()
    {
        using var space = Open(Model<DkNoteModule>());
        var (one, two) = (space.CreateObject<DkTicket>(), space.CreateObject<DkTicket>());
        space.CommitChanges();

        Assert.True(one.Id > 0 && two.Id > 0 && one.Id != two.Id);
        Assert.Equal(2L, Count("DkTicket"));
    }

    private sealed class GeneratedKeySink : ISpoServerChangeSink
    {
        public SpoServerChanges? Changes { get; private set; }

        public void ServerChanged(SpoServerChanges changes) => Changes = changes;
    }

    [ConformanceFact]
    public void TheServerChangeEntryCarriesEachGeneratedKeyEvenForAKeyOnlyRow()
    {
        var sink = new GeneratedKeySink();
        var model = new SpoModelBuilder().AddModule<DkNoteModule>().UseServerChangeSink(sink).Build(NewProvider());
        using var space = Open(model);
        var first = space.CreateObject<DkTicket>();
        var second = space.CreateObject<DkTicket>();

        space.CommitChanges();

        Assert.Equal([(0, first.Id), (1, second.Id)],
            sink.Changes!.Entries.Select(e => (e.Position, (long)e.Key.ValueAt(0))));
        Assert.All(sink.Changes.Entries, e => Assert.Empty(e.Fields));
    }

    [ConformanceFact]
    public void AHierarchyWithOwnTablesWritesTheGeneratedKeyIntoEveryTable()
    {
        var model = Model<DkShopModule>();
        using var space = Open(model);
        var (party, person) = (space.CreateObject<DkParty>(), space.CreateObject<DkPerson>());
        (party.Name, person.Name, person.Title) = ("p", "q", "Dr");
        space.CommitChanges();

        Assert.True(party.Id > 0 && person.Id > 0 && party.Id != person.Id);
        Assert.Equal((long)person.Id, Convert.ToInt64(Db.Scalar("SELECT \"Id\" FROM \"DkPerson\""), CultureInfo.InvariantCulture));
        Assert.Same(person, space.GetObjectByKey<DkParty>(person.Id));
        using var check = Open(model);
        Assert.Equal("Dr", check.GetObjectByKey<DkPerson>(person.Id)!.Title);
    }

    [ConformanceFact]
    public void TheHooksSeeTheKeyOnlyBehindTheCommitAndPropertyChangedIsRaisedOnce()
    {
        using var space = Open(Model<DkNoteModule>());
        var note = Note(space, "a");
        var changed = new List<string>();
        note.PropertyChanged += (_, e) => changed.Add(e.PropertyName + " " + note.Id.ToString(CultureInfo.InvariantCulture));

        space.CommitChanges();

        var id = note.Id.ToString(CultureInfo.InvariantCulture);
        Assert.Equal(["saving 0", "server 0", "saved " + id], note.Seen);
        Assert.Equal(["Id " + id], changed.Where(static c => c.StartsWith("Id ", StringComparison.Ordinal)));
        Assert.False(space.IsModifiedObject(note));
        changed.Clear();
        space.CommitChanges();
        Assert.Empty(changed);
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFailedCommitLeavesEveryObjectPendingAndTheRetryInsertsEachOnce(bool async)
    {
        using var space = Open(Model<DkNoteModule>());
        var (first, second, third) = (Note(space, "a"), Note(space, "b"), Note(space, "a"));
        var changed = new List<string?>();
        first.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        await Assert.ThrowsAsync<SpoUniqueViolationException>(() => Commit(space, async));

        Assert.All(new[] { first, second, third }, n => Assert.Equal(0, n.Id));
        Assert.All(new[] { first, second, third }, n => Assert.True(space.IsNewObject(n)));
        Assert.DoesNotContain("Id", changed);
        Assert.Null(space.GetObjectByKey<DkNote>(0));
        Assert.Equal(0L, Count("DkNote"));

        third.Title = "c";
        await Commit(space, async);

        Assert.Equal(3L, Count("DkNote"));
        Assert.Equal(3, new[] { first.Id, second.Id, third.Id }.Distinct().Count());
        Assert.All(new[] { first, second, third }, n => Assert.Same(n, space.GetObjectByKey<DkNote>(n.Id)));
        Assert.Single(changed, "Id");
    }

    [ConformanceFact]
    public void TheKeyIsNeitherGivenNorSetAndZeroFindsNothing()
    {
        var model = Model<DkNoteModule>();
        using var space = Open(model);
        AssertCode("SPO1495", () => space.CreateObject<DkEntry>(7L));
        var entry = Entry(space, "a");
        AssertCode("SPO1495", () => entry.Id = 7);
        entry.Id = 0;
        Assert.Equal(0L, entry.Id);
        Assert.Null(space.GetObjectByKey<DkEntry>(0L));

        Assert.Same(entry, space.GetObject(entry));
        using var other = Open(model);
        AssertCode("SPO1090", () => other.GetObject(entry));

        // A pending object that is deleted or rolled back is gone, and nothing was written.
        space.Delete(entry);
        Entry(space, "b");
        space.Rollback();
        space.CommitChanges();
        Assert.Equal(0L, Count("DkEntry"));
    }

    [ConformanceFact]
    public void ANestedObjectSpaceCannotCarryAPendingKeyYet()
    {
        using var space = Open(Model<DkShopModule>());
        using var nested = space.CreateNestedObjectSpace();

        AssertCode("SPO1498", () => nested.CreateObject<DkOrder>());
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AGeneratedKeyAndALegacyDeleteMarkerWorkOnOneClass(bool async)
    {
        if (NewProvider().Name == "SQL Server")
        {
            var refusal = Assert.Throws<SpoModelException>(() => Model<DkMarkedModule>());
            Assert.Equal(SpoModelException.DeleteMarkerNotSupported, refusal.Code);
            return;
        }
        var model = Model<DkMarkedModule>();
        using var space = Open(model);
        var marked = space.CreateObject<DkMarked>();
        marked.Name = "a";
        await Commit(space, async);
        Assert.True(marked.Id > 0);
        Assert.Equal(1L, Convert.ToInt64(Db.Scalar("SELECT count(*) FROM \"DkMarked\" WHERE \"DeletedMark\" IS NULL"), CultureInfo.InvariantCulture));

        space.Delete(marked);
        await Commit(space, async);
        Assert.Equal(1L, Convert.ToInt64(Db.Scalar("SELECT count(*) FROM \"DkMarked\" WHERE \"DeletedMark\" > 0"), CultureInfo.InvariantCulture));

        using var read = Open(model);
        Assert.Empty(read.Query<DkMarked>().ToList());
        var back = Assert.Single(read.Query<DkMarked>().OnlyDeleted().ToList());
        Assert.Equal(marked.Id, back.Id);
        read.Restore(back);
        await Commit(read, async);
        Assert.Equal(1L, Convert.ToInt64(Db.Scalar("SELECT count(*) FROM \"DkMarked\" WHERE \"DeletedMark\" IS NULL"), CultureInfo.InvariantCulture));
    }

    private static SpoObjectSpaceException AssertCode(string code, Action action)
    {
        var error = Assert.Throws<SpoObjectSpaceException>(action);
        Assert.Equal(code, error.Code);
        return error;
    }
}
