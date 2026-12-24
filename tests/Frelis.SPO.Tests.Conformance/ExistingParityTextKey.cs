using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>A legacy entity whose string key can be kept in a padded column.</summary>
[SpoMaxLength(8)]
[SpoEntity("184b7591-1265-4dd5-99db-2b2cee6c6a02")]
public sealed partial class ExistingParityTextKey : SPOLiteObject<string>
{
    /// <summary>A stored value changed by the external writer.</summary>
    [SpoField(1)] public int Count { get => field; set => SetPropertyValue(nameof(Count), ref field, value); }
}
