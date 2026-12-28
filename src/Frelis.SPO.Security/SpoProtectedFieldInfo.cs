using Frelis.SPO.Abstractions.Metadata;

namespace Frelis.SPO.Security;

/// <summary>A stored field protection.</summary>
/// <param name="Entity">The entity of the stored protection.</param>
/// <param name="FieldNumber">The stored field number.</param>
/// <param name="Field">The CLR field name, or null when no such field exists in the model.</param>
public sealed record SpoProtectedFieldInfo(EntityId Entity, int FieldNumber, string? Field);
