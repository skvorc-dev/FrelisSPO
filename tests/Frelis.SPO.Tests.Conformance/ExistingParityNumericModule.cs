using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>Registers the model for an unconstrained numeric catalog column.</summary>
public sealed class ExistingParityNumericModule : ISpoModule
{
    /// <summary>The mapped entities.</summary>
    public IEnumerable<EntityMetadata> Entities => [ExistingParityNumeric.SpoMetadata];
}
