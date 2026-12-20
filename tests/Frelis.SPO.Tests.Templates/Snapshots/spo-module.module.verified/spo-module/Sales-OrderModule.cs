using System.Collections.Generic;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;

public sealed class Sales_OrderModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [];
}
