using Frelis.SPO.Abstractions.Entities;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Entities;

#pragma warning disable SPO0047 // These tests exercise the object on its own, without an ObjectSpace: every 'new' on an entity class here is on purpose.

// D-106: an unchanged loaded object allocates nothing extra. Loading through the setters, reading every property and setting
// equal values must not allocate; the measurement repeats the work so a stray allocation cannot hide in rounding.
public sealed class TrackingAllocationTests
{
    private const int Rounds = 1000;

    [Fact]
    public void AnUnchangedLoadedObjectWithAGuidKeyAllocatesNothing()
    {
        var note = new TrackedNote();
        var id = Guid.CreateVersion7();
        var title = "title";
        var data = new byte[] { 1, 2, 3 };
        var now = new DateTime(2026, 11, 9, 15, 0, 0, DateTimeKind.Utc);

        void Work()
        {
            note.SpoBeginLoading();
            note.OwnId = id;
            note.OwnCreatedAt = now;
            note.OwnModifiedAt = now;
            note.OwnVersion = 1;
            note.Title = title;
            note.Amount = 1.50m;
            note.When = now;
            note.MaybeWhen = now;
            note.Data = data;
            note.SpoEndLoading();

            // Reads, and setters given equal values, change nothing.
            _ = (note.Id, note.CreatedAt, note.ModifiedAt, note.IsDeleted, note.DeletedAt, note.Version);
            _ = (note.Title, note.Amount, note.When, note.MaybeWhen, note.Data, note.IsLoading);
            note.Title = title;
            note.Amount = 1.50m;
            note.When = now;
            note.MaybeWhen = now;
            note.Data = data;
            note.OwnCreatedAt = now;
            note.OwnVersion = 1;
        }

        Assert.Equal(0, Measure(Work));
        Assert.False(note.SpoHasChanges);
    }

    [Fact]
    public void AnUnchangedLoadedObjectWithAStringKeyAllocatesNothing()
    {
        var entity = new StringKeyed();
        var key = "key-1";
        var name = "name";

        void Work()
        {
            entity.SpoBeginLoading();
            entity.Id = key;
            entity.Name = name;
            entity.SpoEndLoading();

            _ = (entity.Id, entity.Name);
            entity.Name = name; // the same value: no change
        }

        Assert.Equal(0, Measure(Work));
        Assert.False(entity.SpoHasChanges);
    }

    [Fact]
    public void AFreshObjectHasNoOldValueStore()
    {
        // The tracking state is inline fields: the old-value store is created on the first real change, not with the object.
        var note = new TrackedNote();

        Assert.False(note.SpoHasChanges);
        Assert.Null(note.SpoOldValue(0));
    }

    // Card P1.F14.2, "off means off": the three Guid actor ids of SPOObject<TKey> sit behind one reference that stays null for a model without built-in
    // security. A full-base object grows by that one reference over what it was before the ids, instead of three nullable Guid fields.
    private sealed class PlainFull : SPOObject<Guid>;

    private sealed class WithThreeGuidFields : SPOObject<Guid>
    {
        public Guid? A = null, B = null, C = null;
    }

    [Fact]
    public void AFullBaseObjectPaysOneReferenceForTheActorIdsAndLoadingNullIdsAllocatesNoHolder()
    {
        object? keep = null;
        var plain = Measure(() => keep = new PlainFull());
        var threeFields = Measure(() => keep = new WithThreeGuidFields());
        GC.KeepAlive(keep);

        // The same object with three plain Guid? fields would be at least 48 bytes larger: the holder design adds none of it.
        Assert.True((threeFields - plain) / Rounds >= 48, $"plain {plain / Rounds}, with three fields {threeFields / Rounds}");

        var row = new FakeRow().Set(0, Guid.CreateVersion7()).Set(1, DateTime.UnixEpoch).Set(2, DateTime.UnixEpoch).Set(3, false).Set(4, null).Set(5, 1L)
            .Set(9, null).Set(10, null).Set(11, null);
        var item = new FullRow<Guid>();
        void Load()
        {
            item.SpoBeginLoading();
            item.Read(row);
            item.SpoEndLoading();
            _ = (item.CreatedById, item.ModifiedById, item.DeletedById);
        }

        Assert.Equal(0, Measure(Load));
    }

    // Warm-up rounds first so tiered JIT (call counting, tier-0 to tier-1 promotion, OSR) has finished allocating on this thread,
    // then the measurement repeats and takes the minimum: a one-off runtime allocation (seen as 40 bytes) cannot hide a real
    // per-call allocation, because that one shows in every attempt.
    private static long Measure(Action work)
    {
        for (var warm = 0; warm < 3; warm++)
            for (var i = 0; i < Rounds; i++)
                work();

        var best = long.MaxValue;
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < Rounds; i++)
                work();
            best = Math.Min(best, GC.GetAllocatedBytesForCurrentThread() - before);
        }
        return best;
    }
}
