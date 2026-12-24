using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>A pair of required and optional fields for each logical type in the existing-column matrix.</summary>
[SpoEntity("184b7591-1265-4dd5-99db-2b2cee6c6a01")]
public sealed partial class ExistingParityRow : SPOLiteObject<int>
{
    /// <summary>A required integer.</summary>
    [SpoField(1)] public int Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }
    /// <summary>An optional integer.</summary>
    [SpoField(2)] public int? MaybeNumber { get => field; set => SetPropertyValue(nameof(MaybeNumber), ref field, value); }
    /// <summary>A required long integer.</summary>
    [SpoField(3)] public long Wide { get => field; set => SetPropertyValue(nameof(Wide), ref field, value); }
    /// <summary>An optional long integer.</summary>
    [SpoField(4)] public long? MaybeWide { get => field; set => SetPropertyValue(nameof(MaybeWide), ref field, value); }
    /// <summary>A required Boolean.</summary>
    [SpoField(5)] public bool Flag { get => field; set => SetPropertyValue(nameof(Flag), ref field, value); }
    /// <summary>An optional Boolean.</summary>
    [SpoField(6)] public bool? MaybeFlag { get => field; set => SetPropertyValue(nameof(MaybeFlag), ref field, value); }
    /// <summary>Required text.</summary>
    [SpoField(7)] public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = "";
    /// <summary>Optional text.</summary>
    [SpoField(8)] public string? MaybeLabel { get => field; set => SetPropertyValue(nameof(MaybeLabel), ref field, value); }
    /// <summary>A required UTC timestamp.</summary>
    [SpoField(9)] public DateTime Stamp { get => field; set => SetPropertyValue(nameof(Stamp), ref field, value); }
    /// <summary>An optional UTC timestamp.</summary>
    [SpoField(10)] public DateTime? MaybeStamp { get => field; set => SetPropertyValue(nameof(MaybeStamp), ref field, value); }
    /// <summary>A required decimal.</summary>
    [SpoField(11), SpoPrecision(12, 2)] public decimal Amount { get => field; set => SetPropertyValue(nameof(Amount), ref field, value); }
    /// <summary>An optional decimal.</summary>
    [SpoField(12), SpoPrecision(12, 2)] public decimal? MaybeAmount { get => field; set => SetPropertyValue(nameof(MaybeAmount), ref field, value); }
    /// <summary>A required GUID.</summary>
    [SpoField(13)] public Guid Token { get => field; set => SetPropertyValue(nameof(Token), ref field, value); }
    /// <summary>An optional GUID.</summary>
    [SpoField(14)] public Guid? MaybeToken { get => field; set => SetPropertyValue(nameof(MaybeToken), ref field, value); }
    /// <summary>A wider destination for a bulk copy.</summary>
    [SpoField(15)] public int Copy { get => field; set => SetPropertyValue(nameof(Copy), ref field, value); }
}
