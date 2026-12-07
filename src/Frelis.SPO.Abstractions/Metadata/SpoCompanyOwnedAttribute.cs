namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>Marks an entity as company-owned (D-88, D-156): each of its rows belongs to one company of its tenant.</summary>
/// <remarks>
/// <para>
/// Experimental (D-64). Valid only in a model with company mode (<c>UseCompanyMode()</c> on the model builder); without it activation fails
/// (SPO1158). The table gets a hidden, non-null company column that
/// is never a property; the primary key stays ([tenant,] <c>Id</c>), so an <c>Id</c> is unique within its tenant whatever its company, and a
/// unique key ([tenant,] company, <c>Id</c>) is what references point at, so the database refuses a reference across companies.
/// </para>
/// <para>
/// What it does not allow: a class that is not company-owned must not reference a company-owned class, and a many-to-many association
/// must not join a company-owned class with one that is not (D-157). The generator reports both (SPO0069, SPO0070) when it sees both
/// classes; otherwise activation does (SPO1156, SPO1157). The value is read at compile time, never by reflection at runtime.
/// </para>
/// </remarks>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class SpoCompanyOwnedAttribute : Attribute
{
}
