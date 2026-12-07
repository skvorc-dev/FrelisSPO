namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>
/// Marks a <c>partial</c> class as a non-persistent object: it behaves like an entity (an <c>Id</c>, change tracking, hooks, notifications)
/// but is never stored (D-82, card P1.F5b.4).
/// </summary>
/// <remarks>
/// <para>
/// Use it instead of <c>[SpoEntity]</c>, on a class that derives directly from one of the three base classes (usually
/// <c>SPOLiteObject&lt;TKey&gt;</c>). The generator emits the same metadata, factory and tracked setters as for an entity, but the model
/// creates no table, no index, no migration and no snapshot entry for the class. Numbered <c>[SpoField]</c> properties are still needed:
/// they are the tracking slots.
/// </para>
/// <para>
/// A non-persistent class cannot carry <c>[SpoSoftDelete]</c>, <c>[SpoVersioning]</c>, <c>[SpoMapInheritance]</c>, <c>[SpoIndex]</c> or
/// <c>[SpoSequential]</c>, cannot take part in an inheritance chain with a persistent class, and no persistent class may hold a reference
/// or a collection to it. <c>Query&lt;T&gt;</c> on it is a typed error unless the application registered a source for it (<c>SpoModelBuilder.AddNonPersistentSource</c>, card P1.F5b.11).
/// Experimental (D-64). Not inherited.
/// </para>
/// </remarks>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class SpoNonPersistentAttribute : Attribute
{
}
