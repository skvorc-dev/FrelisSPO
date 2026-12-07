namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>Declares an index on the table of an entity class (D-130).</summary>
/// <remarks>
/// <para>The index is part of the model: created with the schema, created by a migration, and required by <c>CheckOnly</c> by name
/// and shape. Several attributes declare several indexes. The values are read at compile time, never by reflection at run time.</para>
/// <para>A name is a persistent property of the class or of its base classes: a field, a reference (its column) or an inherited
/// system property such as <c>CreatedAt</c>. The order of the names is the order of the columns.</para>
/// <para>A member of a complex value type is named by its path as a string, <c>"ShipTo.City"</c> (the property, a dot, the member); the
/// generator checks both names. It is the column of that member in the owner's table.</para>
/// <para>With soft delete a unique index also covers soft-deleted rows, so a soft-deleted row keeps its values taken; choose
/// <see cref="SpoIndexCondition.NotDeleted"/> to let a new row reuse them. A violation of a unique index is
/// <c>SpoUniqueViolationException</c>, which names the index and its columns, never a value.</para>
/// <para>It declares no descending column, no expression, no included column and no full-text index. Experimental (D-64).</para>
/// </remarks>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
public sealed class SpoIndexAttribute : Attribute
{
    /// <summary>Declares an index on the columns of the named properties.</summary>
    /// <param name="properties">The names of persistent properties, in column order; at least one, each once. Use <c>nameof</c>.</param>
    public SpoIndexAttribute(params string[] properties) => Properties = properties ?? [];

    /// <summary>The names of the indexed properties, in column order.</summary>
    public IReadOnlyList<string> Properties { get; }

    /// <summary>Whether two covered rows may not have the same values. False by default.</summary>
    public bool Unique { get; set; }

    /// <summary>
    /// The index name in the database, or null for the name of the convention: <c>ix_&lt;table&gt;_&lt;columns&gt;</c>, or
    /// <c>ux_&lt;table&gt;_&lt;columns&gt;</c> for a unique index, shortened at the database's name limit.
    /// </summary>
    /// <remarks>
    /// A name of its own is used as written, also under an application table prefix, and must be unique in the database schema. It
    /// is validated as an identifier when the model is activated (SPO1003).
    /// </remarks>
    public string? Name { get; set; }

    /// <summary>The rows the index covers. Every row by default.</summary>
    public SpoIndexCondition Condition { get; set; }
}
