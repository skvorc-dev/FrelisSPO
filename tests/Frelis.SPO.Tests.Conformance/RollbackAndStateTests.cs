using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>What the hooks of <see cref="RbItem"/> do and saw, per test.</summary>
public sealed class RbHooks
{
    /// <summary>A value <c>OnSaving</c> writes into <c>Note</c>, or null.</summary>
    public string? Stamp { get; set; }

    public Action<SpoSavingContext>? Saving { get; set; }

    public Action<RbItem>? Saved { get; set; }

    /// <summary>Every <c>OnChanging</c> and <c>OnChanged</c> call: a rollback must add none.</summary>
    public List<string> SetterHooks { get; } = [];
}

public static class RbScript
{
    private static readonly AsyncLocal<RbHooks?> Current = new();

    /// <summary>The script of the running test; a test reads it before its first commit, so it is created in the test's own flow.</summary>
    public static RbHooks Now => Current.Value ??= new RbHooks();
}

[SpoEntity("04ecf0f2-a22e-4897-934f-90a1f0373a6a")]
public partial class RbOwner : SPOLiteObject<string>
{
    [SpoField(1)] public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = "";
}

[SpoEntity("a7b53f3e-77b4-4f97-aad5-c4c654ae102a")]
public partial class RbItem : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2)] public int Rank { get => field; set => SetPropertyValue(nameof(Rank), ref field, value); }
    [SpoField(3)] public string? Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); }
    [SpoField(4), SpoAssociation("RbItem-Owner")] public partial RbOwner? Owner { get; set; }

    [SpoKeyOf(nameof(Owner))] public partial string? OwnerId { get; }

    /// <summary>Not persistent: asking for its original value is an argument error.</summary>
    public string Shown => Name + "/" + Rank;

    protected override void OnChanging(string propertyName, object? oldValue, object? newValue) => RbScript.Now.SetterHooks.Add("changing " + propertyName);

    protected override void OnChanged(string propertyName, object? oldValue, object? newValue) => RbScript.Now.SetterHooks.Add("changed " + propertyName);

    protected override void OnSaving(SpoSavingContext save)
    {
        if (RbScript.Now.Stamp is { } stamp)
            Note = stamp;
        RbScript.Now.Saving?.Invoke(save);
    }

    protected override void OnSaved() => RbScript.Now.Saved?.Invoke(this);
}

public sealed class RollbackModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [RbOwner.SpoMetadata, RbItem.SpoMetadata];
}

/// <summary>
/// <c>Rollback</c>, <c>ModifiedObjects</c>, <c>IsModified</c>, the state readers and <c>Delete</c> of several objects
/// (card P1.F5.4, D-80, D-106, D-30, D-123).
/// </summary>
public abstract class RollbackAndStateTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly List<string> _writes = [];

    private SpoModel Model() =>
        new SpoModelBuilder().AddModule<RollbackModule>().Build(CommitFaultProvider.Wrap(NewProvider(), onWrite: _writes.Add));

    private static RbHooks Script => RbScript.Now;

    private static Guid K(int n) => Guid.Parse($"0198a7c2-5b1e-7c3d-9a4f-00000000002{n}");

    // Two items ("a" rank 1 note "n", owned by "o1"; "b" rank 2) and two owners.
    private void Seed(SpoModel model)
    {
        _ = Script;
        using var space = Open(model);
        space.CreateObject<RbOwner>("o1").Label = "one";
        space.CreateObject<RbOwner>("o2").Label = "two";
        var a = space.CreateObject<RbItem>(K(1));
        a.Name = "a";
        a.Rank = 1;
        a.Note = "n";
        ReferenceKey.Set(a, "Owner", "o1");
        var b = space.CreateObject<RbItem>(K(2));
        b.Name = "b";
        b.Rank = 2;
        space.CommitChanges();
        _writes.Clear();
        Script.SetterHooks.Clear();
    }

    private long Version(Guid id) => Convert.ToInt64(
        Db.Scalar($"SELECT \"Version\" FROM \"RbItem\" WHERE \"Id\" = {Db.GuidLiteral(id)}"), System.Globalization.CultureInfo.InvariantCulture);

    private long Count() => Convert.ToInt64(Db.Scalar("SELECT count(*) FROM \"RbItem\""), System.Globalization.CultureInfo.InvariantCulture);

    // ---- Rollback ----

    [ConformanceFact]
    public void RollbackGivesAChangedObjectItsLoadedValuesBackThroughTheSystemPath()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var a = space.GetObjectByKey<RbItem>(K(1))!;
        a.Name = "changed";
        a.Name = "changed twice";
        a.Rank = 10;
        a.Note = null;
        var raised = new List<string?>();
        a.PropertyChanged += (_, e) => raised.Add(e.PropertyName + "=" + (e.PropertyName == nameof(RbItem.Name) ? a.Name : e.PropertyName == nameof(RbItem.Rank) ? a.Rank : a.Note));
        a.PropertyChanging += (_, e) => raised.Add("changing " + e.PropertyName);
        Script.SetterHooks.Clear();

        space.Rollback();

        Assert.Equal(("a", 1, "n"), (a.Name, a.Rank, a.Note));
        Assert.False(a.SpoHasChanges);
        Assert.False(space.IsModified);
        // PropertyChanged once per restored property, with the old value already back; no changing event and no setter hook.
        Assert.Equal(["Name=a", "Note=n", "Rank=1"], raised.Order(StringComparer.Ordinal));
        Assert.Empty(Script.SetterHooks);
        // Still tracked, and the next commit writes nothing.
        Assert.Same(a, space.GetObjectByKey<RbItem>(K(1)));
        space.CommitChanges();
        Assert.Empty(_writes);
        Assert.Equal(1L, Version(K(1)));
        // And it is a normal object again: a new change is tracked and saved.
        a.Rank = 5;
        Assert.Equal(1, space.GetOriginalValue(a, nameof(RbItem.Rank)));
        space.CommitChanges();
        Assert.Equal(2L, Version(K(1)));
    }

    [ConformanceFact]
    public void RollbackUntracksNewObjectsAndClearsDeleteMarks()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var created = space.CreateObject<RbItem>(K(3));
        created.Name = "new";
        var owner = space.CreateObject<RbOwner>("o3");
        var b = space.GetObjectByKey<RbItem>(K(2))!;
        space.Delete(b);
        Assert.True(space.IsModified);

        space.Rollback();

        // The new objects left the ObjectSpace: using one with it is "not tracked".
        Assert.Null(created.SpoOwner);
        Assert.Null(owner.SpoOwner);
        Assert.Equal("SPO1012", Assert.Throws<SpoObjectSpaceException>(() => space.Delete(created)).Code);
        Assert.Equal("SPO1012", Assert.Throws<SpoObjectSpaceException>(() => space.IsNewObject(owner)).Code);
        Assert.Equal("new", created.Name); // it keeps its values; it is just no object of this ObjectSpace any more
        // The delete mark is gone and the object is tracked as before.
        Assert.False(space.IsObjectToDelete(b));
        Assert.Same(b, space.GetObjectByKey<RbItem>(K(2)));
        Assert.False(space.IsModified);
        Assert.Empty(space.ModifiedObjects);

        space.CommitChanges();
        Assert.Empty(_writes);
        Assert.Equal(2, Count());
        // The keys are free again.
        space.CreateObject<RbItem>(K(3)).Name = "again";
        space.CreateObject<RbOwner>("o3");
        space.CommitChanges();
        Assert.Equal(3, Count());
    }

    [ConformanceFact]
    public void RollbackWithNothingPendingDoesNothingAndTwiceIsTheSame()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var a = space.GetObjectByKey<RbItem>(K(1))!;
        var raised = 0;
        a.PropertyChanged += (_, _) => raised++;

        space.Rollback();
        a.Rank = 3;
        space.Rollback();
        space.Rollback();

        Assert.Equal(1, a.Rank);
        Assert.Equal(2, raised); // the change and its rollback
    }

    [ConformanceFact]
    public void RollbackRestoresAReferenceLikeAnyOtherValue()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var a = space.GetObjectByKey<RbItem>(K(1))!;
        var other = space.GetObjectByKey<RbOwner>("o2")!;
        a.Owner = other;
        Assert.Equal("o2", a.OwnerId);

        space.Rollback();

        Assert.Equal("o1", a.OwnerId);
        Assert.False(a.SpoHasChanges);
        // The object that was assigned belonged to the key that is gone: the reference holds the old key again and is not loaded,
        // never the wrong object. Reading it loads the target of that key.
        Assert.False(RbItem.SpoMetadata.Associations.Single(r => r.Name == "Owner").GetIsLoaded(a));
        Assert.Equal("one", a.Owner!.Label);
    }

    [ConformanceFact]
    public void AFailedCommitUndoesNothingAndRollbackRestoresWhatTheUserAndTheHooksSet()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var a = space.GetObjectByKey<RbItem>(K(1))!;
        a.Rank = 10; // the user
        Script.Stamp = "set by the hook";
        Script.Saving = _ => throw new InvalidOperationException("the commit fails behind the hook's change");

        Assert.Throws<InvalidOperationException>(space.CommitChanges);

        // D-123: the failed commit keeps the user's value and the hook's value.
        Assert.Equal((10, "set by the hook"), (a.Rank, a.Note));
        Assert.True(a.SpoHasChanges);

        space.Rollback();

        Assert.Equal((1, "n"), (a.Rank, a.Note));
        Assert.False(space.IsModified);
        Script.Stamp = null;
        Script.Saving = null;
        space.CommitChanges();
        Assert.Empty(_writes);
    }

    [ConformanceFact]
    public void RollbackFromAHookIsRefused()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var a = space.GetObjectByKey<RbItem>(K(1))!;
        a.Rank = 10;
        Script.Saving = save => save.Space.Rollback();

        var refused = Assert.Throws<SpoObjectSpaceException>(space.CommitChanges);

        Assert.Equal("SPO1085", refused.Code);
        Assert.Contains("Rollback", refused.Message, StringComparison.Ordinal);
        Assert.Contains("OnSaving", refused.Message, StringComparison.Ordinal);
        Assert.Equal(10, a.Rank); // the call did nothing
        Assert.Empty(_writes);

        // Behind the commit it is refused too; the commit stands.
        Script.Saving = null;
        Script.Saved = _ => space.Rollback();
        var after = Assert.Throws<SpoAfterCommitException>(space.CommitChanges);
        Assert.Equal("SPO1085", Assert.IsType<SpoObjectSpaceException>(Assert.Single(after.InnerExceptions)).Code);
        Assert.Equal(2L, Version(K(1)));
    }

    // ---- ModifiedObjects and IsModified ----

    [ConformanceFact]
    public void ModifiedObjectsIsASnapshotOfNewChangedAndDeleteMarkedObjects()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        Assert.False(space.IsModified);
        Assert.Empty(space.ModifiedObjects);

        var a = space.GetObjectByKey<RbItem>(K(1))!;
        var b = space.GetObjectByKey<RbItem>(K(2))!;
        var untouched = space.GetObjectByKey<RbOwner>("o1")!;
        var first = space.CreateObject<RbItem>(K(3));
        var second = space.CreateObject<RbOwner>("o3");
        a.Rank = 7;
        space.Delete(b);

        var modified = space.ModifiedObjects;

        // New objects first, in the order they were created.
        Assert.Equal([first, second], modified.Take(2));
        Assert.Equal(new SPOLiteObject[] { a, b }.OrderBy(o => o.GetHashCode()), modified.Skip(2).OrderBy(o => o.GetHashCode()));
        Assert.DoesNotContain(untouched, modified);
        Assert.NotSame(modified, space.ModifiedObjects); // a new array on every call
        Assert.True(space.IsModified);

        // Deleting every element while walking the list works: the list does not change under the loop.
        foreach (var obj in modified)
            space.Delete(obj);
        Assert.Equal(4, modified.Count);
        // The new ones are gone; the stored ones are marked.
        Assert.Equal(new SPOLiteObject[] { a, b }.OrderBy(o => o.GetHashCode()), space.ModifiedObjects.OrderBy(o => o.GetHashCode()));
        Assert.True(space.IsObjectToDelete(a));
        space.CommitChanges();
        Assert.Empty(space.ModifiedObjects);
        Assert.False(space.IsModified);
        Assert.Equal(0, space.Query<RbItem>().Count());
    }

    [ConformanceFact]
    public void AValueSetBackToItsOriginalStaysListedBecauseItsChangeBitStays()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var a = space.GetObjectByKey<RbItem>(K(1))!;

        a.Rank = 9;
        a.Rank = 1; // back to the loaded value

        Assert.True(space.IsModified);
        Assert.True(space.IsModifiedObject(a));
        Assert.Same(a, Assert.Single(space.ModifiedObjects));
        Assert.Equal(1, space.GetOriginalValue(a, nameof(RbItem.Rank)));
        space.Rollback();
        Assert.False(space.IsModifiedObject(a));
    }

    // ---- the state readers ----

    [ConformanceFact]
    public void TheStateReadersTellNewLoadedChangedAndDeleteMarkedObjectsApart()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var loaded = space.GetObjectByKey<RbItem>(K(1))!;
        var changed = space.GetObjectByKey<RbItem>(K(2))!;
        changed.Rank = 20;
        var marked = space.GetObjectByKey<RbOwner>("o2")!;
        space.Delete(marked);
        var created = space.CreateObject<RbItem>(K(3));
        created.Name = "new";

        Assert.Equal((false, false, false), (space.IsNewObject(loaded), space.IsModifiedObject(loaded), space.IsObjectToDelete(loaded)));
        Assert.Equal((false, true, false), (space.IsNewObject(changed), space.IsModifiedObject(changed), space.IsObjectToDelete(changed)));
        Assert.Equal((false, true, true), (space.IsNewObject(marked), space.IsModifiedObject(marked), space.IsObjectToDelete(marked)));
        Assert.Equal((true, true, false), (space.IsNewObject(created), space.IsModifiedObject(created), space.IsObjectToDelete(created)));

        space.CommitChanges();

        Assert.Equal((false, false, false), (space.IsNewObject(created), space.IsModifiedObject(created), space.IsObjectToDelete(created)));
        Assert.Equal((false, false), (space.IsModifiedObject(changed), space.IsObjectToDelete(changed)));
        // A committed delete left the ObjectSpace.
        Assert.Equal("SPO1012", Assert.Throws<SpoObjectSpaceException>(() => space.IsObjectToDelete(marked)).Code);
    }

    [ConformanceFact]
    public void GetOriginalValueIsTheLoadedValueAlsoAfterTwoChanges()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var a = space.GetObjectByKey<RbItem>(K(1))!;
        var created = space.CreateObject<RbItem>(K(3));
        created.Name = "new";
        created.Name = "renamed";

        Assert.Equal("a", space.GetOriginalValue(a, nameof(RbItem.Name))); // unchanged: the current value
        a.Name = "x";
        a.Name = "y";
        a.Note = null;
        Assert.Equal("a", space.GetOriginalValue(a, nameof(RbItem.Name)));
        Assert.Equal("n", space.GetOriginalValue(a, nameof(RbItem.Note)));
        Assert.Equal(1, space.GetOriginalValue(a, nameof(RbItem.Rank)));
        Assert.Equal(K(1), space.GetOriginalValue(a, nameof(RbItem.Id)));
        // A new object has no older value: the current one.
        Assert.Equal("renamed", space.GetOriginalValue(created, nameof(RbItem.Name)));
        // Delete-marked: still its loaded values.
        space.Delete(a);
        Assert.Equal("a", space.GetOriginalValue(a, nameof(RbItem.Name)));

        // The commit makes the saved value the original.
        space.Rollback();
        a.Name = "saved";
        space.CommitChanges();
        Assert.Equal("saved", space.GetOriginalValue(a, nameof(RbItem.Name)));
    }

    [ConformanceFact]
    public void GetOriginalValueOfAReferenceIsTheOldTargetAndOfItsKeyPropertyTheOldKey()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var a = space.GetObjectByKey<RbItem>(K(1))!;
        var one = space.GetObjectByKey<RbOwner>("o1")!;
        var two = space.GetObjectByKey<RbOwner>("o2")!;
        space.Load(a, i => i.Owner);
        Assert.Same(one, space.GetOriginalValue(a, nameof(RbItem.Owner))); // unchanged: the current target
        Assert.Equal("o1", space.GetOriginalValue(a, nameof(RbItem.OwnerId)));

        a.Owner = two;
        a.Owner = null;
        Assert.True(space.IsModifiedObject(a));
        Assert.Same(one, space.GetOriginalValue(a, nameof(RbItem.Owner))); // the target at load, also after two changes
        Assert.Equal("o1", space.GetOriginalValue(a, nameof(RbItem.OwnerId)));

        // Rollback puts the old target object back, not only its key.
        space.Rollback();
        Assert.Same(one, a.Owner);
        Assert.Equal("o1", a.OwnerId);
        Assert.False(space.IsModifiedObject(a));
    }

    [ConformanceFact]
    public void GetOriginalValueOfAReferenceNeverLoadsATargetThatIsNotInMemory()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var a = space.GetObjectByKey<RbItem>(K(1))!;
        var b = space.GetObjectByKey<RbItem>(K(2))!;
        Assert.Null(space.GetOriginalValue(b, nameof(RbItem.Owner))); // an empty reference is loaded: null
        // "o1" is known only as a key: asking for the object is the not-loaded error of the property itself, asking for the key works.
        Assert.Throws<SpoNavigationNotLoadedException>(() => space.GetOriginalValue(a, nameof(RbItem.Owner)));
        Assert.Equal("o1", space.GetOriginalValue(a, nameof(RbItem.OwnerId)));

        a.Owner = space.GetObjectByKey<RbOwner>("o2")!;
        Assert.Throws<SpoNavigationNotLoadedException>(() => space.GetOriginalValue(a, nameof(RbItem.Owner)));
        Assert.Equal("o1", space.GetOriginalValue(a, nameof(RbItem.OwnerId)));

        // Once the old target is tracked, the old key finds it.
        var one = space.GetObjectByKey<RbOwner>("o1")!;
        Assert.Same(one, space.GetOriginalValue(a, nameof(RbItem.Owner)));
    }

    [ConformanceFact]
    public void TheReadersRefuseAnObjectThatIsNotTrackedAndANameThatIsNotAPersistentProperty()
    {
        var model = Model();
        Seed(model);
        using var other = Open(model);
        var foreign = other.GetObjectByKey<RbItem>(K(1))!;
        using var space = Open(model);
        var a = space.GetObjectByKey<RbItem>(K(1))!;
        var readOnly = space.Query<RbItem>().ReadOnly().First();
#pragma warning disable SPO0047 // on purpose: the test needs an object that belongs to no ObjectSpace
        var plain = new RbItem();
#pragma warning restore SPO0047

        foreach (var untracked in new[] { foreign, readOnly, plain })
        {
            Assert.Equal("SPO1012", Assert.Throws<SpoObjectSpaceException>(() => space.IsModifiedObject(untracked)).Code);
            Assert.Equal("SPO1012", Assert.Throws<SpoObjectSpaceException>(() => space.IsNewObject(untracked)).Code);
            Assert.Equal("SPO1012", Assert.Throws<SpoObjectSpaceException>(() => space.IsObjectToDelete(untracked)).Code);
            Assert.Equal("SPO1012", Assert.Throws<SpoObjectSpaceException>(() => space.GetOriginalValue(untracked, nameof(RbItem.Name))).Code);
        }

        var unknown = Assert.Throws<ArgumentException>(() => space.GetOriginalValue(a, "Missing"));
        Assert.Equal("propertyName", unknown.ParamName);
        Assert.Contains("'Missing'", unknown.Message, StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => space.GetOriginalValue(a, nameof(RbItem.Shown))); // not persistent
        Assert.Throws<ArgumentException>(() => space.GetOriginalValue(a, ""));
        Assert.Throws<ArgumentNullException>(() => space.GetOriginalValue(null!, "Name"));
        Assert.Throws<ArgumentNullException>(() => space.IsNewObject(null!));
    }

    // ---- Delete ----

    [ConformanceFact]
    public void DeleteOfSeveralObjectsMarksThemAllInOrderAndIsOneCall()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var a = space.GetObjectByKey<RbItem>(K(1))!;
        var b = space.GetObjectByKey<RbItem>(K(2))!;
        var created = space.CreateObject<RbItem>(K(3));
        var owner = space.GetObjectByKey<RbOwner>("o2")!;

        // A list of one entity type converts as it is; mixed types go as SPOLiteObject. An object listed twice is marked once.
        space.Delete(new List<RbItem> { a, created, a });
        space.Delete(new SPOLiteObject[] { b, owner });
        space.Delete(Array.Empty<SPOLiteObject>());

        Assert.True(space.IsObjectToDelete(a));
        Assert.True(space.IsObjectToDelete(b));
        Assert.True(space.IsObjectToDelete(owner));
        Assert.Null(created.SpoOwner); // a new object is untracked at once
        space.Delete(a); // marking a marked object does nothing
        space.CommitChanges();
        Assert.Equal(0, space.Query<RbItem>().Count());
        Assert.Null(space.GetObjectByKey<RbOwner>("o2"));
    }

    [ConformanceFact]
    public void DeleteOfSeveralObjectsMarksNothingWhenOneElementIsNullOrNotTracked()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var a = space.GetObjectByKey<RbItem>(K(1))!;
        var b = space.GetObjectByKey<RbItem>(K(2))!;
        var created = space.CreateObject<RbItem>(K(3));

        var withNull = Assert.Throws<ArgumentException>(() => space.Delete(new SPOLiteObject[] { a, created, null!, b }));
        Assert.Equal("objects", withNull.ParamName);
#pragma warning disable SPO0047 // on purpose: the test needs an object that belongs to no ObjectSpace
        Assert.Equal("SPO1012", Assert.Throws<SpoObjectSpaceException>(() => space.Delete(new SPOLiteObject[] { a, new RbItem(), b })).Code);
#pragma warning restore SPO0047
        Assert.Throws<ArgumentNullException>(() => space.Delete((IEnumerable<SPOLiteObject>)null!));

        Assert.False(space.IsObjectToDelete(a));
        Assert.False(space.IsObjectToDelete(b));
        Assert.True(space.IsNewObject(created));
        Assert.Same(created, Assert.Single(space.ModifiedObjects));
    }

    [ConformanceTheory]
    [InlineData("en", "The list contains a null element; nothing was changed.", "'Missing' is not a persistent property of")]
    [InlineData("de", "Die Liste enthält ein null-Element; nichts wurde geändert.", "'Missing' ist keine persistente Eigenschaft von")]
    [InlineData("es", "La lista contiene un elemento nulo; no se cambió nada.", "'Missing' no es una propiedad persistente de")]
    [InlineData("hr", "Popis sadrži null element; ništa nije promijenjeno.", "'Missing' nije perzistentno svojstvo klase")]
    public void TheArgumentMessagesAreLocalized(string culture, string nullInList, string notPersistent)
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var a = space.GetObjectByKey<RbItem>(K(1))!;
        var previous = System.Globalization.CultureInfo.CurrentUICulture;
        System.Globalization.CultureInfo.CurrentUICulture = new System.Globalization.CultureInfo(culture);
        try
        {
            Assert.StartsWith(nullInList, Assert.Throws<ArgumentException>(() => space.Delete(new SPOLiteObject[] { null! })).Message, StringComparison.Ordinal);
            Assert.Contains(notPersistent, Assert.Throws<ArgumentException>(() => space.GetOriginalValue(a, "Missing")).Message, StringComparison.Ordinal);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentUICulture = previous;
        }
    }
}
