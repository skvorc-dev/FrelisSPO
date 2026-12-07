using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Core.ObjectSpace;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Entities;

#pragma warning disable SPO0047 // These tests exercise the group on its own, without an ObjectSpace: every 'new' on an entity class here is on purpose.

/// <summary>
/// The load group on its own (D-83, card P1.F5c.4b): the first read of a property is for its owner alone, the read of a second
/// member is for the whole list, and then the list has nothing more to give for that property.
/// </summary>
public sealed class LoadGroupTests
{
    private static LoadGroup GroupOf(int members, out TrackedNote[] notes, bool close = true)
    {
        var group = new LoadGroup(members);
        notes = new TrackedNote[members];
        for (var i = 0; i < members; i++)
            Assert.Equal(i, group.Add(notes[i] = new TrackedNote()));
        if (close)
            group.Close();
        return group;
    }

    [Fact]
    public void TheFirstReadIsAloneTheSecondIsForTheListAndThenNothingIsLeft()
    {
        var group = GroupOf(3, out var notes);

        Assert.True(group.Touch(0, 2).IsEmpty);
        Assert.Equal(notes, group.Touch(0, 2).ToArray());
        Assert.True(group.Touch(0, 2).IsEmpty);
        Assert.True(group.HoldsMembers); // the second property was not read yet
    }

    [Fact]
    public void EveryPropertyBatchesOnItsOwnAndTheListGoesWithTheLastOne()
    {
        var group = GroupOf(3, out var notes);

        Assert.True(group.Touch(1, 2).IsEmpty);
        Assert.True(group.Touch(0, 2).IsEmpty);
        Assert.Equal(3, group.Touch(1, 2).Length);
        Assert.True(group.HoldsMembers);
        Assert.Equal(notes, group.Touch(0, 2).ToArray()); // the read that batches the last property still gets the list
        Assert.False(group.HoldsMembers);
        Assert.True(group.Touch(0, 2).IsEmpty);
        group.Remove(1); // a member that leaves afterwards finds nothing to leave
    }

    [Fact]
    public void AMemberThatLeftKeepsAnEmptyPlace()
    {
        var group = GroupOf(3, out var notes);
        group.Remove(1);
        group.Remove(7); // not a place of this group: nothing happens

        Assert.True(group.Touch(0, 1).IsEmpty);
        Assert.Equal([notes[0], null, notes[2]], group.Touch(0, 1).ToArray());
        Assert.Equal(3, group.Count);
    }

    [Fact]
    public void AMemberThatArrivesAfterAPropertyWasBatchedMakesTheNextReadBatchAgain()
    {
        // Two statements of one load: a load hook reads a property between them.
        var group = GroupOf(2, out _, close: false);
        Assert.True(group.Touch(0, 1).IsEmpty);
        Assert.Equal(2, group.Touch(0, 1).Length);
        Assert.True(group.HoldsMembers); // the load is still running: the list stays

        var late = new TrackedNote();
        Assert.Equal(2, group.Add(late));
        group.Close();

        Assert.Equal(3, group.Touch(0, 1).Length);
        Assert.False(group.HoldsMembers);
    }

    [Fact]
    public void AListWhoseEveryPropertyWasBatchedWhileItsLoadRanGoesWhenTheLoadEnds()
    {
        var group = GroupOf(2, out _, close: false);
        Assert.True(group.Touch(0, 1).IsEmpty);
        Assert.Equal(2, group.Touch(0, 1).Length);
        Assert.True(group.HoldsMembers);

        group.Close();

        Assert.False(group.HoldsMembers);
        Assert.True(group.Touch(5, 1).IsEmpty); // not a property of this list: for its owner alone
    }

    [Fact]
    public void TheListGrowsWithItsMembersAndAFailedLoadDropsIt()
    {
        var group = new LoadGroup(2);
        var notes = Enumerable.Range(0, 9).Select(_ => new TrackedNote()).ToArray();
        for (var i = 0; i < notes.Length; i++)
            Assert.Equal(i, group.Add(notes[i]));
        group.Close();
        Assert.True(group.Touch(0, 1).IsEmpty);
        Assert.Equal(notes, group.Touch(0, 1).ToArray());

        var failed = GroupOf(2, out _, close: false);
        failed.Drop();
        Assert.False(failed.HoldsMembers);
        Assert.Equal(0, failed.Add(new TrackedNote())); // nobody joins a dropped list
        Assert.True(failed.Touch(0, 1).IsEmpty);
        Assert.True(failed.Touch(0, 1).IsEmpty);
        failed.Remove(0);
    }

    [Fact]
    public void AGroupOfOneNeverLoadsForAnybodyElse()
    {
        var group = GroupOf(1, out var notes);

        Assert.True(group.Touch(0, 1).IsEmpty);
        Assert.Equal(notes, group.Touch(0, 1).ToArray()); // its only member again: still a load for one
    }
}
