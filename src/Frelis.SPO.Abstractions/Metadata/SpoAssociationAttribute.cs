namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>Declares one end of an association on a <c>partial</c> property; the two ends are paired by <see cref="Name"/> (D-83).</summary>
/// <remarks>
/// <para>
/// On a property whose type is an entity class it declares a <b>reference</b>: the property also carries <see cref="SpoFieldAttribute"/>
/// and is itself the stored field, one column that holds the target's <c>Id</c>. On a property of type <c>SpoCollection&lt;T&gt;</c>
/// it declares a <b>collection</b>: a get-only property without a column, the other end of a reference with the same name on
/// <c>T</c>, or of a collection with the same name on <c>T</c> (many-to-many).
/// </para>
/// <para>
/// A reference without a collection is allowed. A collection needs its other end. The source generator implements the property and
/// checks the pair inside one project; the model checks pairs across projects when it is activated. Experimental (D-64).
/// </para>
/// </remarks>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = false)]
public sealed class SpoAssociationAttribute : Attribute
{
    /// <summary>Creates the attribute.</summary>
    /// <param name="name">The association name, the same on both ends and unique in the model, for example <c>"Customer-Orders"</c>.</param>
    public SpoAssociationAttribute(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        Name = name;
    }

    /// <summary>The association name, as written.</summary>
    public string Name { get; }

    /// <summary>Whether at most one row refers to a given target, which makes a reference one-to-one. Only on a reference (SPO0051).</summary>
    /// <remarks>FrankenSPO does not check an existing database for a unique constraint.</remarks>
    public bool Unique { get; set; }

    /// <summary>Whether a reference gets the default non-unique index on its key column (default true). Set false to opt out; only on a non-unique reference (SPO0094).</summary>
    /// <remarks>
    /// The index serves the lists of children of a parent and the checks before a delete. It is also left out when a declared
    /// <see cref="SpoIndexAttribute"/> without a condition already starts with the reference's columns.
    /// </remarks>
    public bool Index { get; set; } = true;

    /// <summary>Whether a stored reference gets a database foreign-key constraint. The default is true.</summary>
    /// <remarks>Set false on the reference when adopting a table that permits orphan rows.</remarks>
    public bool ForeignKey { get; set; } = true;
}
