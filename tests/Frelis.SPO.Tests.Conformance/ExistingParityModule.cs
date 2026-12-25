using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>Registers the entities used by the existing-column matrix.</summary>
public sealed class ExistingParityModule : ISpoModule
{
    /// <summary>The mapped entities.</summary>
    public IEnumerable<EntityMetadata> Entities => [ExistingParityRow.SpoMetadata];
}
