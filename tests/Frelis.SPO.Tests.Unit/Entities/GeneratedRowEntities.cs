using Frelis.SPO.Abstractions.Data;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;

namespace Frelis.SPO.Tests.Unit.Entities;

// Entities whose setters and row code the generator writes (P1.F2.5): every property style on the full and the lite level.

public enum RowShade
{
    Red = 1,
    Blue = 2,
}

/// <summary>A full-level entity with every property style; field numbers are declared out of order on purpose.</summary>
[SpoEntity("7c2e4a10-5d3b-4e8f-9a61-2b0c8d4e7f01")]
public partial class StyledItem : SPOBaseObject
{
    // D-125: only the entity's own code sets this; the tests use it where an application would have its own method.
    public Guid OwnId { get => Id; set => Id = value; }

    private string code = "";

    [SpoField(5)] public partial string Name { get; set; }

    // Backing field passed to SetPropertyValue.
    [SpoField(1)] public string Code { get => code; set => SetPropertyValue(nameof(Code), ref code, value); }

    // No backing field: the object's value store.
    [SpoField(2)] public int? Count { get => GetPropertyValue<int?>(nameof(Count)); set => SetPropertyValue(nameof(Count), value); }

    // The C# 14 field keyword with the [CallerMemberName] form.
    [SpoField(3)] public decimal Price { get; set => SetPropertyValue(ref field, value); }

    [SpoField(4)] public partial RowShade? Shade { get; set; }

    [SpoField(6)] public partial byte[]? Photo { get; set; }

    [SpoField(7)] public partial DateOnly Day { get; private set; }

    public void ChangeDay(DateOnly day) => Day = day;
}

/// <summary>Reaches the generated protected members of <see cref="StyledItem"/>.</summary>
internal sealed class StyledItemProbe : StyledItem
{
    public static int SlotEnd => SpoSlotEnd;

    public int Slot(string name) => SlotOf(name);

    public void Read(ISpoRowReader reader) => ReadOwn(reader);

    public void Write(ISpoRowWriter writer, bool changedOnly) => WriteOwn(writer, changedOnly);
}

/// <summary>A lite-level entity with a string key: own slots start at 1.</summary>
[SpoEntity("7c2e4a10-5d3b-4e8f-9a61-2b0c8d4e7f02")]
public partial class LiteLabel : SPOLiteObject<string>
{
    [SpoField(2)] public partial int Size { get; set; }

    [SpoField(1)] public partial string? Text { get; set; }
}

internal sealed class LiteLabelProbe : LiteLabel
{
    public static int SlotEnd => SpoSlotEnd;

    public int Slot(string name) => SlotOf(name);

    public void Read(ISpoRowReader reader) => ReadOwn(reader);

    public void Write(ISpoRowWriter writer, bool changedOnly) => WriteOwn(writer, changedOnly);
}

/// <summary>A sealed entity: its generated row members are private, so only the setters are reachable.</summary>
[SpoEntity("7c2e4a10-5d3b-4e8f-9a61-2b0c8d4e7f03")]
public sealed partial class SealedTag : SPOLiteObject<long>
{
    [SpoField(1)] public partial string Value { get; set; }
}

/// <summary>References to targets with each key type (D-110 link rules).</summary>
[SpoEntity("7c2e4a10-5d3b-4e8f-9a61-2b0c8d4e7f04")]
public partial class LinkSource : SPOLiteObject<Guid>
{
    [SpoField(1), SpoAssociation("LinkSource-Item")] public partial StyledItem Item { get; set; }

    [SpoKeyOf(nameof(Item))] public partial Guid ItemId { get; }

    [SpoField(2), SpoAssociation("LinkSource-Label")] public partial LiteLabel? Label { get; set; }

    [SpoKeyOf(nameof(Label))] public partial string? LabelId { get; }

    [SpoField(3), SpoAssociation("LinkSource-Tag")] public partial SealedTag? Tag { get; set; }

    [SpoKeyOf(nameof(Tag))] public partial long? TagId { get; }
}
