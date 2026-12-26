namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>
/// Marks an entity whose rows decide what users may see or do, such as roles or grants (D-88, card P1.F10.10): a commit that changes its
/// rows tells the security-change sinks of the data layer.
/// </summary>
/// <remarks>
/// Experimental (D-64). The value is read at compile time and carried on <c>EntityMetadata.SecurityRelevant</c>, never read by reflection
/// at runtime. See <c>ISpoSecurityChangeSink</c>. A class derived from a marked class is marked as well.
/// </remarks>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class SpoSecurityRelevantAttribute : Attribute
{
}
