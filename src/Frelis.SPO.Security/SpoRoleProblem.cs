using Frelis.SPO.Abstractions.Metadata;

namespace Frelis.SPO.Security;

/// <summary>A stored grant that cannot be used. No stored criteria are disclosed.</summary>
/// <param name="Kind">Why the grant cannot be used.</param>
/// <param name="Entity">The entity, if the row names one.</param>
/// <param name="FieldNumber">The stored field number, if any.</param>
/// <param name="Operation">The named operation, if any.</param>
public sealed record SpoRoleProblem(SpoRuleProblemKind Kind, EntityId? Entity = null, int? FieldNumber = null, string? Operation = null);
