using System.Globalization;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Associations;

#pragma warning disable SPO0047 // These tests exercise the objects on their own, without an ObjectSpace: every 'new' on an entity class here is on purpose.

/// <summary>
/// <c>SpoCollection&lt;T&gt;</c> (D-83, card P1.F5c.3a): the collection is the in-memory view of the references, so <c>Add</c>, <c>Remove</c>
/// and an assignment of the reference always leave both ends in agreement.
/// </summary>
public sealed class SpoCollectionTests
{
    private static AssocShipper Shipper() => new() { Id = Guid.NewGuid() };

    private static AssocCustomer Customer() => new() { OwnId = Guid.NewGuid() };

    // Count, the indexer, Contains, IndexOf and both enumerations say the same.
    private static void AssertHolds<T>(SpoCollection<T> collection, params T[] expected)
        where T : SPOLiteObject
    {
        Assert.Equal(expected.Length, collection.Count);
        for (var i = 0; i < expected.Length; i++)
        {
            Assert.Same(expected[i], collection[i]);
            Assert.Contains(expected[i], collection);
            Assert.Equal(i, collection.IndexOf(expected[i]));
        }
        Assert.Equal(expected, collection.ToList());
        var copy = new T[expected.Length];
        collection.CopyTo(copy, 0);
        Assert.Equal(expected, copy);
        var seen = new List<T>();
        foreach (var item in collection)
            seen.Add(item);
        Assert.Equal(expected, seen);
    }

    [Fact]
    public void TheCollectionOfAnObjectThatWasNeverSavedIsLoadedAndEmpty()
    {
        var shipper = Shipper();
        Assert.True(shipper.Orders.IsLoaded);
        AssertHolds(shipper.Orders);
        Assert.Same(shipper.Orders, shipper.Orders);
    }

    [Fact]
    public void AddSetsTheReferenceAndRemoveClearsIt()
    {
        var shipper = Shipper();
        var (first, second) = (new AssocOrder(), new AssocOrder());

        shipper.Orders.Add(first);
        shipper.Orders.Add(second);
        Assert.Same(shipper, first.Shipper);
        Assert.Equal(shipper.Id, second.ShipperKey);
        AssertHolds(shipper.Orders, first, second);
        Assert.True(first.SpoIsChanged(first.SpoSlotOf("Shipper"))); // a tracked change of the stored field, like an assignment

        Assert.True(shipper.Orders.Remove(first));
        Assert.Null(first.Shipper);
        Assert.Null(first.ShipperKey);
        AssertHolds(shipper.Orders, second);
        Assert.False(shipper.Orders.Remove(first)); // not in the collection: nothing happens
        Assert.DoesNotContain(first, shipper.Orders);
    }

    [Fact]
    public void AssigningTheReferencePutsTheObjectIntoTheCollectionAndTakesItOutAgain()
    {
        var shipper = Shipper();
        _ = shipper.Orders;
        var order = new AssocOrder { Shipper = shipper };
        AssertHolds(shipper.Orders, order);

        order.Shipper = null;
        AssertHolds(shipper.Orders);
    }

    [Fact]
    public void AssigningTheReferenceToAnotherOwnerMovesTheObjectBetweenTheTwoCollections()
    {
        var (from, to) = (Shipper(), Shipper());
        var (moved, stays) = (new AssocOrder(), new AssocOrder());
        from.Orders.Add(moved);
        from.Orders.Add(stays);
        _ = to.Orders;

        moved.Shipper = to;
        AssertHolds(from.Orders, stays);
        AssertHolds(to.Orders, moved);

        // Add on the other collection is the same move.
        from.Orders.Add(moved);
        AssertHolds(from.Orders, stays, moved);
        AssertHolds(to.Orders);
        Assert.Same(from, moved.Shipper);
    }

    [Fact]
    public void AReferenceSetBeforeTheCollectionWasEverReadIsInTheCollectionOfANewOwner()
    {
        var shipper = Shipper();
        var order = new AssocOrder { Shipper = shipper }; // the collection property was not read yet
        AssertHolds(shipper.Orders, order);
    }

    [Fact]
    public void AddingTheSameObjectTwiceListsItOnce()
    {
        var shipper = Shipper();
        var order = new AssocOrder();
        shipper.Orders.Add(order);
        order.SpoAcceptChanges();

        shipper.Orders.Add(order);
        AssertHolds(shipper.Orders, order);
        Assert.False(order.SpoHasChanges); // the reference already pointed there: no change
    }

    [Fact]
    public void AdditionsFollowTheLoadedObjectsInTheOrderTheyWereMade()
    {
        var shipper = Shipper();
        var (loaded1, loaded2, added1, added2) = (new AssocOrder(), new AssocOrder(), new AssocOrder(), new AssocOrder());
        AssocShipper.SpoMetadata.Associations.Single(a => a.Name == "Orders").SetValue(shipper, new[] { loaded1, loaded2 });

        shipper.Orders.Add(added1);
        added2.Shipper = shipper;
        AssertHolds(shipper.Orders, loaded1, loaded2, added1, added2);
    }

    [Fact]
    public void RemovingAnObjectWhoseReferenceIsRequiredIsATypedErrorAndChangesNothing()
    {
        var customer = Customer();
        var order = new AssocOrder();
        customer.Orders.Add(order);

        var ex = Assert.Throws<SpoObjectStateException>(() => customer.Orders.Remove(order));
        Assert.Equal("SPO1108", ex.Code);
        Assert.Equal(SpoObjectStateException.ReferenceRequired, ex.Code);
        Assert.Contains("AssocOrder", ex.Message, StringComparison.Ordinal);
        Assert.Same(customer, order.Customer);
        AssertHolds(customer.Orders, order);

        // Moving it to another owner is not a removal.
        var other = Customer();
        other.Orders.Add(order);
        AssertHolds(customer.Orders);
        AssertHolds(other.Orders, order);
    }

    [Theory]
    [InlineData("de", "ist erforderlich")]
    [InlineData("hr", "je obvezna")]
    [InlineData("es", "es obligatoria")]
    public void TheRequiredReferenceMessageIsTranslated(string culture, string expected)
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = new CultureInfo(culture);
            var customer = Customer();
            var order = new AssocOrder();
            customer.Orders.Add(order);
            Assert.Contains(expected, Assert.Throws<SpoObjectStateException>(() => customer.Orders.Remove(order)).Message, StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    [Fact]
    public void ClearRemovesEveryObject()
    {
        var shipper = Shipper();
        var (first, second) = (new AssocOrder(), new AssocOrder());
        shipper.Orders.Add(first);
        shipper.Orders.Add(second);

        shipper.Orders.Clear();
        AssertHolds(shipper.Orders);
        Assert.Null(first.Shipper);
        Assert.Null(second.Shipper);
    }

    [Fact]
    public void TheListInterfaceHasNoPositionsToSet()
    {
        var shipper = Shipper();
        var order = new AssocOrder();
        IList<AssocOrder> list = shipper.Orders;
        Assert.False(list.IsReadOnly);

        list.Add(order);
        Assert.Same(order, list[0]);
        Assert.Throws<NotSupportedException>(() => list.Insert(0, new AssocOrder()));
        Assert.Throws<NotSupportedException>(() => list[0] = new AssocOrder());
        list.RemoveAt(0);
        AssertHolds(shipper.Orders);
        Assert.Null(order.Shipper);
        Assert.Throws<ArgumentNullException>(() => shipper.Orders.Add(null!));
        Assert.Throws<ArgumentNullException>(() => shipper.Orders.Remove(null!));
    }

    [Fact]
    public void AnOwnerWithAnEmptyStringKeyFollowsTheLinkRuleOfAReference()
    {
        var region = new AssocRegion(); // its Id is null: it identifies no row
        var order = new AssocOrder();

        var ex = Assert.Throws<SpoObjectStateException>(() => region.Orders.Add(order));
        Assert.Equal("SPO1076", ex.Code);
        AssertHolds(region.Orders);
        Assert.Null(order.RegionCode);
    }

    [Fact]
    public void AReadOnlyOwnerOrItemRefusesTheChange()
    {
        var shipper = Shipper();
        var readOnlyOrder = new AssocOrder();
        readOnlyOrder.SpoMarkReadOnly();
        Assert.Equal("SPO1089", Assert.Throws<SpoObjectStateException>(() => shipper.Orders.Add(readOnlyOrder)).Code);
        AssertHolds(shipper.Orders);

        var readOnlyShipper = Shipper();
        var order = new AssocOrder();
        readOnlyShipper.Orders.Add(order);
        readOnlyShipper.SpoMarkReadOnly();
        Assert.Equal("SPO1089", Assert.Throws<SpoObjectStateException>(() => readOnlyShipper.Orders.Add(new AssocOrder())).Code);
        Assert.Equal("SPO1089", Assert.Throws<SpoObjectStateException>(() => readOnlyShipper.Orders.Remove(order)).Code);
        AssertHolds(readOnlyShipper.Orders, order);
    }

    // A shipper as a row gives it: there may be rows that refer to it, so its collection is not loaded.
    private static AssocShipper StoredShipper()
    {
        var shipper = new AssocShipper();
        shipper.SpoBeginLoading();
        shipper.Id = Guid.NewGuid();
        shipper.SpoEndLoading();
        return shipper;
    }

    private static void Load(AssocShipper shipper, params AssocOrder[] rows) =>
        AssocShipper.SpoMetadata.Associations.Single(a => a.Name == "Orders").SetValue(shipper, rows);

    // ---- Changes on a collection that is not loaded (card P1.F5c.3b) ----

    [Fact]
    public void AddAndRemoveWorkOnACollectionThatIsNotLoadedWithoutLoadingIt()
    {
        var shipper = StoredShipper();
        var order = new AssocOrder();

        shipper.Orders.Add(order);
        Assert.False(shipper.Orders.IsLoaded);
        Assert.Same(shipper, order.Shipper);

        Assert.True(shipper.Orders.Remove(order));
        Assert.False(shipper.Orders.IsLoaded);
        Assert.Null(order.Shipper);
        Assert.False(shipper.Orders.Remove(order)); // its reference no longer points here
        Assert.False(shipper.Orders.Remove(new AssocOrder { Shipper = Shipper() })); // another owner's
        // Reading is still a read: it needs the collection loaded.
        Assert.Throws<SpoNavigationNotLoadedException>(() => shipper.Orders.Count);
        Assert.Throws<SpoNavigationNotLoadedException>(() => shipper.Orders.Clear());
    }

    [Fact]
    public void TheLoadShowsTheRowsPlusWhatWasAddedMinusWhatWasRemoved()
    {
        var shipper = StoredShipper();
        var (row1, row2) = (new AssocOrder { Shipper = shipper }, new AssocOrder { Shipper = shipper });
        var (added, addedThenRemoved, addedTwice) = (new AssocOrder(), new AssocOrder(), new AssocOrder());
        shipper.Orders.Add(added);
        shipper.Orders.Add(addedThenRemoved);
        shipper.Orders.Remove(addedThenRemoved);
        shipper.Orders.Add(addedTwice);
        shipper.Orders.Add(addedTwice);
        // An object the load brings itself is not listed twice.
        shipper.Orders.Add(row2);

        Load(shipper, row1, row2);

        AssertHolds(shipper.Orders, row1, row2, added, addedTwice);

        // What was pending is used up: the next load shows what it is given.
        Load(shipper, row1);
        AssertHolds(shipper.Orders, row1);
    }

    [Fact]
    public void AnObjectThatWasAddedAndThenMovedAwayIsNotInTheLoadedCollection()
    {
        var shipper = StoredShipper();
        var order = new AssocOrder();
        shipper.Orders.Add(order);
        order.Shipper = Shipper(); // moved on before the load

        Load(shipper);

        AssertHolds(shipper.Orders);
    }

    // ---- Notifications (card P1.F5c.3b) ----

    private static List<string> Listen(SpoCollection<AssocOrder> collection)
    {
        var events = new List<string>();
        collection.CollectionChanged += (sender, e) =>
        {
            Assert.Same(collection, sender);
            events.Add(e.Action switch
            {
                System.Collections.Specialized.NotifyCollectionChangedAction.Add => $"add@{e.NewStartingIndex}:{((AssocOrder)e.NewItems![0]!).Note}",
                System.Collections.Specialized.NotifyCollectionChangedAction.Remove => $"remove@{e.OldStartingIndex}:{((AssocOrder)e.OldItems![0]!).Note}",
                _ => e.Action.ToString().ToLowerInvariant(),
            });
        };
        return events;
    }

    [Fact]
    public void CollectionChangedIsRaisedForEveryObjectThatJoinsOrLeavesWhoeverCausedIt()
    {
        var (shipper, other) = (Shipper(), Shipper());
        var (a, b) = (new AssocOrder { Note = "a" }, new AssocOrder { Note = "b" });
        var events = Listen(shipper.Orders);

        shipper.Orders.Add(a);          // the collection
        b.Shipper = shipper;            // the reference
        shipper.Orders.Add(a);          // already there: no event
        a.Shipper = other;              // moved away through the reference
        shipper.Orders.Remove(b);       // the collection

        Assert.Equal(["add@0:a", "add@1:b", "remove@0:a", "remove@0:b"], events);
    }

    [Fact]
    public void AMoveIsARemoveOnTheOneCollectionAndAnAddOnTheOther()
    {
        var (from, to) = (Shipper(), Shipper());
        var order = new AssocOrder { Note = "x" };
        from.Orders.Add(order);
        var (left, joined) = (Listen(from.Orders), Listen(to.Orders));

        to.Orders.Add(order);

        Assert.Equal(["remove@0:x"], left);
        Assert.Equal(["add@0:x"], joined);
    }

    [Fact]
    public void ALoadAndAnUnloadRaiseAResetAndPendingChangesRaiseNothing()
    {
        var shipper = StoredShipper();
        var events = Listen(shipper.Orders);

        shipper.Orders.Add(new AssocOrder { Note = "pending" }); // not loaded: nothing to show yet
        Assert.Empty(events);
        Load(shipper, new AssocOrder { Shipper = shipper });
        Assert.Equal(["reset"], events);
        AssocShipper.SpoMetadata.Associations.Single(a => a.Name == "Orders").SetIsLoaded(shipper, false);
        Assert.Equal(["reset", "reset"], events);
        AssocShipper.SpoMetadata.Associations.Single(a => a.Name == "Orders").SetIsLoaded(shipper, false); // already unloaded
        Assert.Equal(["reset", "reset"], events);
    }

    [Fact]
    public void WithoutASubscriberJoiningAndLeavingAllocateNothing()
    {
        var shipper = Shipper();
        var order = new AssocOrder();
        shipper.Orders.SpoItemJoined(order);
        shipper.Orders.SpoItemLeft(order);

        Assert.Equal(0, LeastRound(() =>
        {
            shipper.Orders.SpoItemJoined(order);
            shipper.Orders.SpoItemLeft(order);
        }));
    }

    // ---- Old values put back (Rollback) ----

    [Fact]
    public void PuttingTheOldReferenceBackTakesTheObjectBackIntoItsOldCollection()
    {
        var (first, second) = (Shipper(), Shipper());
        var order = new AssocOrder { Note = "x", Shipper = first };
        order.SpoAcceptChanges();
        order.Shipper = second;
        AssertHolds(first.Orders);
        AssertHolds(second.Orders, order);
        var (left, joined) = (Listen(second.Orders), Listen(first.Orders));
        var slot = order.SpoSlotOf("Shipper");
        var old = order.SpoOldValue(slot);

        // What Rollback does for a changed slot: the old value goes back through the system path.
        order.SpoBeginRestore();
        AssocOrder.SpoMetadata.Properties.Single(p => p.ClrName == "Shipper").SetValue!(order, old);
        order.SpoEndRestore();

        Assert.Same(first, order.Shipper);
        Assert.False(order.SpoHasChanges);
        AssertHolds(first.Orders, order);
        AssertHolds(second.Orders);
        Assert.Equal(["remove@0:x"], left);
        Assert.Equal(["add@0:x"], joined);
    }

    [Fact]
    public void ARowReadIntoAnObjectDoesNotTouchAnyCollection()
    {
        // Loading is not a change: a row that says "this order belongs to that shipper" does not edit a collection that was loaded
        // before. (The collection is what its load found plus what changed in memory.)
        var shipper = Shipper();
        _ = shipper.Orders;
        var order = new AssocOrder();
        order.SpoBeginLoading();
        AssocOrder.SpoMetadata.Properties.Single(p => p.ClrName == "Shipper").SetValue!(order, shipper);
        order.SpoEndLoading();

        AssertHolds(shipper.Orders);
        Assert.Same(shipper, order.Shipper);
    }

    [Fact]
    public void BothEndsOfATreeAreOnOneClass()
    {
        var root = new AssocNode { Id = 1 };
        var (left, right) = (new AssocNode { Id = 2 }, new AssocNode { Id = 3 });

        root.Children.Add(left);
        right.Parent = root;
        AssertHolds(root.Children, left, right);
        Assert.Same(root, left.Parent);

        left.Children.Add(right); // right moves under left
        AssertHolds(root.Children, left);
        AssertHolds(left.Children, right);
        Assert.Equal(2, right.Parent!.Id);
    }

    // ---- Cost (the budget of card P1.F5c.3a) ----

    private const int Rounds = 1000;

    private static long LeastRound(Action work)
    {
        work();
        return AllocationMeasurement.Least(_ =>
        {
            for (var i = 0; i < Rounds; i++)
                work();
        });
    }

    private static long PerRound(Action work)
    {
        work(); // warm up: JIT and static initializers
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < Rounds; i++)
            work();
        return (GC.GetAllocatedBytesForCurrentThread() - before) / Rounds;
    }

    [Fact]
    public void AnObjectWhoseCollectionIsNeverTouchedPaysOnlyForTheField()
    {
        // The collection is created on the first read of the property. An entity with one collection property is one reference
        // field larger than the same entity without it, and nothing else is allocated for it.
        var plain = PerRound(static () => GC.KeepAlive(new AssocPlain()));
        var withCollection = PerRound(static () => GC.KeepAlive(new AssocCustomer()));
        Assert.InRange(withCollection - plain, 0, 8);
    }

    [Fact]
    public void TheFirstReadOfACollectionAllocatesTheCollectionAndNothingAfterwards()
    {
        // Budget recorded with the card: the collection object and its list, at most 128 bytes together on a 64-bit runtime.
        var plain = PerRound(static () => GC.KeepAlive(new AssocCustomer()));
        var touched = PerRound(static () => GC.KeepAlive(new AssocCustomer().Orders));
        Assert.InRange(touched - plain, 1, 128);

        var customer = Customer();
        _ = customer.Orders;
        Assert.Equal(0, LeastRound(() =>
        {
            _ = customer.Orders.Count;
            _ = customer.Orders.IsLoaded;
            foreach (var _ in customer.Orders)
            {
            }
        }));
    }
}
