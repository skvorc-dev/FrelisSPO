namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>
/// Marks a <c>partial</c> class or record as the result of a raw SQL read (<c>SqlQuery&lt;T&gt;</c>, D-136, card P1.F21.2; experimental, D-64).
/// The generator emits a typed reader without reflection.
/// </summary>
/// <remarks>
/// Members are matched to the columns of the statement by <b>name</b>, case-insensitively, without the naming convention: the application writes
/// the column aliases. The members are the parameters of the primary constructor (a record) or of the single public constructor, or else the
/// public settable (<c>set</c> or <c>init</c>) properties of a type with a public parameterless constructor. A member without a column and a column
/// without a member are typed errors that name the member or the column, never a value. A member type is a scalar an entity field may have
/// (<c>bool, int, long, double, decimal, string, Guid, DateTime, DateTimeOffset, DateOnly, TimeOnly, byte[]</c>), nullable or not; a NULL for a
/// member that is not nullable is a typed error. The type must not be nested, generic or abstract, and is never an entity.
/// </remarks>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class SpoSqlResultAttribute : Attribute
{
}
