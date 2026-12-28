using Frelis.SPO.Abstractions.Metadata;

namespace Frelis.SPO.Security;

/// <summary>A field grant in a role.</summary>
/// <param name="Entity">The entity that receives the grant.</param>
/// <param name="Field">The CLR field property name.</param>
/// <param name="Operations">The granted operations.</param>
public sealed record SpoRoleField(EntityId Entity, string Field, SpoOperations Operations);
