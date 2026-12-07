using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Core.Data;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Entities;

#pragma warning disable SPO0047 // These tests exercise the object on its own, without an ObjectSpace: every 'new' on an entity class here is on purpose.

public sealed class RowContractTests
{
    private static readonly DateTime Created = new(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
    private static readonly DateTime Modified = new(2026, 2, 3, 4, 5, 6, DateTimeKind.Utc);

    private static FakeRow FullValues(object id) => new FakeRow()
        .Set(0, id).Set(1, Created).Set(2, Modified).Set(3, true).Set(4, Modified).Set(5, 7L)
            .Set(6, "alice").Set(7, "bob").Set(8, null);

    // ---- slot 0 per key type ----

    [Fact]
    public void GuidKeyRoundTripsThroughSlotZero()
    {
        var id = Guid.CreateVersion7();
        var row = new LiteRow<Guid>();
        row.Read(new FakeRow().Set(0, id));
        Assert.Equal(id, row.Id);

        var output = new FakeRow();
        row.Write(output, changedOnly: false);
        Assert.Equal(id, output.Values[0]);
    }

    [Fact]
    public void StringKeyRoundTripsThroughSlotZero()
    {
        var row = new LiteRow<string>();
        row.Read(new FakeRow().Set(0, "abc"));
        Assert.Equal("abc", row.Id);

        var output = new FakeRow();
        row.Write(output, changedOnly: false);
        Assert.Equal("abc", output.Values[0]);
    }

    [Fact]
    public void Int32KeyRoundTripsThroughSlotZero()
    {
        var row = new LiteRow<int>();
        row.Read(new FakeRow().Set(0, 42));
        Assert.Equal(42, row.Id);

        var output = new FakeRow();
        row.Write(output, changedOnly: false);
        Assert.Equal(42, output.Values[0]);
    }

    [Fact]
    public void Int64KeyRoundTripsThroughSlotZero()
    {
        var row = new LiteRow<long>();
        row.Read(new FakeRow().Set(0, 1L << 40));
        Assert.Equal(1L << 40, row.Id);

        var output = new FakeRow();
        row.Write(output, changedOnly: false);
        Assert.Equal(1L << 40, output.Values[0]);
    }

    [Fact]
    public void NullStringKeyWritesNull()
    {
        var output = new FakeRow();
        new LiteRow<string>().Write(output, changedOnly: false);
        Assert.Equal([0], output.WrittenSlots);
        Assert.Null(output.Values[0]);
    }

    // ---- slots 1-5 ----

    [Fact]
    public void SystemSlotsRoundTrip()
    {
        var id = Guid.CreateVersion7();
        var row = new FullRow<Guid>();
        row.Read(FullValues(id));
        Assert.Equal(id, row.Id);
        Assert.Equal(Created, row.CreatedAt);
        Assert.Equal(Modified, row.ModifiedAt);
        Assert.True(row.IsDeleted);
        Assert.Equal(Modified, row.DeletedAt);
        Assert.Equal(7L, row.Version);
        Assert.Equal("alice", row.CreatedBy);
        Assert.Equal("bob", row.ModifiedBy);
        Assert.Null(row.DeletedBy);

        var output = new FakeRow();
        row.Write(output, changedOnly: false);
        Assert.Equal([0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11], output.WrittenSlots);
        Assert.Equal(7L, output.Values[5]);
        Assert.Equal("alice", output.Values[6]);
        Assert.Equal("bob", output.Values[7]);
        Assert.Null(output.Values[8]);
    }

    [Fact]
    public void TheGuidActorIdSlotsRoundTripAndAreAbsentWhenTheModelHasNoIdColumns()
    {
        // Card P1.F14.2: slots 9 to 11 hold CreatedById, ModifiedById and DeletedById; a model without built-in security has no such columns.
        var (created, modified) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        var row = new FullRow<Guid>();
        row.Read(FullValues(Guid.CreateVersion7()).Set(9, created).Set(10, modified).Set(11, null));
        Assert.Equal(created, row.CreatedById);
        Assert.Equal(modified, row.ModifiedById);
        Assert.Null(row.DeletedById);

        var output = new FakeRow();
        row.Write(output, changedOnly: false);
        Assert.Equal(created, output.Values[9]);
        Assert.Equal(modified, output.Values[10]);
        Assert.Null(output.Values[11]);

        var absent = new FullRow<Guid>();
        absent.Read(FullValues(Guid.CreateVersion7()));
        Assert.Null(absent.CreatedById);
    }

    [Fact]
    public void NullDeletedAtReadsAsNullAndWritesNull()
    {
        var row = new FullRow<int>();
        row.Read(FullValues(1).Set(4, null));
        Assert.Null(row.DeletedAt);

        var output = new FakeRow();
        row.Write(output, changedOnly: false);
        Assert.Null(output.Values[4]);
        Assert.Contains(4, output.WrittenSlots);
    }

    [Fact]
    public void AbsentSlotsAreSkippedOnRead()
    {
        var row = new FullRow<long> { OwnVersion = 3 };
        row.Read(new FakeRow().Set(0, 9L).Absent(1, 2, 3, 4, 5));
        Assert.Equal(9L, row.Id);
        Assert.Equal(3L, row.Version);
        Assert.Equal(default, row.CreatedAt);
    }

    [Fact]
    public void AbsentIdSlotIsSkipped()
    {
        var row = new LiteRow<int>();
        row.Read(new FakeRow().Absent(0));
        Assert.Equal(0, row.Id);
    }

    // ---- writing changed slots only ----

    [Fact]
    public void ChangedOnlyWritesOnlyChangedSlotsInSlotOrder()
    {
        var row = new FullRow<Guid>();
        row.Read(FullValues(Guid.CreateVersion7()));
        row.SpoBeginLoading();
        row.SpoEndLoading();

        row.OwnVersion = 8;
        row.OwnIsDeleted = false;

        var output = new FakeRow();
        row.Write(output, changedOnly: true);
        Assert.Equal([3, 5], output.WrittenSlots);
        Assert.Equal(false, output.Values[3]);
        Assert.Equal(8L, output.Values[5]);
    }

    [Fact]
    public void ChangedOnlyWritesNothingForCleanObject()
    {
        var row = new FullRow<string>();
        row.Read(FullValues("k"));
        var output = new FakeRow();
        row.Write(output, changedOnly: true);
        Assert.Empty(output.WrittenSlots);
    }

    [Fact]
    public void ChangedOnlyWritesNewIdOfNewObject()
    {
        var row = new LiteRow<int> { Id = 5 };
        var output = new FakeRow();
        row.Write(output, changedOnly: true);
        Assert.Equal([0], output.WrittenSlots);
    }

    // ---- reading leaves the object clean ----

    [Fact]
    public void ReadingSetsNoChangeBitAndRaisesNoEvent()
    {
        var row = new FullRow<Guid>();
        var raised = false;
        row.PropertyChanged += (_, _) => raised = true;
        row.Read(FullValues(Guid.CreateVersion7()));

        Assert.False(row.SpoHasChanges);
        for (var slot = 0; slot <= 5; slot++)
            Assert.False(row.SpoIsChanged(slot));
        Assert.False(raised);
    }

    // ---- NULL in NOT NULL: the reader throws, ReadBase lets it through ----

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(5)]
    public void NullInNotNullSlotThrowsTheReadersExceptionAndLeavesObjectClean(int slot)
    {
        var row = new FullRow<Guid>();
        var values = FullValues(Guid.CreateVersion7()).Set(slot, null);

        var error = Assert.Throws<SpoValueException>(() => row.Read(values));
        Assert.Equal("SPO1075", error.Code);
        Assert.Equal($"column_{slot}", error.Column);
        Assert.False(row.SpoHasChanges);
    }

    [Fact]
    public void NullIdOnLiteObjectThrowsTheReadersException()
    {
        var row = new LiteRow<string>();
        Assert.Equal("SPO1075", Assert.Throws<SpoValueException>(() => row.Read(new FakeRow().Set(0, null))).Code);
        Assert.False(row.SpoHasChanges);
    }
}
