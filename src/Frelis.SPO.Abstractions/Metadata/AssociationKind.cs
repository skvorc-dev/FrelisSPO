namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>The kind of an association end (D-83).</summary>
public enum AssociationKind
{
    /// <summary>A reference to one target: the property is a stored field that holds the target's <c>Id</c> (<see cref="SpoAssociationAttribute"/> on an entity-typed property).</summary>
    Reference = 0,

    /// <summary>A collection of the objects on the other end (<see cref="SpoAssociationAttribute"/> on a <c>SpoCollection&lt;T&gt;</c> property).</summary>
    Collection = 1,
}
