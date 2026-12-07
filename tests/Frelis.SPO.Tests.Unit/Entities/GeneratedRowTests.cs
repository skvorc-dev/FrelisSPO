using System.Globalization;
using System.Reflection;
using Frelis.SPO.Abstractions.Data;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Entities;

#pragma warning disable SPO0047 // These tests exercise the object on its own, without an ObjectSpace: every 'new' on an entity class here is on purpose.

/// <summary>The setters and row code the generator writes, run for real (P1.F2.5, D-76, D-106, D-107, D-110).</summary>
public sealed class GeneratedRowTests
{
    // StyledItem: own field numbers 1..7 take slots 12..18 in field-number order.
    private const int CodeSlot = 12;
    private const int CountSlot = 13;
    private const int PriceSlot = 14;
    private const int ShadeSlot = 15;
    private const int NameSlot = 16;
    private const int PhotoSlot = 17;
    private const int DaySlot = 18;

    private static StyledItemProbe Loaded(FakeRow row)
    {
        var item = new StyledItemProbe();
        item.SpoBeginLoading();
        item.Read(row);
        item.SpoEndLoading();
        return item;
    }

    private static FakeRow FullRow() => new FakeRow()
        .Set(0, Guid.CreateVersion7()).Set(1, DateTime.UnixEpoch).Set(2, DateTime.UnixEpoch).Set(3, false).Set(4, null).Set(5, 1L)
        .Set(CodeSlot, "C-1").Set(CountSlot, 3).Set(PriceSlot, 9.50m).Set(ShadeSlot, RowShade.Blue).Set(NameSlot, "Ann")
        .Set(PhotoSlot, new byte[] { 1, 2 }).Set(DaySlot, new DateOnly(2026, 11, 9));

    [Fact]
    public void OwnFieldsOfAFullClassTakeSlotsFromTwelveInFieldNumberOrder()
    {
        var item = new StyledItemProbe();

        Assert.Equal(
            [CodeSlot, CountSlot, PriceSlot, ShadeSlot, NameSlot, PhotoSlot, DaySlot],
            new[] { "Code", "Count", "Price", "Shade", "Name", "Photo", "Day" }.Select(item.Slot));
        Assert.Equal(19, StyledItemProbe.SlotEnd);
        Assert.Equal(0, item.Slot("Id"));
        Assert.Equal(5, item.Slot("Version"));
        Assert.Equal(-1, item.Slot("Unknown"));
    }

    [Fact]
    public void OwnFieldsOfALiteClassTakeSlotsFromOne()
    {
        var label = new LiteLabelProbe();

        Assert.Equal(1, label.Slot(nameof(LiteLabel.Text)));
        Assert.Equal(2, label.Slot(nameof(LiteLabel.Size)));
        Assert.Equal(3, LiteLabelProbe.SlotEnd);
        Assert.Equal(0, label.Slot("Id"));
        Assert.Equal(-1, label.Slot("CreatedAt"));
    }

    [Theory]
    [InlineData(nameof(StyledItem.Name), NameSlot)] // generated partial
    [InlineData(nameof(StyledItem.Code), CodeSlot)] // backing field
    [InlineData(nameof(StyledItem.Count), CountSlot)] // value store
    [InlineData(nameof(StyledItem.Price), PriceSlot)] // field keyword
    [InlineData(nameof(StyledItem.Shade), ShadeSlot)]
    [InlineData(nameof(StyledItem.Photo), PhotoSlot)]
    [InlineData(nameof(StyledItem.Day), DaySlot)]
    public void EverySetterStyleTracksARealChangeInItsSlot(string property, int slot)
    {
        var item = Loaded(FullRow());
        var changed = new List<string?>();
        item.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        Change(item, property);

        Assert.True(item.SpoIsChanged(slot));
        Assert.Equal([property], changed);
        Assert.NotNull(item.SpoOldValue(slot));
    }

    [Fact]
    public void AGeneratedSetterIgnoresAnEqualValue()
    {
        var item = Loaded(FullRow());

        item.Name = "Ann";
        item.Photo = [1, 2];

        Assert.False(item.SpoHasChanges);
    }

    [Fact]
    public void ReadOwnFillsEveryStyleWithoutChangeBitsOrEvents()
    {
        var events = 0;
        var item = new StyledItemProbe();
        item.PropertyChanged += (_, _) => events++;
        item.SpoBeginLoading();
        item.Read(FullRow());
        item.SpoEndLoading();

        Assert.Equal("C-1", item.Code);
        Assert.Equal(3, item.Count);
        Assert.Equal(9.50m, item.Price);
        Assert.Equal(RowShade.Blue, item.Shade);
        Assert.Equal("Ann", item.Name);
        Assert.Equal(new byte[] { 1, 2 }, item.Photo);
        Assert.Equal(new DateOnly(2026, 11, 9), item.Day);
        Assert.Equal(1L, item.Version); // ReadBase ran first
        Assert.False(item.SpoHasChanges);
        Assert.Equal(0, events);
    }

    [Fact]
    public void ReadOwnReadsNullIntoNullableFieldsAndSkipsAbsentSlots()
    {
        var item = new StyledItemProbe { Name = "kept" };
        var row = FullRow().Set(CountSlot, null).Set(ShadeSlot, null).Set(PhotoSlot, null).Absent(NameSlot);

        item.SpoBeginLoading();
        item.Read(row);
        item.SpoEndLoading();

        Assert.Null(item.Count);
        Assert.Null(item.Shade);
        Assert.Null(item.Photo);
        Assert.Equal("kept", item.Name);
    }

    [Fact]
    public void WriteOwnWritesEverySlotInSlotOrderForAnInsert()
    {
        var item = Loaded(FullRow());
        var row = new FakeRow();

        item.Write(row, changedOnly: false);

        Assert.Equal([0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, CodeSlot, CountSlot, PriceSlot, ShadeSlot, NameSlot, PhotoSlot, DaySlot], row.WrittenSlots);
        Assert.Equal("C-1", row.Values[CodeSlot]);
        Assert.Equal(3, row.Values[CountSlot]);
        Assert.Equal(9.50m, row.Values[PriceSlot]);
        Assert.Equal(RowShade.Blue, row.Values[ShadeSlot]);
        Assert.Equal("Ann", row.Values[NameSlot]);
        Assert.Equal(new DateOnly(2026, 11, 9), row.Values[DaySlot]);
    }

    [Fact]
    public void WriteOwnWritesOnlyChangedSlotsForAnUpdate()
    {
        var item = Loaded(FullRow());
        item.Photo = null;
        item.Code = "C-2";
        var row = new FakeRow();

        item.Write(row, changedOnly: true);

        Assert.Equal([CodeSlot, PhotoSlot], row.WrittenSlots);
        Assert.Null(row.Values[PhotoSlot]);
    }

    [Fact]
    public void WriteOwnWritesNullForANonNullableStringThatWasNeverSet()
    {
        var row = new FakeRow();

        new StyledItemProbe().Write(row, changedOnly: false);

        Assert.Null(row.Values[NameSlot]);
    }

    [Fact]
    public void TheLiteRowRoundTrips()
    {
        var label = new LiteLabelProbe { Id = "L-1", Text = "x", Size = 4 };
        var row = new FakeRow();
        label.Write(row, changedOnly: false);

        var copy = new LiteLabelProbe();
        copy.SpoBeginLoading();
        copy.Read(row);
        copy.SpoEndLoading();

        Assert.Equal([0, 1, 2], row.WrittenSlots);
        Assert.Equal(("L-1", "x", 4), (copy.Id, copy.Text, copy.Size));
    }

    [Fact]
    public void ReadKeyReadsTheKeyAndTheSoftDeleteFlagOnAFullClass()
    {
        var id = Guid.CreateVersion7();

        var key = ReadKey(typeof(StyledItem), new FakeRow().Set(0, id).Set(3, true), out var isDeleted);

        Assert.Equal(id, key);
        Assert.True(isDeleted);
        Assert.Equal(id, ReadKey(typeof(StyledItem), new FakeRow().Set(0, id).Absent(3), out isDeleted));
        Assert.False(isDeleted);
    }

    [Fact]
    public void ReadKeyReadsOnlyTheKeyOnALiteClass()
    {
        Assert.Equal("L-1", ReadKey(typeof(LiteLabel), new FakeRow().Set(0, "L-1"), out var labelDeleted));
        Assert.Equal(7L, ReadKey(typeof(SealedTag), new FakeRow().Set(0, 7L), out var tagDeleted));
        Assert.False(labelDeleted || tagDeleted);
    }

    // ---- reference setters (D-110) ----

    [Fact]
    public void LinkingFillsAnEmptyGuidIdWithoutMarkingItChangedAndFixesIt()
    {
        var item = new StyledItem();
        var source = new LinkSource { Item = item };

        Assert.NotEqual(Guid.Empty, item.Id);
        Assert.Equal(7, item.Id.Version);
        Assert.Equal(item.Id, source.ItemId);
        Assert.True(item.SpoIsLinked);
        Assert.False(item.SpoIsChanged(0));
        var ex = Assert.Throws<SpoObjectStateException>(() => item.OwnId = Guid.CreateVersion7());
        Assert.Equal(SpoObjectStateException.IdLinked, ex.Code);
    }

    [Fact]
    public void LinkingKeepsAGuidIdThatIsSet()
    {
        var id = Guid.CreateVersion7();
        var item = new StyledItem { OwnId = id };

        var source = new LinkSource { Item = item };

        Assert.Equal(id, source.ItemId);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void LinkingToAnEmptyStringIdIsATypedError(string? id)
    {
        var label = new LiteLabel { Id = id! };
        var source = new LinkSource();

        var ex = Assert.Throws<SpoObjectStateException>(() => source.Label = label);

        Assert.Equal(SpoObjectStateException.LinkWithoutId, ex.Code);
        Assert.Equal("SPO1076", ex.Code);
        Assert.Equal(nameof(LiteLabel), ex.Entity);
        Assert.False(label.SpoIsLinked);
        Assert.Null(source.LabelId);
        label.Id = "now-set"; // still unlinked, so the Id may be set
    }

    [Fact]
    public void LinkingToAStringIdFixesIt()
    {
        var label = new LiteLabel { Id = "L-1" };

        var source = new LinkSource { Label = label };

        Assert.Equal("L-1", source.LabelId);
        Assert.Throws<SpoObjectStateException>(() => label.Id = "L-2");
    }

    [Fact]
    public void LinkingToALongIdOfZeroIsAcceptedAndFixesIt()
    {
        var tag = new SealedTag { Value = "t" };

        var source = new LinkSource { Tag = tag };

        Assert.Equal(0L, source.TagId);
        Assert.Throws<SpoObjectStateException>(() => tag.Id = 5);
    }

    [Fact]
    public void ClearingAnOptionalReferenceLinksNothing()
    {
        var source = new LinkSource { Label = null };

        Assert.Null(source.LabelId);
    }

    [Fact]
    public void TheForeignKeyCopiedByAReferenceSetterIsTracked()
    {
        var source = new LinkSource();
        source.SpoAcceptChanges();

        source.Label = new LiteLabel { Id = "L-1" };

        Assert.True(source.SpoIsChanged(2));
    }

    [Theory]
    [InlineData("de-DE", "Ein anderes Objekt kann nicht mit diesem 'LiteLabel'-Objekt verknüpft werden")]
    [InlineData("hr-HR", "Drugi objekt ne može se povezati s ovim objektom 'LiteLabel'")]
    [InlineData("es-ES", "No se puede vincular otro objeto a este objeto 'LiteLabel'")]
    [InlineData("en-US", "Another object cannot be linked to this 'LiteLabel' object")]
    public void TheLinkErrorIsLocalised(string culture, string expected)
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = new CultureInfo(culture);
            var ex = Assert.Throws<SpoObjectStateException>(() => new LinkSource { Label = new LiteLabel() });
            Assert.StartsWith(expected, ex.Message, StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    private static void Change(StyledItem item, string property)
    {
        switch (property)
        {
            case nameof(StyledItem.Name): item.Name = "Bob"; break;
            case nameof(StyledItem.Code): item.Code = "C-2"; break;
            case nameof(StyledItem.Count): item.Count = 4; break;
            case nameof(StyledItem.Price): item.Price = 1m; break;
            case nameof(StyledItem.Shade): item.Shade = RowShade.Red; break;
            case nameof(StyledItem.Photo): item.Photo = [3]; break;
            default: item.ChangeDay(new DateOnly(2027, 1, 1)); break;
        }
    }

    // ReadKey is private until Core binds it through generated metadata (P1.F2.9); the test reaches it by reflection.
    private static object ReadKey(Type entity, ISpoRowReader reader, out bool isDeleted)
    {
        var method = entity.GetMethod("ReadKey", BindingFlags.NonPublic | BindingFlags.Static)!;
        object?[] arguments = [reader, null];
        var key = method.Invoke(null, arguments)!;
        isDeleted = (bool)arguments[1]!;
        return key;
    }
}
