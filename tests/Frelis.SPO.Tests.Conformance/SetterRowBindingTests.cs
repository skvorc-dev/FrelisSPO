using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>A setter that sets a second property first: each property's row code must use its own field.</summary>
[SpoEntity("5d0e7a31-2c4b-4f6a-9b18-3a7c1e5f9d01")]
public partial class SrbCustomer : SPOBaseObject
{
    private string name = "";
    private string searchName = "";

    [SpoField(1)]
    public string Name
    {
        get => name;
        set
        {
            SetPropertyValue(nameof(SearchName), ref searchName, value.ToUpperInvariant());
            SetPropertyValue(nameof(Name), ref name, value);
        }
    }

    [SpoField(2)] public string SearchName { get => searchName; set => SetPropertyValue(nameof(SearchName), ref searchName, value); }
}

public enum SrbState
{
    Open = 0,
    Done = 1,
}

/// <summary>Backing fields the row code cannot use directly (another type, another nullability) and keyword names; no <c>OnChanged</c>.</summary>
[SpoEntity("5d0e7a31-2c4b-4f6a-9b18-3a7c1e5f9d02")]
public partial class SrbTask : SPOBaseObject
{
    private int state;
    private string? title;
    private int @class;

    [SpoField(1)] public SrbState State { get => (SrbState)state; set => SetPropertyValue(nameof(State), ref state, (int)value); }

    [SpoField(2)] public string Title { get => title ?? ""; set => SetPropertyValue(nameof(Title), ref title, value); }

    [SpoField(3)] public string @event { get => field; set => SetPropertyValue(nameof(@event), ref field, value); } = "";

    [SpoField(4)] public int @int { get => @class; set => SetPropertyValue(nameof(@int), ref @class, value); }

    [SpoField(5)] public int Priority { get => field; set => SetPropertyValue(nameof(Priority), ref field, value); }
}

/// <summary>A class the generator never saw; its <c>OnChanged</c> must still run.</summary>
public class SrbWatchedTask : SrbTask
{
    public int Calls { get; private set; }

    protected override void OnChanged(string propertyName, object? oldValue, object? newValue) => Calls++;
}

/// <summary>Properties without a backing field, read back by the hook through the getter.</summary>
[SpoEntity("5d0e7a31-2c4b-4f6a-9b18-3a7c1e5f9d03")]
public partial class SrbBag : SPOBaseObject
{
    [SpoField(1)] public string? Memo { get => GetPropertyValue<string?>(nameof(Memo)); set => SetPropertyValue(nameof(Memo), value); }

    [SpoField(2)] public int Count { get => GetPropertyValue<int>(nameof(Count)); set => SetPropertyValue(nameof(Count), value); }

    public List<string> Seen { get; } = [];

    protected override void OnChanged(string propertyName, object? oldValue, object? newValue) =>
        Seen.Add($"{propertyName} new={newValue} getter={(propertyName == nameof(Memo) ? Memo : Count)}");
}

public sealed class SrbModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [SrbCustomer.SpoMetadata, SrbTask.SpoMetadata, SrbBag.SpoMetadata];
}

/// <summary>Step-end review fixes of F2 (P1.F2.R1): the generated row code binds the right field, on every provider.</summary>
public abstract class SetterRowBindingTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private SpoModel Model() => new SpoModelBuilder().AddModule<SrbModule>().Build(NewProvider());

    [ConformanceFact]
    public void ASetterThatSetsAnotherPropertyFirstRoundTripsBothValues()
    {
        var model = Model();
        Guid id;
        using (var space = model.OpenObjectSpace(Db))
        {
            var srbCustomer = space.CreateObject<SrbCustomer>();
            srbCustomer.Name = "Ann";
            id = srbCustomer.Id;
            space.CommitChanges();
        }

        var row = Db.Rows("SELECT \"Name\", \"SearchName\" FROM \"SrbCustomer\"").Single();
        Assert.Equal(("Ann", "ANN"), ((string?)row[0], (string?)row[1]));

        using (var space = model.OpenObjectSpace(Db))
        {
            var loaded = space.GetObjectByKey<SrbCustomer>(id)!;
            Assert.Equal(("Ann", "ANN"), (loaded.Name, loaded.SearchName));
            loaded.Name = "Bob";
            space.CommitChanges();
        }

        using var check = model.OpenObjectSpace(Db);
        var again = check.GetObjectByKey<SrbCustomer>(id)!;
        Assert.Equal(("Bob", "BOB"), (again.Name, again.SearchName));
    }

    [ConformanceFact]
    public void FieldsOfAnotherTypeAndKeywordNamesRoundTrip()
    {
        var model = Model();
        Guid id;
        using (var space = model.OpenObjectSpace(Db))
        {
            // Title is never set: its nullable field is null, and the row gets what the property says.
            var srbTask = space.CreateObject<SrbTask>();
            srbTask.State = SrbState.Done;
            srbTask.@event = "launch";
            srbTask.@int = 7;
            srbTask.Priority = 2;
            id = srbTask.Id;
            space.CommitChanges();
        }

        var row = Db.Rows("SELECT \"Title\", \"event\", \"int\" FROM \"SrbTask\"").Single();
        Assert.Equal(("", "launch", 7), ((string?)row[0], (string?)row[1], Convert.ToInt32(row[2], System.Globalization.CultureInfo.InvariantCulture)));

        using (var space = model.OpenObjectSpace(Db))
        {
            var loaded = space.GetObjectByKey<SrbTask>(id)!;
            Assert.Equal((SrbState.Done, "", "launch", 7, 2), (loaded.State, loaded.Title, loaded.@event, loaded.@int, loaded.Priority));
            loaded.State = SrbState.Open;
            loaded.@event = "retro";
            space.CommitChanges();
        }

        using var check = model.OpenObjectSpace(Db);
        var again = check.GetObjectByKey<SrbTask>(id)!;
        Assert.Equal((SrbState.Open, "retro", 7), (again.State, again.@event, again.@int));
    }

    [ConformanceFact]
    public void PropertiesWithoutABackingFieldNotifyWithTheNewValueAndRoundTrip()
    {
        var model = Model();
        Guid id;
        using (var space = model.OpenObjectSpace(Db))
        {
            var bag = space.CreateObject<SrbBag>();
            bag.Memo = "m";
            bag.Count = 3;
            string? seenByListener = "unset";
            bag.PropertyChanged += (_, e) => seenByListener = e.PropertyName == nameof(SrbBag.Memo) ? bag.Memo : seenByListener;
            id = bag.Id;
            space.CommitChanges();

            bag.Memo = null;
            bag.Count = 0;
            space.CommitChanges();

            Assert.Equal(["Memo new=m getter=m", "Count new=3 getter=3", "Memo new= getter=", "Count new=0 getter=0"], bag.Seen);
            Assert.Null(seenByListener);
        }

        using var check = model.OpenObjectSpace(Db);
        var loaded = check.GetObjectByKey<SrbBag>(id)!;
        Assert.Equal((null, 0), (loaded.Memo, loaded.Count));
        Assert.Empty(loaded.Seen);
    }

    [ConformanceFact]
    public void AGeneratedClassWithoutAnOnChangedOverrideBoxesNothingOnAChange()
    {
        using var space = Model().OpenObjectSpace(Db);
        var task = space.CreateObject<SrbTask>();
        task.Priority = 1;
        task.Priority = 2; // the old-value store exists from here on

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 1000; i++)
            task.Priority = 1000 + i;
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.Equal(1999, task.Priority);
    }

    [ConformanceFact]
    public void AOneRowQueryDoesNotReserveRoomForAHundredRows()
    {
        // Card perf-capacity: a load starts with room for 8 rows and reserves 100 only once the reader passes 8, so a query that
        // returns one row allocates the entity and its map entry, not the arrays of a hundred (about 5 KB). The same statement
        // matching nothing is the baseline, so the driver's own allocations cancel out; each is measured after a warm-up.
        var model = Model();
        using (var seed = model.OpenObjectSpace(Db))
        {
            seed.CreateObject<SrbTask>().Title = "one";
            seed.CommitChanges();
        }

        long Measure(string title)
        {
            using (var warm = model.OpenObjectSpace(Db))
                warm.Query<SrbTask>().Where(x => x.Title == title).ToList(); // warm-up: plans, row code, connection
            using var space = model.OpenObjectSpace(Db); // fresh, so the row is loaded and not found in the identity map
            var before = GC.GetAllocatedBytesForCurrentThread();
            var rows = space.Query<SrbTask>().Where(x => x.Title == title).ToList();
            var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.Equal(title == "one" ? 1 : 0, rows.Count);
            return allocated;
        }

        var none = Measure("none");
        var one = Measure("one");
        Assert.True(one - none < 3000, $"one row allocated {one - none} bytes more than no row (one: {one}, none: {none})");
    }

    [ConformanceFact]
    public void AnOnChangedOverrideInADerivedClassWithoutGeneratedCodeStillRuns()
    {
#pragma warning disable SPO0047 // on purpose: the test needs an object that belongs to no ObjectSpace
        var watched = new SrbWatchedTask();
#pragma warning restore SPO0047

        watched.Priority = 5;
        watched.State = SrbState.Done;

        Assert.Equal(2, watched.Calls);
    }
}
