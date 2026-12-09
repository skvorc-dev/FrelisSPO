using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Core.Model;
using Frelis.SPO.MiddleTier;

namespace Frelis.SPO.Tests.MiddleTier.Client;

[SpoEntity("01a9b6c0-3f21-7c4d-8e5a-2b7d9f1c0b11")]
public partial class ClInvoice : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); } = "";
}

/// <summary>A versioned entity with a sequential number the server sets and a hook that rejects names starting with <c>reject</c>.</summary>
[SpoEntity("01a9b6c0-3f21-7c4d-8e5a-2b7d9f1c0b12")]
public partial class ClOrder : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2), SpoSequential] public long Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }

    protected override void OnSaving(SpoSavingContext save)
    {
        if (Name.StartsWith("reject", StringComparison.Ordinal))
            save.Reject("CL01", "Rejected by the test hook.", nameof(Name));
    }
}

/// <summary>In the model, but the server does not expose it.</summary>
[SpoEntity("01a9b6c0-3f21-7c4d-8e5a-2b7d9f1c0b13")]
public partial class ClHidden : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

/// <summary>A complex value type of three members (card P1.F26.21): its members travel as fields of their own, by packed number.</summary>
[SpoValueType]
public readonly record struct ClAddress(
    [property: SpoField(1)] string Street,
    [property: SpoField(2)] string City,
    [property: SpoField(3)] int? Zip);

/// <summary>An entity with a value type and a nullable one; a server hook rejects a city named <c>reject</c> at the value type property.</summary>
[SpoEntity("01a9b6c0-3f21-7c4d-8e5a-2b7d9f1c0b14")]
public partial class ClShipment : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2)] public ClAddress ShipTo { get => field; set => SetPropertyValue(nameof(ShipTo), ref field, value); }
    [SpoField(3)] public ClAddress? BillTo { get => field; set => SetPropertyValue(nameof(BillTo), ref field, value); }

    [SpoHook(SpoHookSide.Server)]
    protected override void OnSaving(SpoSavingContext save)
    {
        if (ShipTo.City == "reject")
            save.Reject("CL02", "Rejected by the test hook.", nameof(ShipTo));
    }
}

public enum ClKind { None = 0, Big = 7 }

/// <summary>One field of each wire type, for the typed cells of a projection (card P1.F26.18).</summary>
[SpoEntity("01a9b6c0-3f21-7c4d-8e5a-2b7d9f1c0b19")]
public partial class ClTyped : SPOLiteObject<Guid>
{
    [SpoField(1)] public int Count { get => field; set => SetPropertyValue(nameof(Count), ref field, value); }
    [SpoField(2)] public long Big { get => field; set => SetPropertyValue(nameof(Big), ref field, value); }
    [SpoField(3)] public decimal Price { get => field; set => SetPropertyValue(nameof(Price), ref field, value); }
    [SpoField(4)] public bool Flag { get => field; set => SetPropertyValue(nameof(Flag), ref field, value); }
    [SpoField(5)] public DateTime When { get => field; set => SetPropertyValue(nameof(When), ref field, value); }
    [SpoField(6)] public DateTimeOffset At { get => field; set => SetPropertyValue(nameof(At), ref field, value); }
    [SpoField(7)] public Guid Token { get => field; set => SetPropertyValue(nameof(Token), ref field, value); }
    [SpoField(8)] public ClKind Kind { get => field; set => SetPropertyValue(nameof(Kind), ref field, value); }
    [SpoField(9)] public int? Maybe { get => field; set => SetPropertyValue(nameof(Maybe), ref field, value); }
    [SpoField(10)] public string? Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); }
    [SpoField(11)] public double Ratio { get => field; set => SetPropertyValue(nameof(Ratio), ref field, value); }
}

public sealed class ClientModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [ClInvoice.SpoMetadata, ClOrder.SpoMetadata, ClHidden.SpoMetadata, ClShipment.SpoMetadata, ClTyped.SpoMetadata];
}

internal static class ClientModel
{
    public static SpoModelDefinition Definition() => new SpoModelBuilder().AddModule<ClientModule>().UseMiddleTierRequestLog().Define();
}
