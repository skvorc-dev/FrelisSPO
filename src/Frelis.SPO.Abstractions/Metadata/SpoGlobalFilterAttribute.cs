namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>Marks a static property of an entity class as a named global query filter (D-118 (6), D-128, D-74).</summary>
/// <remarks>
/// <para>
/// The property is <see langword="static"/>, has a getter and returns a <see cref="Query.SpoFilter"/> built for the class. The filter is
/// built once per model; a filter that cannot be built is an activation error (SPO1167). It applies to every read of the class through
/// the one filter pipeline, like soft delete: queries, keyed loads, lazy and included loads, get-by-key and counts. It does not restrict
/// the writes of an object the ObjectSpace already holds.
/// </para>
/// <para>
/// A query leaves one filter out with <c>IgnoreFilter("name")</c> only when <see cref="CanIgnore"/> is true (SPO1166); an unknown name is
/// SPO1165. The tenant, the company and the security seams (<c>ISpoQueryFilter</c>) can never be ignored by a query. The name is read at
/// compile time, never by reflection at run time. The generator reports a name used twice on a class chain, a name that is empty and a
/// member that is not a static <see cref="Query.SpoFilter"/> property (SPO0071 to SPO0073).
/// </para>
/// <para>What it does not do: filters with parameters set per query, and filters on a base class applied to derived classes. Experimental (D-64).</para>
/// </remarks>
/// <param name="name">The filter's name, unique on the class chain; the name <c>IgnoreFilter</c> takes.</param>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = false)]
public sealed class SpoGlobalFilterAttribute(string name) : Attribute
{
    /// <summary>The filter's name.</summary>
    public string Name { get; } = name;

    /// <summary>Whether a query may leave the filter out with <c>IgnoreFilter</c>; false when not set, so a filter is a rule by default.</summary>
    public bool CanIgnore { get; set; }
}
