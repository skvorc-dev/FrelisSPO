using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;

namespace SpoExample.Module;

/// <summary>Exposed read-only: a client can list and read products, never change them.</summary>
/// <remarks>The short alternative to the hand-written style is a <c>partial</c> property, which the source generator completes with the same tracking.</remarks>
[SpoEntity("01a9c000-5e00-7a10-8b00-0000000000a1")]
public partial class Product : SPOLiteObject<Guid>
{
    private string name = "";

    [SpoField(1)]
    public string Name
    {
        get => name;
        set => SetPropertyValue(nameof(Name), ref name, value);
    }

    // Without a backing field: the object keeps the value; read it with GetPropertyValue, write it with SetPropertyValue.
    [SpoField(2)]
    public decimal Price
    {
        get => GetPropertyValue<decimal>(nameof(Price));
        set => SetPropertyValue(nameof(Price), value);
    }
}
