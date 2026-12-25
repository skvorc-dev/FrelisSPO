using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>Maps unconstrained decimal columns without adding a model precision or scale.</summary>
[SpoEntity("184b7591-1265-4dd5-99db-2b2cee6c6a04")]
public sealed partial class ExistingParityNumeric : SPOLiteObject<int>
{
    /// <summary>A required unconstrained decimal.</summary>
    [SpoField(1)] public decimal Amount { get => field; set => SetPropertyValue(nameof(Amount), ref field, value); }
    /// <summary>An optional unconstrained decimal.</summary>
    [SpoField(2)] public decimal? MaybeAmount { get => field; set => SetPropertyValue(nameof(MaybeAmount), ref field, value); }
}
