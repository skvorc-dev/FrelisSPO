namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>
/// Marks an immutable type as a complex value type (D-118 (7), D-131, card P1.F2b.11): a group of columns of the entity that holds it, for
/// example an address. It has no <c>Id</c>, no table and no identity.
/// </summary>
/// <remarks>
/// The type is a <c>readonly record struct</c> or a <c>sealed record</c> class. Its persistent members carry <see cref="SpoFieldAttribute"/> with a
/// number from 1 to 999, unique within the value type and never reused. An entity declares a property of the type with a number of its own;
/// each member becomes one column named <c>&lt;property column&gt;_&lt;member column&gt;</c>. Members are scalar: no references, collections,
/// sequential or key members and no other value type in this version. Experimental (D-64): declared and stored from card P1.F2b.11, read and
/// written from card P1.F2b.12.
/// </remarks>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct, AllowMultiple = false, Inherited = false)]
public sealed class SpoValueTypeAttribute : Attribute
{
}
