namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>Marks a get-only, expression-bodied property that is calculated from stored properties of the same class and can be used in a query (D-83).</summary>
/// <remarks>
/// <para>The property is written in ordinary C# and runs as written in memory. The generator reads its expression and builds the equivalent expression tree,
/// which a query uses where the property appears, so the same condition is evaluated by the database and, in memory, by the body. An alias is never stored,
/// has no column and is not tracked; a change of one of its inputs raises <c>PropertyChanged</c> for the alias too.</para>
/// <para>First subset (card P1.F5e.2a): the property type is <see cref="bool"/>; the body is built from the stored scalar properties of the class and of the classes it derives from (card P1.F5e.5; not
/// protected, not delayed, not references), literals, comparisons of a property with a literal or another property (enums with <c>==</c> and <c>!=</c> only),
/// <c>&amp;&amp;</c>, <c>||</c> and <c>!</c>. Anything else is a build error, never a calculation on the client. Arithmetic and value aliases come later.
/// An alias is used in <c>Where</c> and in the other places that take a condition; sorting, grouping and projecting by an alias is refused in this version.
/// Experimental (D-64).</para>
/// </remarks>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = false)]
public sealed class SpoAliasAttribute : Attribute
{
}
