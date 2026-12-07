using Frelis.SPO.Abstractions.Metadata;

namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>
/// Decides per entity type, field and operation whether the execution context may read or write a persistent field (field access, D-88,
/// card P1.F10.9; experimental, D-64).
/// </summary>
/// <remarks>
/// <para>
/// Registered with <c>SpoDataLayerOptions.UseFieldAccess</c>; with several, every one has to grant. It is asked with
/// <see cref="SpoOperation.Read"/> for a read and <see cref="SpoOperation.Update"/> for any write of the field (an insert or an update);
/// <see cref="SpoOperation.Delete"/> is never asked. The answers are kept per ObjectSpace and entity type, so a field access must answer
/// the same for the same context and should be cheap; it must not call the ObjectSpace.
/// </para>
/// <para>
/// A field not granted for read is left out of every select list: reading the property of a loaded object throws
/// <c>SpoFieldNotGrantedException</c> (<c>SPO1169</c>), never a default value, and a query that filters, sorts, groups, aggregates or
/// projects over it is refused the same way before it runs. A field not granted for write fails the commit that changes it with
/// <c>SpoAccessDeniedException</c> (<c>SPO1168</c>, reason <c>spo.field-not-granted</c>) before any statement. The key, the version
/// and the system fields of the base classes are always granted; a field access that denies one of them is an error (<c>SPO1170</c>).
/// A system ObjectSpace does not ask the field accesses, except for a data-subject export, which asks them with the system context and never selects a field denied for <see cref="SpoOperation.Read"/>. A field of a new object is not masked: the object holds only what its code set.
/// </para>
/// </remarks>
public interface ISpoFieldAccess
{
    /// <summary>Whether <paramref name="context"/> may read or write <paramref name="field"/> of <paramref name="type"/>.</summary>
    /// <param name="type">The entity type.</param>
    /// <param name="field">The persistent field of the type.</param>
    /// <param name="operation"><see cref="SpoOperation.Read"/> for reads, <see cref="SpoOperation.Update"/> for writes.</param>
    /// <param name="context">The ObjectSpace's execution context.</param>
    /// <returns><see cref="SpoFieldGrant.Granted"/> or <see cref="SpoFieldGrant.Denied"/>.</returns>
    SpoFieldGrant Grant(EntityMetadata type, PropertyMetadata field, SpoOperation operation, ISpoExecutionContext context);
}
