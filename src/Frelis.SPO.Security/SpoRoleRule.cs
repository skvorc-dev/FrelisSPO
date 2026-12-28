using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Query;

namespace Frelis.SPO.Security;

/// <summary>An entity access grant in a role.</summary>
/// <param name="Entity">The entity or view.</param>
/// <param name="Operations">The granted operations.</param>
/// <param name="Criteria">The optional row filter.</param>
public sealed record SpoRoleRule(EntityId Entity, SpoOperations Operations, SpoFilter? Criteria);
