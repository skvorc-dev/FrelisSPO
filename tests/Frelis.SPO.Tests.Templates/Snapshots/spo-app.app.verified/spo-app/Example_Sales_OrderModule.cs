using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;

namespace Example.Sales_Order;

public sealed class Example_Sales_OrderModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [TextNote.SpoMetadata];
}
