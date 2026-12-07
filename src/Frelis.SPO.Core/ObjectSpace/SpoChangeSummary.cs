using Frelis.SPO.Abstractions.Entities;

namespace Frelis.SPO.Core.ObjectSpace;

/// <summary>One change of a save whose outcome is unknown.</summary>
/// <remarks>It names the entity and its key only; it never carries property values.</remarks>
/// <param name="Entity">The entity's CLR name.</param>
/// <param name="Id">The entity's ID when its key is a single <see cref="Guid"/>; otherwise <see cref="Guid.Empty"/>.</param>
/// <param name="Operation">What the save did to it.</param>
public readonly record struct SpoChangeSummary(string Entity, Guid Id, SpoChangeOperation Operation)
{
    /// <summary>The entity's key (D-60); for a single <see cref="Guid"/> key it holds <see cref="Id"/>.</summary>
    public SpoKeyValue Key { get; init; } = SpoKeyValue.FromGuid(Id);

    internal static SpoChangeSummary Of(string entity, SpoKeyValue key, SpoChangeOperation operation) =>
        new(entity, KeyValues.GuidOf(key), operation) { Key = key };
}
