using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>What the load hooks of the entities below saw and what <c>OnLoaded</c> should try, per test.</summary>
public static class RoScript
{
    private static readonly AsyncLocal<List<string>?> Seen = new();
    private static readonly AsyncLocal<bool> Assign = new();

    public static List<string> Lines => Seen.Value ??= [];

    /// <summary>Whether <c>OnLoaded</c> of <see cref="RoCustomer"/> assigns a property.</summary>
    public static bool AssignInOnLoaded
    {
        get => Assign.Value;
        set => Assign.Value = value;
    }
}

[SpoEntity("ce87e40f-5864-4bf3-a515-ae91a47b7521")]
public partial class RoCustomer : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2)] public int Level { get => field; set => SetPropertyValue(nameof(Level), ref field, value); }

    [SpoAssociation("RoOrder-Customer")] public partial SpoCollection<RoOrder> Orders { get; }

    protected override void OnLoading()
    {
        RoScript.Lines.Add($"OnLoading:{IsLoading}");
        Level = -1; // while loading a setter only stores; the row overwrites it
    }

    protected override void OnLoaded()
    {
        RoScript.Lines.Add($"OnLoaded:{Name}");
        if (RoScript.AssignInOnLoaded)
            Level = 99;
    }
}

[SpoEntity("f867beed-3efb-4fc4-8a7a-af2a30723b79")]
public partial class RoOrder : SPOBaseObject
{
    [SpoField(1)] public string Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); } = "";
    [SpoField(2), SpoAssociation("RoOrder-Customer")] public partial RoCustomer? Customer { get; set; }

    [SpoKeyOf(nameof(Customer))] public partial Guid? CustomerId { get; }
}

[SpoEntity("0c9eddcf-29cd-4a97-ae89-c7d03b82443a")]
public partial class RoTag : SPOLiteObject<string>
{
    [SpoField(1)] public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = "";
}

public sealed class ReadOnlyModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [RoCustomer.SpoMetadata, RoOrder.SpoMetadata, RoTag.SpoMetadata];
}

// The same entities on the boxed row path (no generated row code).
public sealed class BoxedReadOnlyModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => new ReadOnlyModule().Entities.Select(m =>
        new EntityMetadata(m.Id, m.ClrName, m.Properties, m.CreateInstance, m.TableName, m.BaseObject, m.TablePrefix)
        {
            Associations = m.Associations,
            Hooks = m.Hooks,
            HookSides = m.HookSides,
        });
}

/// <summary>
/// Read-only queries, <c>GetObject</c> and a read-only object as a reference target (card P1.F5.1d, D-118 (8)).
/// </summary>
public abstract class ReadOnlyQueryTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly List<string> _writes = [];
    private readonly List<SpoQuery> _queries = [];

    private SpoModel Model(bool boxed = false) => boxed
        ? new SpoModelBuilder().AddModule<BoxedReadOnlyModule>().Build(NewProvider())
        : new SpoModelBuilder().AddModule<ReadOnlyModule>().Build(NewProvider());

    private static Guid K(int n) => Guid.Parse($"0198a7c2-5b1e-7c3d-9a4f-00000000001{n}");

    // Ann (level 1) with orders A-1 and A-2, Bob (level 2) without orders, one order without a customer, one tag.
    private void Seed(SpoModel model)
    {
        using var space = Open(model);
        var ann = space.CreateObject<RoCustomer>(K(1));
        ann.Name = "Ann";
        ann.Level = 1;
        var bob = space.CreateObject<RoCustomer>(K(2));
        bob.Name = "Bob";
        bob.Level = 2;
        var first = space.CreateObject<RoOrder>(K(3));
        first.Number = "A-1";
        first.Customer = ann;
        var second = space.CreateObject<RoOrder>(K(4));
        second.Number = "A-2";
        second.Customer = ann;
        space.CreateObject<RoOrder>(K(5)).Number = "X-1";
        space.CreateObject<RoTag>("t").Label = "tag";
        space.CommitChanges();
        RoScript.Lines.Clear();
    }

    private long Version(string table, Guid id) => Convert.ToInt64(
        Db.Scalar($"SELECT \"Version\" FROM \"{table}\" WHERE \"Id\" = {Db.GuidLiteral(id)}"), System.Globalization.CultureInfo.InvariantCulture);

    // ---- the query ----

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void AReadOnlyQueryResultIsNotTrackedAndNotInTheIdentityMap(bool boxed)
    {
        var model = Model(boxed);
        Seed(model);
        using var space = Open(model);

        var readOnly = space.Query<RoCustomer>().ReadOnly().OrderBy(c => c.Name).ToList();

        Assert.Equal(["Ann", "Bob"], readOnly.Select(c => c.Name));
        Assert.All(readOnly, c => Assert.Null(c.SpoOwner));
        Assert.All(readOnly, c => Assert.True(c.SpoIsReadOnly));
        // The identity map does not hold them: a tracked read makes its own instances, and another read-only query makes new ones.
        var tracked = space.GetObjectByKey<RoCustomer>(K(1))!;
        Assert.NotSame(readOnly[0], tracked);
        Assert.Same(space, tracked.SpoOwner);
        var again = space.Query<RoCustomer>().ReadOnly().OrderBy(c => c.Name).ToList();
        Assert.NotSame(readOnly[0], again[0]);
        Assert.Equal(readOnly[0].Id, again[0].Id);
        // Where the marker stands in the query makes no difference, and the terminals take it too.
        Assert.True(space.Query<RoCustomer>().Where(c => c.Level == 2).ReadOnly().Single().SpoIsReadOnly);
        Assert.True(space.Query<RoCustomer>().ReadOnly().First(c => c.Level == 1).SpoIsReadOnly);
        Assert.Null(space.Query<RoCustomer>().ReadOnly().FirstOrDefault(c => c.Level == 9));
        Assert.Equal(2, space.Query<RoCustomer>().ReadOnly().Count());
    }

    [ConformanceFact]
    public async Task TheAsyncTerminalsReturnReadOnlyObjectsToo()
    {
        var model = Model();
        Seed(model);
        await using var space = Open(model);

        var list = await space.Query<RoCustomer>().ReadOnly().ToListAsync();
        var one = await space.Query<RoCustomer>().ReadOnly().FirstAsync(c => c.Name == "Bob");

        Assert.Equal(2, list.Count);
        Assert.All(list, c => Assert.True(c.SpoIsReadOnly));
        Assert.True(one.SpoIsReadOnly);
        Assert.Null(one.SpoOwner);
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ASetterThrowsAndLeavesTheValueAndACommitWritesNothing(bool boxed)
    {
        var model = Model(boxed);
        Seed(model);
        using var space = Open(model);
        var ann = space.Query<RoCustomer>().ReadOnly().Single(c => c.Name == "Ann");
        var tag = space.Query<RoTag>().ReadOnly().Single();

        var error = Assert.Throws<SpoObjectStateException>(() => ann.Name = "Changed");
        Assert.Equal("SPO1089", error.Code);
        Assert.Equal(SpoObjectStateException.ReadOnly, error.Code);
        Assert.Equal("SPO1089", Assert.Throws<SpoObjectStateException>(() => ann.Level = 5).Code);
        Assert.Equal("SPO1089", Assert.Throws<SpoObjectStateException>(() => tag.Label = "other").Code);
        Assert.Equal("SPO1089", Assert.Throws<SpoObjectStateException>(() => tag.Id = "u").Code);

        Assert.Equal(("Ann", 1, "tag", "t"), (ann.Name, ann.Level, tag.Label, tag.Id));
        Assert.False(ann.SpoHasChanges);
        space.CommitChanges();
        Assert.Equal(1L, Version("RoCustomer", K(1)));
        Assert.Equal("Ann", Db.Scalar($"SELECT \"Name\" FROM \"RoCustomer\" WHERE \"Id\" = {Db.GuidLiteral(K(1))}"));
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheLoadHooksRunAndAnAssignmentInOnLoadedIsTheSameError(bool boxed)
    {
        var model = Model(boxed);
        Seed(model);
        using var space = Open(model);

        var bob = space.Query<RoCustomer>().ReadOnly().Single(c => c.Name == "Bob");

        Assert.Equal(["OnLoading:True", "OnLoaded:Bob"], RoScript.Lines);
        Assert.Equal(2, bob.Level); // what OnLoading stored was overwritten by the row

        RoScript.AssignInOnLoaded = true;
        var error = Assert.Throws<SpoObjectStateException>(() => space.Query<RoCustomer>().ReadOnly().Where(c => c.Name == "Bob").ToList());
        Assert.Equal("SPO1089", error.Code);
        // The same hook on a tracked object is a normal tracked change.
        var tracked = space.GetObjectByKey<RoCustomer>(K(2))!;
        Assert.Equal(99, tracked.Level);
        Assert.True(tracked.SpoHasChanges);
    }

    [ConformanceFact]
    public void AReadOnlyQueryReadsTheDatabaseOnlyAndNothingPendingShowsInIt()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var tracked = space.GetObjectByKey<RoCustomer>(K(1))!;
        tracked.Name = "Changed in memory";
        space.Delete(space.GetObjectByKey<RoCustomer>(K(2))!);

        var readOnly = space.Query<RoCustomer>().ReadOnly().OrderBy(c => c.Level).ToList();

        // The stored values, and the row whose delete is only pending here.
        Assert.Equal(["Ann", "Bob"], readOnly.Select(c => c.Name));
        Assert.Equal("Bob", space.Query<RoCustomer>().ReadOnly().First(c => c.Level == 2).Name);
        // The tracked query still hides the pending delete and returns the tracked instance.
        Assert.Same(tracked, Assert.Single(space.Query<RoCustomer>().ToList()));
    }

    [ConformanceFact]
    public void AProjectionIsUnchangedByReadOnly()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);

        Assert.Equal(["Ann", "Bob"], space.Query<RoCustomer>().ReadOnly().OrderBy(c => c.Name).Select(c => c.Name).ToList());
        Assert.Equal(3, space.Query<RoCustomer>().ReadOnly().Sum(c => c.Level));
    }

    [ConformanceFact]
    public void AReadOnlyObjectOutlivesItsObjectSpaceAndASoftDeletedRowComesWithIncludeDeleted()
    {
        var model = Model();
        Seed(model);
        RoCustomer ann;
        using (var space = Open(model))
        {
            ann = space.Query<RoCustomer>().ReadOnly().Single(c => c.Name == "Ann");
            space.Delete(space.GetObjectByKey<RoCustomer>(K(2))!);
            space.CommitChanges();
            Assert.Equal("Ann", Assert.Single(space.Query<RoCustomer>().ReadOnly().ToList()).Name);
            var deleted = space.Query<RoCustomer>().ReadOnly().IncludeDeleted().Single(c => c.Name == "Bob");
            Assert.True(deleted.IsDeleted);
        }

        // The ObjectSpace is disposed; the object is still readable and still refuses writes.
        Assert.Equal(("Ann", 1), (ann.Name, ann.Level));
        Assert.Equal("SPO1089", Assert.Throws<SpoObjectStateException>(() => ann.Level = 2).Code);
    }

    // ---- Include and Load ----

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void IncludeOnAReadOnlyQueryGivesReadOnlyRelatedObjects(bool boxed)
    {
        var model = Model(boxed);
        Seed(model);
        using var space = Open(model);

        var orders = space.Query<RoOrder>().ReadOnly().Include(o => o.Customer).OrderBy(o => o.Number).ToList();
        var customers = space.Query<RoCustomer>().ReadOnly().Include(c => c.Orders).OrderBy(c => c.Name).ToList();

        Assert.Equal(["A-1", "A-2", "X-1"], orders.Select(o => o.Number));
        var ann = orders[0].Customer!;
        Assert.True(ann.SpoIsReadOnly);
        Assert.Null(ann.SpoOwner);
        Assert.Same(ann, orders[1].Customer); // one instance per row within one query
        Assert.Null(orders[2].Customer);
        Assert.Equal("SPO1089", Assert.Throws<SpoObjectStateException>(() => ann.Name = "x").Code);

        Assert.Equal(["A-1", "A-2"], customers[0].Orders.Select(o => o.Number));
        Assert.All(customers[0].Orders, o => Assert.True(o.SpoIsReadOnly));
        Assert.Empty(customers[1].Orders);
        Assert.NotSame(ann, customers[0]); // another query, other instances

        // Nothing of all this is tracked.
        space.CommitChanges();
        Assert.Same(space, space.GetObjectByKey<RoOrder>(K(3))!.SpoOwner);
        Assert.NotSame(orders[0], space.GetObjectByKey<RoOrder>(K(3)));
    }

    [ConformanceFact]
    public void LoadDeleteAndTheLinkSetterRefuseAReadOnlyObject()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var order = space.Query<RoOrder>().ReadOnly().Single(o => o.Number == "A-1");
        var customer = space.Query<RoCustomer>().ReadOnly().Single(c => c.Name == "Bob");
        var trackedCustomer = space.GetObjectByKey<RoCustomer>(K(2))!;

        Assert.Equal("SPO1035", Assert.Throws<SpoObjectSpaceException>(() => space.Load(order, o => o.Customer)).Code);
        Assert.Equal("SPO1035", Assert.Throws<SpoObjectSpaceException>(() => space.Load(customer, c => c.Orders)).Code);
        Assert.Equal("SPO1012", Assert.Throws<SpoObjectSpaceException>(() => space.Delete(order)).Code);
        // Assigning a reference on a read-only object is a write: refused before the target is touched.
        Assert.Equal("SPO1089", Assert.Throws<SpoObjectStateException>(() => order.Customer = trackedCustomer).Code);
        Assert.Equal(K(1), order.CustomerId);
        Assert.False(trackedCustomer.SpoIsLinked);
        space.CommitChanges();
    }

    // ---- GetObject ----

    [ConformanceFact]
    public void GetObjectReturnsATrackedObjectAsItIs()
    {
        var model = Logged();
        Seed(model);
        using var space = Open(model);
        var loaded = space.GetObjectByKey<RoCustomer>(K(1))!;
        var created = space.CreateObject<RoCustomer>();
        _queries.Clear();

        Assert.Same(loaded, space.GetObject(loaded));
        Assert.Same(created, space.GetObject(created));
        Assert.Empty(_queries);
        Assert.Throws<ArgumentNullException>(() => space.GetObject<RoCustomer>(null!));
    }

    [ConformanceFact]
    public async Task GetObjectReturnsTheTrackedInstanceForAReadOnlyObjectAndForAnObjectOfAnotherSpace()
    {
        var model = Model();
        Seed(model);
        using var other = Open(model);
        var foreign = other.GetObjectByKey<RoCustomer>(K(2))!;
        await using var space = Open(model);
        var readOnly = space.Query<RoCustomer>().ReadOnly().Single(c => c.Name == "Ann");

        var ann = space.GetObject(readOnly);
        var bob = await space.GetObjectAsync(foreign);

        Assert.NotSame(readOnly, ann);
        Assert.Same(space, ann.SpoOwner);
        Assert.False(ann.SpoIsReadOnly);
        Assert.Equal(readOnly.Id, ann.Id);
        Assert.NotSame(foreign, bob);
        Assert.Same(space, bob.SpoOwner);
        Assert.Same(other, foreign.SpoOwner); // the object passed in is not changed
        // The identity map from here on: the same instances, by either route.
        Assert.Same(ann, space.GetObject(readOnly));
        Assert.Same(ann, await space.GetObjectAsync(readOnly));
        Assert.Same(ann, space.GetObjectByKey<RoCustomer>(K(1)));
        Assert.Same(bob, space.GetObject(foreign));

        // What it returns can be changed and saved.
        ann.Level = 7;
        await space.CommitChangesAsync();
        Assert.Equal(2L, Version("RoCustomer", K(1)));
        Assert.Equal(1, readOnly.Level); // the read-only object keeps what it read
    }

    [ConformanceFact]
    public void GetObjectReturnsTheIdentityMapInstanceWhenTheRowIsAlreadyTracked()
    {
        var model = Logged();
        Seed(model);
        using var space = Open(model);
        var readOnly = space.Query<RoCustomer>().ReadOnly().Single(c => c.Name == "Ann");
        var tracked = space.GetObjectByKey<RoCustomer>(K(1))!;
        tracked.Name = "In memory";
        _queries.Clear();

        var found = space.GetObject(readOnly);

        Assert.Same(tracked, found);
        Assert.Equal("In memory", found.Name);
        Assert.Empty(_queries);
    }

    [ConformanceFact]
    public async Task GetObjectOfADeletedRowIsRowMissing()
    {
        var model = Model();
        Seed(model);
        await using var space = Open(model);
        var customer = space.Query<RoCustomer>().ReadOnly().Single(c => c.Name == "Bob");
        var tag = space.Query<RoTag>().ReadOnly().Single();
        using (var delete = Open(model))
        {
            delete.Delete(delete.GetObjectByKey<RoCustomer>(K(2))!); // soft delete
            delete.Delete(delete.GetObjectByKey<RoTag>("t")!); // real delete
            delete.CommitChanges();
        }

        var soft = Assert.Throws<SpoObjectSpaceException>(() => space.GetObject(customer));
        var hard = await Assert.ThrowsAsync<SpoObjectSpaceException>(() => space.GetObjectAsync(tag));

        Assert.Equal(("SPO1021", (SpoKeyValue)K(2)), (soft.Code, soft.Key));
        Assert.Equal(("SPO1021", (SpoKeyValue)"t"), (hard.Code, hard.Key));
        Assert.Contains(nameof(RoCustomer), soft.Message, StringComparison.Ordinal);
    }

    [ConformanceFact]
    public async Task GetObjectOfANeverSavedObjectIsATypedError()
    {
        var model = Model();
        Seed(model);
        using var other = Open(model);
        var newThere = other.CreateObject<RoCustomer>();
        var newTag = other.CreateObject<RoTag>("fresh");
        await using var space = Open(model);

        var foreign = Assert.Throws<SpoObjectSpaceException>(() => space.GetObject(newThere));
        var foreignAsync = await Assert.ThrowsAsync<SpoObjectSpaceException>(() => space.GetObjectAsync(newTag));
#pragma warning disable SPO0047 // on purpose: the test needs an object that belongs to no ObjectSpace
        var plain = Assert.Throws<SpoObjectSpaceException>(() => space.GetObject(new RoCustomer { Name = "made with new" }));
#pragma warning restore SPO0047

        Assert.Equal("SPO1090", foreign.Code);
        Assert.Equal(SpoObjectSpaceException.NotSaved, foreignAsync.Code);
        Assert.Equal("SPO1090", plain.Code);
        Assert.Contains(nameof(RoCustomer), foreign.Message, StringComparison.Ordinal);
        Assert.Same(other, newThere.SpoOwner);
        // Also when this ObjectSpace tracks another object with the same key: a never-saved object stands for no row.
        var same = space.CreateObject<RoTag>("fresh");
        Assert.Equal("SPO1090", Assert.Throws<SpoObjectSpaceException>(() => space.GetObject(newTag)).Code);
        Assert.Same(same, space.GetObject(same));
        // Once it is committed there, it is a row like any other.
        other.CommitChanges();
        Assert.Same(same, space.GetObject(newTag));
    }

    [ConformanceTheory]
    [InlineData("en", "was never saved, so there is no row to get it from")]
    [InlineData("de", "wurde nie gespeichert")]
    [InlineData("es", "nunca se guardó")]
    [InlineData("hr", "nikad nije spremljen")]
    public void TheNeverSavedMessageIsLocalized(string culture, string expected)
    {
        using var space = Open(Model());
        var previous = System.Globalization.CultureInfo.CurrentUICulture;
        System.Globalization.CultureInfo.CurrentUICulture = new System.Globalization.CultureInfo(culture);
        try
        {
#pragma warning disable SPO0047 // on purpose: the test needs an object that belongs to no ObjectSpace
            var message = Assert.Throws<SpoObjectSpaceException>(() => space.GetObject(new RoCustomer())).Message;
#pragma warning restore SPO0047
            Assert.Contains(expected, message, StringComparison.Ordinal);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentUICulture = previous;
        }
    }

    // ---- a read-only object as a reference target ----

    // The same model behind a provider that logs every query and every write statement.
    private SpoModel Logged() =>
        new SpoModelBuilder().AddModule<ReadOnlyModule>().Build(CommitFaultProvider.Wrap(NewProvider(), onQuery: _queries.Add, onWrite: _writes.Add));

    [ConformanceFact]
    public void AReadOnlyTargetOfANewAndOfALoadedObjectSavesTheKeyColumnOnly()
    {
        var model = Logged();
        Seed(model);
        using var space = Open(model);
        var bob = space.Query<RoCustomer>().ReadOnly().Single(c => c.Name == "Bob");
        var loaded = space.GetObjectByKey<RoOrder>(K(5))!;
        var created = space.CreateObject<RoOrder>(K(6));
        created.Number = "N-1";
        _writes.Clear();

        loaded.Customer = bob;
        created.Customer = bob;

        // Reading the reference back gives the same read-only instance; it is not attached and not changed.
        Assert.Same(bob, loaded.Customer);
        Assert.Same(bob, created.Customer);
        Assert.Equal(bob.Id, loaded.CustomerId);
        Assert.Null(bob.SpoOwner);
        Assert.False(bob.SpoIsLinked);
        space.CommitChanges();

        // One insert and one update, both on the order table; the update sets the key column, not the order's other fields;
        // nothing was written to the customer table.
        Assert.Equal(2, _writes.Count);
        Assert.Equal("insert RoOrder", _writes[0]);
        Assert.StartsWith("update RoOrder: ", _writes[1], StringComparison.Ordinal);
        var set = _writes[1]["update RoOrder: ".Length..].Split(',');
        Assert.Contains("Customer", set);
        Assert.DoesNotContain("Number", set);
        Assert.Equal(1L, Version("RoCustomer", K(2)));
        using var read = Open(model);
        Assert.Equal(K(2), read.GetObjectByKey<RoOrder>(K(5))!.CustomerId);
        Assert.Equal(K(2), read.GetObjectByKey<RoOrder>(K(6))!.CustomerId);
        // Still the same instance behind the saved owner.
        Assert.Same(bob, loaded.Customer);
    }

    [ConformanceFact]
    public void TheSameReadOnlyInstanceIsUsedByTwoObjectSpaces()
    {
        var model = Model();
        Seed(model);
        RoCustomer bob;
        using (var source = Open(model))
            bob = source.Query<RoCustomer>().ReadOnly().Single(c => c.Name == "Bob");

        using var first = Open(model);
        using var second = Open(model);
        var one = first.GetObjectByKey<RoOrder>(K(3))!;
        var two = second.GetObjectByKey<RoOrder>(K(4))!;
        one.Customer = bob;
        two.Customer = bob;
        first.CommitChanges();
        second.CommitChanges();

        Assert.Same(bob, one.Customer);
        Assert.Same(bob, two.Customer);
        Assert.Null(bob.SpoOwner);
        using var read = Open(model);
        Assert.Equal([K(2), K(2)], read.Query<RoOrder>().Where(o => o.Number != "X-1").OrderBy(o => o.Number).Select(o => o.CustomerId).ToList());
        // Each space gets its own tracked object for the row when it asks.
        Assert.NotSame(first.GetObject(bob), second.GetObject(bob));
    }
}
