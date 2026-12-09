namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>Marks a persistent property whose column the database fills: a default, a computed column or a trigger (D-118 (1), D-135).</summary>
/// <remarks>
/// <para>
/// Declare a get-only property with <c>[SpoField]</c> whose getter calls <c>GetPropertyValue(nameof(Property), ref backingField)</c>.
/// FrankenSPO always leaves the column to the database. After the statement that
/// wrote the row it reads the column back with a <c>SELECT</c> by key in the same transaction, so a value an <c>AFTER</c> trigger set is
/// the one the object gets; that is one more round trip per written row of such a class, and its rows are written one by one. A column the
/// context may not read is not read back and stays unloaded.
/// </para>
/// <para>
/// FrankenSPO declares the column plainly in a created schema; the default or computed expression is the application's own DDL. Not
/// allowed on <c>Id</c>, a reference, a sequential, delayed or protected property, or a complex value type. Experimental (D-64).
/// </para>
/// </remarks>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = false)]
public sealed class SpoDatabaseValueAttribute : Attribute
{
    /// <summary>Creates the attribute.</summary>
    /// <param name="on">When the database fills the column.</param>
    public SpoDatabaseValueAttribute(SpoDatabaseValueOn on) => On = on;

    /// <summary>When the database fills the column.</summary>
    public SpoDatabaseValueOn On { get; }
}
