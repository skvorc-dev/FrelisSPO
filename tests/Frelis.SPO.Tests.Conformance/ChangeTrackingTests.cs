using System.Globalization;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Resources;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

// Soft delete and versioning on (the defaults). Slots: Name 9, Rank 10, Data 11 (D-106).
[SpoEntity("6c1e2f3a-4b5d-4e6f-8a7b-9c0d1e2f3a01")]
public partial class CtItem : SPOBaseObject
{
    // D-125: only the entity's own code sets this; the tests use it where an application would have its own method.
    public Guid OwnId { get => Id; set => Id = value; }

    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2)] public int Rank { get => field; set => SetPropertyValue(nameof(Rank), ref field, value); }
    [SpoField(3)] public byte[]? Data { get => field; set => SetPropertyValue(nameof(Data), ref field, value); }
}

[SpoEntity("6c1e2f3a-4b5d-4e6f-8a7b-9c0d1e2f3a02")]
public partial class CtCode : SPOLiteObject<string>
{
    [SpoField(1)] public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = "";
}

public sealed class ChangeTrackingModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [CtItem.SpoMetadata, CtCode.SpoMetadata];
}

/// <summary>
/// The ObjectSpace on change bits (D-106, P1.F2.7): loading sets no bits, a commit writes the changed columns and clears bits and old values
/// only after it succeeded; failed, cancelled and conflicting commits keep them (D-30, D-81); a new object's <c>Id</c> re-keys the identity map
/// at the setter (D-110); an object belongs to one ObjectSpace (SPO1074).
/// </summary>
public abstract class ChangeTrackingTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private const int NameSlot = 12;
    private const int RankSlot = 13;

    private SpoModel Model() => new SpoModelBuilder().AddModule<ChangeTrackingModule>().Build(NewProvider());

    private Guid Seed(SpoModel model, string name = "seed", int rank = 1)
    {
        using var space = model.OpenObjectSpace(Db);
        var item = space.CreateObject<CtItem>();
        item.Name = name;
        item.Rank = rank;
        space.CommitChanges();
        return item.Id;
    }

    private long Version(Guid id) =>
        Convert.ToInt64(Db.Scalar($"SELECT \"Version\" FROM \"CtItem\" WHERE \"Id\" = {Db.GuidLiteral(id)}"), CultureInfo.InvariantCulture);

    private string? StoredName(Guid id) =>
        (string?)Db.Scalar($"SELECT \"Name\" FROM \"CtItem\" WHERE \"Id\" = {Db.GuidLiteral(id)}");

    // ---- loading ----

    [ConformanceFact]
    public void LoadingSetsNoChangeBitsAndKeepsNoOldValues()
    {
        var model = Model();
        var id = Seed(model, "loaded", 5);

        using var space = model.OpenObjectSpace(Db);
        var byKey = space.GetObjectByKey<CtItem>(id)!;
        Assert.False(byKey.SpoHasChanges);
        Assert.False(byKey.IsLoading);
        Assert.True(byKey.SpoIsCommitted);
        Assert.Same(space, byKey.SpoOwner);
        Assert.Null(byKey.SpoOldValue(NameSlot));

        using var other = model.OpenObjectSpace(Db);
        var queried = Assert.Single(other.Query<CtItem>().Where(i => i.Rank == 5).ToList());
        Assert.False(queried.SpoHasChanges);
        Assert.Same(other, queried.SpoOwner);
    }

    [ConformanceFact]
    public void AnUnchangedLoadedObjectWritesNothing()
    {
        var model = Model();
        var id = Seed(model);
        var version = Version(id);

        using (var space = model.OpenObjectSpace(Db))
        {
            var item = space.GetObjectByKey<CtItem>(id)!;
            item.Name = item.Name; // equal: no change
            space.CommitChanges();
        }

        Assert.Equal(version, Version(id));
    }

    // ---- what a commit writes and clears ----

    [ConformanceFact]
    public void ACommitClearsBitsAndOldValuesAndSystemWritesNeverDirtyTheObject()
    {
        var model = Model();
        using var space = model.OpenObjectSpace(Db);
        var item = space.CreateObject<CtItem>();
        item.Name = "new";
        space.CommitChanges();
        Assert.False(item.SpoHasChanges); // CreatedAt, ModifiedAt, Version and the key were stamped through the system path
        Assert.True(item.SpoIsCommitted);

        item.Rank = 7;
        Assert.True(item.SpoIsChanged(RankSlot));
        Assert.Equal(0, item.SpoOldValue(RankSlot));
        space.CommitChanges();

        Assert.False(item.SpoHasChanges);
        Assert.Null(item.SpoOldValue(RankSlot));
        Assert.Equal(2L, item.Version);
        var version = Version(item.Id);
        space.CommitChanges(); // nothing changed since: no statement, the version stays
        Assert.Equal(version, Version(item.Id));
    }

    [ConformanceFact]
    public void ASetBackValueKeepsTheColumnDirtyAndIsWritten()
    {
        var model = Model();
        var id = Seed(model, "original");
        var version = Version(id);

        using (var space = model.OpenObjectSpace(Db))
        {
            var item = space.GetObjectByKey<CtItem>(id)!;
            item.Name = "other";
            item.Name = "original";
            Assert.True(item.SpoIsChanged(NameSlot));
            Assert.Equal("original", item.SpoOldValue(NameSlot));
            space.CommitChanges();
        }

        Assert.Equal(version + 1, Version(id)); // an UPDATE ran
        Assert.Equal("original", StoredName(id));
    }

    [ConformanceFact]
    public void AByteArrayEditedInPlaceIsNotNoticedButANewArrayIs()
    {
        var model = Model();
        Guid id;
        using (var setup = model.OpenObjectSpace(Db))
        {
            var ctItem = setup.CreateObject<CtItem>();
            ctItem.Name = "bytes";
            ctItem.Data = [1, 2, 3];
            id = ctItem.Id;
            setup.CommitChanges();
        }

        using (var space = model.OpenObjectSpace(Db))
        {
            var item = space.GetObjectByKey<CtItem>(id)!;
            item.Data![0] = 9; // in place: the setter never runs
            Assert.False(item.SpoHasChanges);
            space.CommitChanges();
        }
        using (var check = model.OpenObjectSpace(Db))
            Assert.Equal([1, 2, 3], check.GetObjectByKey<CtItem>(id)!.Data);

        using (var space = model.OpenObjectSpace(Db))
        {
            var item = space.GetObjectByKey<CtItem>(id)!;
            item.Data = [9, 2, 3];
            space.CommitChanges();
        }
        using (var check = model.OpenObjectSpace(Db))
            Assert.Equal([9, 2, 3], check.GetObjectByKey<CtItem>(id)!.Data);
    }

    [ConformanceFact]
    public void TheObjectSavingEventGetsTheOldValueKeptAtTheFirstChange()
    {
        var fields = new List<SpoFieldChange>();
        var model = Model();
        var id = Seed(model, "before", 1);

        using var space = model.OpenObjectSpace(Db);
        space.ObjectSaving += (_, e) =>
        {
            foreach (var name in e.Context.ChangedProperties)
                fields.Add(new SpoFieldChange(name, e.Context.Original<string>(name), ((CtItem)e.Object).Name));
        };
        var item = space.GetObjectByKey<CtItem>(id)!;
        item.Name = "middle";
        item.Name = "after";
        space.CommitChanges();

        var field = Assert.Single(fields);
        Assert.Equal(new SpoFieldChange(nameof(CtItem.Name), "before", "after"), field);
    }

    // ---- failed, cancelled and conflicting commits keep everything ----

    [ConformanceFact]
    public void AVersionConflictKeepsValuesBitsAndOldValuesAndARetryAfterReloadSaves()
    {
        var model = Model();
        var id = Seed(model, "start");

        using var space = model.OpenObjectSpace(Db);
        var item = space.GetObjectByKey<CtItem>(id)!;
        item.Name = "mine";
        using (var other = model.OpenObjectSpace(Db))
        {
            other.GetObjectByKey<CtItem>(id)!.Rank = 99;
            other.CommitChanges();
        }

        Assert.Throws<SpoConcurrencyException>(() => space.CommitChanges());

        Assert.Equal("mine", item.Name);
        Assert.True(item.SpoIsChanged(NameSlot));
        Assert.Equal("start", item.SpoOldValue(NameSlot));
        Assert.Equal(1L, item.Version);
        Assert.Equal("start", StoredName(id));
        // A second try still conflicts: nothing moved the baseline.
        Assert.Throws<SpoConcurrencyException>(() => space.CommitChanges());
        Assert.True(item.SpoIsChanged(NameSlot));
    }

    [ConformanceFact]
    public void AFailedCommitKeepsValuesBitsAndOldValuesAndSavesAfterTheFix()
    {
        var model = Model();
        var id = Seed(model, "start");
        var taken = Seed(model, "other");

        using var space = model.OpenObjectSpace(Db);
        var item = space.GetObjectByKey<CtItem>(id)!;
        item.Name = "changed";
        var clash = space.CreateObject<CtItem>(taken);
        clash.Name = "clash"; // the insert hits the live row's key

        Assert.ThrowsAny<SpoConstraintViolationException>(() => space.CommitChanges());

        Assert.Equal("changed", item.Name);
        Assert.True(item.SpoIsChanged(NameSlot));
        Assert.Equal("start", item.SpoOldValue(NameSlot));
        Assert.Equal("start", StoredName(id));
        Assert.False(clash.SpoIsCommitted);

        // The new object is still new, so its Id can change after the failed insert (D-30, D-110).
        clash.OwnId = Guid.CreateVersion7();
        space.CommitChanges();
        Assert.False(item.SpoHasChanges);
        Assert.Equal("changed", StoredName(id));
        Assert.Equal("clash", StoredName(clash.Id));
    }

    [ConformanceFact]
    public async Task ACancelledCommitKeepsValuesBitsAndOldValuesAndARetrySaves()
    {
        using var cancel = new CancellationTokenSource();
        var model = Model();
        var id = Seed(model, "start");

        using var space = model.OpenObjectSpace(Db);
        space.ObjectSaving += (_, _) => cancel.Cancel(); // cancelled inside the commit
        var item = space.GetObjectByKey<CtItem>(id)!;
        item.Name = "changed";

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => space.CommitChangesAsync(cancel.Token));

        Assert.Equal("changed", item.Name);
        Assert.True(item.SpoIsChanged(NameSlot));
        Assert.Equal("start", item.SpoOldValue(NameSlot));
        Assert.Equal("start", StoredName(id));

        await space.CommitChangesAsync(CancellationToken.None);
        Assert.Equal("changed", StoredName(id));
        Assert.False(item.SpoHasChanges);
    }

    // ---- Id: re-key at the setter, errors after link, load and commit ----

    [ConformanceFact]
    public void SettingTheIdOfANewObjectReKeysTheMapAtOnceAndFreesTheOldKey()
    {
        var model = Model();
        using var space = model.OpenObjectSpace(Db);
        var code = space.CreateObject<CtCode>("draft");
        code.Label = "first";

        code.Id = "A";

        Assert.Same(code, space.GetObjectByKey<CtCode>("A"));
        Assert.Null(space.GetObjectByKey<CtCode>("draft")); // not tracked any more, and no row has it
        var reuse = space.CreateObject<CtCode>("draft");
        reuse.Label = "second"; // the old key is free at once
        space.CommitChanges();

        using var check = model.OpenObjectSpace(Db);
        Assert.Equal("first", check.GetObjectByKey<CtCode>("A")!.Label);
        Assert.Equal("second", check.GetObjectByKey<CtCode>("draft")!.Label);
        Assert.False(reuse.SpoHasChanges);
    }

    [ConformanceFact]
    public void ReKeyingOntoATrackedKeyIsRefusedAtTheSetterAndStoresNothing()
    {
        var model = Model();
        using var space = model.OpenObjectSpace(Db);
        var first = space.CreateObject<CtCode>("A");
        var second = space.CreateObject<CtCode>("B");

        var ex = Assert.Throws<ArgumentException>(() => second.Id = "A");

        Assert.StartsWith(CoreMessages.ObjectSpaceKeyAlreadyTracked(CtCode.SpoMetadata.ClrName), ex.Message, StringComparison.Ordinal);
        Assert.Equal("value", ex.ParamName);
        Assert.Equal("B", second.Id);
        Assert.Same(first, space.GetObjectByKey<CtCode>("A"));
        Assert.Same(second, space.GetObjectByKey<CtCode>("B"));
    }

    [ConformanceFact]
    public void TheIdCannotBeSetAfterLoadCommitOrLink()
    {
        var model = Model();
        Seed(model);
        using var space = model.OpenObjectSpace(Db);

        var loaded = space.Query<CtItem>().First();
        Assert.Equal("SPO1072", Assert.Throws<SpoObjectStateException>(() => loaded.OwnId = Guid.CreateVersion7()).Code);

        var committed = space.CreateObject<CtCode>("c");
        space.CommitChanges();
        Assert.Equal("SPO1072", Assert.Throws<SpoObjectStateException>(() => committed.Id = "d").Code);

        var linked = space.CreateObject<CtCode>("l");
        linked.SpoMarkLinkedCore(null); // what a generated reference setter does
        Assert.Equal("SPO1073", Assert.Throws<SpoObjectStateException>(() => linked.Id = "m").Code);
        Assert.Equal("l", linked.Id);
    }

    // ---- one ObjectSpace per object ----

    [ConformanceFact]
    public void AnObjectBelongsToTheObjectSpaceThatLoadedOrCreatedItAndToNoOther()
    {
        var model = Model();
        var id = Seed(model);
        using var first = model.OpenObjectSpace(Db);
        using var second = model.OpenObjectSpace(Db);
        var loaded = first.GetObjectByKey<CtItem>(id)!;
        var added = first.CreateObject<CtCode>("x");

        Assert.Same(first, loaded.SpoOwner);
        Assert.Same(first, added.SpoOwner);
        Assert.Equal("SPO1012", Assert.Throws<SpoObjectSpaceException>(() => second.Delete(loaded)).Code);
        Assert.Equal("SPO1012", Assert.Throws<SpoObjectSpaceException>(() => second.Delete(added)).Code);
        second.CommitChanges();
        Assert.Null(second.GetObjectByKey<CtCode>("x")); // the second ObjectSpace tracks neither
    }

    [ConformanceFact]
    public void ANewObjectDeletedBeforeTheCommitLeavesItsObjectSpace()
    {
        var model = Model();
        using var first = model.OpenObjectSpace(Db);
        var code = first.CreateObject<CtCode>("x");
        first.Delete(code);
        Assert.Null(code.SpoOwner);

        // Its key is free: another ObjectSpace creates and saves an object with it.
        using var second = model.OpenObjectSpace(Db);
        second.CreateObject<CtCode>("x");
        second.CommitChanges();
        Assert.NotNull(second.GetObjectByKey<CtCode>("x"));
    }

    [ConformanceFact]
    public void AFailedQueryWhenAlreadyTrackingRollsBackOnlyNewRows()
    {
        var model = Model();
        var id1 = Seed(model, "one", 1);
        _ = Seed(model, "two", 2);
        var id3 = Seed(model, "three", 3);

        using var space = model.OpenObjectSpace(Db);
        var tracked = space.GetObjectByKey<CtItem>(id1)!;
        tracked.Name = "edited";

        if (Db.StoresTimeAsText)
        {
            Db.Execute($"UPDATE \"CtItem\" SET \"CreatedAt\" = {long.MaxValue} WHERE \"Id\" = {Db.GuidLiteral(id3)}");
        }
        else
        {
            Db.Execute("ALTER TABLE \"CtItem\" ALTER COLUMN \"Name\" DROP NOT NULL");
            Db.Execute($"UPDATE \"CtItem\" SET \"Name\" = NULL WHERE \"Id\" = {Db.GuidLiteral(id3)}");
        }

        Assert.ThrowsAny<Exception>(() => space.Query<CtItem>().OrderBy(i => i.Rank).ToList());

        // id1 was already tracked before the query and keeps its state; id2 was materialized during the failed query and was rolled back.
        Assert.Same(tracked, space.GetObjectByKey<CtItem>(id1));
        Assert.Equal("edited", tracked.Name);
        Db.Execute($"DELETE FROM \"CtItem\" WHERE \"Id\" = {Db.GuidLiteral(id3)}");
        var remaining = space.Query<CtItem>().OrderBy(i => i.Rank).ToList();
        Assert.Equal(2, remaining.Count);
        Assert.Same(tracked, remaining[0]);
    }
}
