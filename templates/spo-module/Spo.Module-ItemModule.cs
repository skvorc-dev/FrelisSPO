using System.Collections.Generic;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;

public sealed class Spo_Module_ItemModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [];
}
