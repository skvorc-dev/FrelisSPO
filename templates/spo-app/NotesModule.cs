using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;

namespace Spo.Starter_App;

public sealed class NotesModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [Note.SpoMetadata];
}
