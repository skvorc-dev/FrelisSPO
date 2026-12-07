using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Entities;

#pragma warning disable SPO0047 // These tests exercise the object on its own, without an ObjectSpace: every 'new' on an entity class here is on purpose.

// D-86, card P1.F7.2a: what a commit inside a transaction block does to an object's change state. The change bits and old values
// are taken off the object (the next commit of the block writes only what changes from here) and put back if the block rolls back.
public sealed class BlockWriteTrackingTests
{
    private static readonly int TitleSlot = TrackedNote.Slot(nameof(TrackedNote.Title));
    private static readonly int AmountSlot = TrackedNote.Slot(nameof(TrackedNote.Amount));

    private static TrackedNote Loaded(string title = "a", decimal amount = 1m)
    {
        var note = new TrackedNote();
        note.SpoBeginLoading();
        note.OwnId = Guid.CreateVersion7();
        note.Title = title;
        note.Amount = amount;
        note.SpoEndLoading();
        return note;
    }

    [Fact]
    public void TakingTheChangesLeavesTheObjectUnchangedAndKeepsTheOldValuesAside()
    {
        var note = Loaded();
        note.Title = "b";

        var taken = note.SpoTakeChanges();

        Assert.NotNull(taken);
        Assert.False(note.SpoHasChanges);
        Assert.False(note.SpoIsChanged(TitleSlot));
        Assert.Equal("b", note.Title); // the value stays; only "changed" starts again
        Assert.True(taken.IsChanged(TitleSlot));
        Assert.Equal("a", taken.OldValue(TitleSlot));
        Assert.False(taken.IsChanged(AmountSlot));
    }

    [Fact]
    public void AnObjectWithoutChangesGivesNoSnapshot()
    {
        Assert.Null(Loaded().SpoTakeChanges());
    }

    [Fact]
    public void PuttingBackMakesTheSlotsChangedAgainWithTheOldestValues()
    {
        var note = Loaded();
        note.Title = "b";
        var first = note.SpoTakeChanges()!; // Safe: the title changed.

        // Since the write: the title changes again, the amount for the first time.
        note.Title = "c";
        note.Amount = 2m;
        note.SpoPutBackChanges(first);

        Assert.True(note.SpoIsChanged(TitleSlot));
        Assert.True(note.SpoIsChanged(AmountSlot));
        Assert.Equal("a", note.SpoOldValue(TitleSlot)); // the value from before the first write, not "b"
        Assert.Equal(1m, note.SpoOldValue(AmountSlot));
        Assert.Equal(("c", 2m), (note.Title, note.Amount)); // the user's values are untouched
    }

    [Fact]
    public void ALaterSnapshotIsAbsorbedWithoutReplacingAnOlderValue()
    {
        var note = Loaded();
        note.Title = "b";
        var first = note.SpoTakeChanges()!; // Safe: the title changed.
        note.Title = "c";
        note.Amount = 2m;
        var second = note.SpoTakeChanges()!; // Safe: both changed.

        first.Absorb(second);

        Assert.Equal("a", first.OldValue(TitleSlot));
        Assert.Equal(1m, first.OldValue(AmountSlot));
        Assert.Equal(new[] { TitleSlot, AmountSlot }.Order(), first.Slots.Select(s => s.Key));
    }

    [Fact]
    public void ASlotAboveTheInlineBitsIsTakenAndPutBackToo()
    {
        var wide = new WideThing();
        wide.SpoBeginLoading();
        wide.SpoEndLoading();
        wide.P70 = 7;
        wide.P130 = 13;

        var taken = wide.SpoTakeChanges()!; // Safe: two slots changed.
        Assert.False(wide.SpoHasChanges);
        Assert.True(taken.IsChanged(70));
        Assert.True(taken.IsChanged(130));

        wide.Low = 1;
        wide.SpoPutBackChanges(taken);
        Assert.True(wide.SpoIsChanged(1));
        Assert.True(wide.SpoIsChanged(70));
        Assert.True(wide.SpoIsChanged(130));
        Assert.Equal(0, wide.SpoOldValue(70));
        Assert.Equal(0, wide.SpoOldValue(130));
    }

    [Fact]
    public void AFrozenIdIsRefusedLikeALinkedOneAndCanBeFreedAgain()
    {
        var lite = new GuidLite();
        lite.Id = Guid.CreateVersion7(); // a new object's Id may change

        lite.SpoFreezeId();
        Assert.Equal(SpoObjectStateException.IdLinked, Assert.Throws<SpoObjectStateException>(() => lite.Id = Guid.CreateVersion7()).Code);

        lite.SpoUnfreezeId();
        var free = Guid.CreateVersion7();
        lite.Id = free;
        Assert.Equal(free, lite.Id);
    }

    [Fact]
    public void MarkingCommittedKeepsTheChangesMadeSinceTheLastWrite()
    {
        var note = new TrackedNote { Title = "written" };
        _ = note.SpoTakeChanges();
        note.Title = "later";

        note.SpoMarkCommitted();

        Assert.True(note.SpoIsCommitted);
        Assert.True(note.SpoIsChanged(TitleSlot));
        Assert.Equal("written", note.SpoOldValue(TitleSlot));
    }
}
