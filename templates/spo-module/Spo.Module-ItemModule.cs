using System.Collections.Generic;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;

#if (namespace != "")
namespace TemplateNamespace;

#endif
public sealed class Spo_Module_ItemModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [];
}
