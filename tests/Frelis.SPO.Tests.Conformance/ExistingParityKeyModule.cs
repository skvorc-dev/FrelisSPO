using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>Registers the legacy primary key shapes and their reference holder.</summary>
public sealed class ExistingParityKeyModule : ISpoModule
{
    /// <summary>The mapped entities.</summary>
    public IEnumerable<EntityMetadata> Entities =>
        [ExistingGuidKey.SpoMetadata, ExistingIntKey.SpoMetadata, ExistingParityTextKey.SpoMetadata, ExistingParityReference.SpoMetadata];
}
