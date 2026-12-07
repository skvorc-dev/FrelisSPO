namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>
/// Marks an abstract class between a framework base class and the roots of an application's persistent classes: it holds shared fields, has no
/// table and is not queryable (D-84, card P1.F2b.1).
/// </summary>
/// <remarks>Experimental (D-64). It carries no entity ID and no <c>[SpoMapInheritance]</c>; its fields count in the hierarchy's field numbers.</remarks>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class SpoBaseClassAttribute : Attribute
{
}
