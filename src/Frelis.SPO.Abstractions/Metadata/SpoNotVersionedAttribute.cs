namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>Marks a persistent property whose change alone does not move the row version: a counter, a "last viewed" time (D-183, card P1.F5b.9).</summary>
/// <remarks>
/// <para>A commit whose update of an object touches only such properties neither checks the version of the row nor raises it, so it does not make another
/// writer's save fail, and another writer's earlier save does not make it fail. An update that also changes any other property checks and raises the version
/// as usual, and so does a delete, a soft delete and a restore. <c>ExecuteUpdate</c> that sets only such properties raises no version either.</para>
/// <para>The last writer wins: two writers that each add one to a counter they read lose one of the two. Add to a counter in the database with
/// <c>ExecuteUpdate</c> when every increment counts. The audit stamps (<c>ModifiedAt</c>, <c>ModifiedBy</c>) are still written. It has no effect on a class
/// without a version.</para>
/// <para>Allowed on a <see cref="SpoFieldAttribute"/> property that is stored in one column: not on <c>Id</c> or another system property (SPO0188), a
/// reference, a sequential number, a complex value type or a member of one, a property without <c>[SpoField]</c> or a <c>[SpoNonPersistent]</c> class
/// (SPO0189). Experimental (D-64).</para>
/// </remarks>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = false)]
public sealed class SpoNotVersionedAttribute : Attribute
{
}
