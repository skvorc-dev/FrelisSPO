using System.Reflection;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.ObjectSpace;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Entities;

#pragma warning disable SPO0047 // These tests exercise the object on its own, without an ObjectSpace: every 'new' on an entity class here is on purpose.

/// <summary>A complex value type of two members, as a struct.</summary>
[SpoValueType]
public readonly record struct TrackedShip(
    [property: SpoField(1)] string Street,
    [property: SpoField(2)] string City);

/// <summary>An entity with a value type property, and a nullable one.</summary>
[SpoEntity("7c2e4a10-5d3b-4e8f-9a61-2b0c8d4e7f11")]
public partial class TrackedOrder : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = null!;

    [SpoField(2)] public partial TrackedShip ShipTo { get; set; }

    [SpoField(3)] public partial TrackedShip? Alt { get; set; }
}

/// <summary>Reaches the generated protected members of <see cref="TrackedOrder"/>.</summary>
internal sealed class TrackedOrderProbe : TrackedOrder
{
    public int Slot(string name) => SlotOf(name);
}

/// <summary>Member by member tracking of a complex value type (card P1.F2b.12, D-118 (7), D-106).</summary>
public sealed class ValueTypeTrackingTests
{
    // Id 0, Name 1, ShipTo 2 and 3, Alt 4 and 5.
    private const int StreetSlot = 2;
    private const int CitySlot = 3;

    private static readonly TrackedShip Home = new("1 Main St", "Zagreb");

    private static TrackedOrder Loaded()
    {
        var order = new TrackedOrderProbe();
        order.SpoBeginLoading();
        order.Name = "n";
        order.ShipTo = Home;
        order.SpoEndLoading();
        return order;
    }

    [Fact]
    public void ChangingOneMemberMarksOnlyThatMembersSlot()
    {
        var order = Loaded();

        order.ShipTo = Home with { City = "Rijeka" };

        Assert.True(order.SpoHasChanges);
        Assert.False(order.SpoIsChanged(StreetSlot));
        Assert.True(order.SpoIsChanged(CitySlot));
        Assert.Equal("Zagreb", order.SpoOldValue(CitySlot));
    }

    [Fact]
    public void AnEqualValueMarksNothing()
    {
        var order = Loaded();

        order.ShipTo = new TrackedShip("1 Main St", "Zagreb");

        Assert.False(order.SpoHasChanges);
    }

    [Fact]
    public void SettingTheOriginalBackKeepsTheBitAndTheFirstOldValueLikeAnyProperty()
    {
        var order = Loaded();

        order.ShipTo = Home with { City = "Rijeka" };
        order.ShipTo = Home;

        Assert.True(order.SpoIsChanged(CitySlot));
        Assert.Equal("Zagreb", order.SpoOldValue(CitySlot));
    }

    [Fact]
    public void ChangedPropertiesListsTheValueTypePropertyOnceHoweverManyMembersChanged()
    {
        var order = new TrackedOrderProbe();
        order.SpoBeginLoading();
        order.ShipTo = Home;
        order.SpoEndLoading();

        order.ShipTo = new TrackedShip("other", "other");

        Assert.True(order.SpoIsChanged(StreetSlot) && order.SpoIsChanged(CitySlot));
        var info = ChangedNames(order);
        Assert.Equal(["ShipTo"], info);
    }

    private static readonly ISpoObjectSpace Space = DispatchProxy.Create<ISpoObjectSpace, NoSpace>();

    private static string[] ChangedNames(TrackedOrderProbe order)
    {
        var slots = new[] { StreetSlot, CitySlot };
        var members = new[] { "ShipTo.Street", "ShipTo.City" };
        var properties = members.Select(name => new PropertyMetadata(1, name, typeof(string), false)).ToArray();
        var context = new SpoSavingContext(Space, SpoExecutionContext.Empty, CancellationToken.None);
        context.Reset(order, false, properties, slots);
        var names = new List<string>();
        foreach (var name in context.ChangedProperties)
            names.Add(name);
        return [.. names];
    }

    [Fact]
    public void SettingAnEqualStructValueAllocatesNothing()
    {
        var order = Loaded();
        var same = new TrackedShip("1 Main St", "Zagreb");

        void Work() => order.ShipTo = same;

        Work();
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 1000; i++)
            Work();

        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }
}

/// <summary>An object space that is never called: the saving context only holds it.</summary>
public class NoSpace : DispatchProxy
{
    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => throw new NotSupportedException();
}
