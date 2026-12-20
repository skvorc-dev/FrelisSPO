using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;

namespace Example.Sales_Order;

public sealed class NotesModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [Note.SpoMetadata];
}
