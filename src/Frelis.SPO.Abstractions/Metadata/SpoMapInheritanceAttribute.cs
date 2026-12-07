namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>
/// Says how a persistent class that derives from another <c>[SpoEntity]</c> class is stored (D-84, card P1.F2b.1). Required on every such class:
/// there is no default.
/// </summary>
/// <remarks>
/// The value is read at compile time and carried on <c>EntityMetadata.Hierarchy</c>. Experimental (D-64): inheritance mapping is declared by this
/// build and stored from card P1.F2b.2.
/// </remarks>
/// <param name="mode">Where the class's fields are stored.</param>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class SpoMapInheritanceAttribute(SpoInheritance mode) : Attribute
{
    /// <summary>Where the class's fields are stored.</summary>
    public SpoInheritance Mode { get; } = mode;
}
