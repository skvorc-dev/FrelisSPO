using Frelis.SPO.Abstractions.Entities;

namespace Frelis.SPO.Core.ObjectSpace;

/// <summary>One change of a save whose outcome is unknown.</summary>
/// <remarks>It names the entity and its key only; it never carries property values.</remarks>
/// <param name="Entity">The entity's CLR name.</param>
/// <param name="Key">The entity's complete key.</param>
/// <param name="Operation">What the save did to it.</param>
public readonly record struct SpoChangeSummary(string Entity, SpoKeyValue Key, SpoChangeOperation Operation);
