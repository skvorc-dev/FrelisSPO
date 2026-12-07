namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>Marks an association end whose other side belongs to this object: the children of a collection, or the target of a reference (D-83).</summary>
/// <remarks>
/// <para>
/// Only next to <see cref="SpoAssociationAttribute"/>. An owned object lives and dies with its owner: a commit that deletes the
/// owner deletes what it owns first (a soft delete where the owned class has soft delete, a real delete where it has none), a purge
/// of the owner purges it, and <c>Restore</c> of the owner restores the owned objects that were deleted together with it (the ones
/// whose <c>DeletedAt</c> equals the owner's). Each owned object gets its own <c>OnDeleting</c> and <c>OnDeleted</c>. The commit
/// loads the owned objects it needs itself, also in a model built with <c>UseExplicitLoading()</c>.
/// </para>
/// <para>
/// <c>Remove</c> on an aggregated collection deletes the child at the next commit; assigning the child's reference to another
/// owner moves it and deletes nothing. A child of a class without soft delete is gone for good when its owner is soft-deleted:
/// restoring the owner does not bring it back. Experimental (D-64).
/// </para>
/// </remarks>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = false)]
public sealed class SpoAggregatedAttribute : Attribute
{
}
