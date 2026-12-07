using Frelis.SPO.Abstractions.Query;

namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>Immutable description of one named global query filter of an entity class, declared with <see cref="SpoGlobalFilterAttribute"/> (D-128).</summary>
/// <remarks>
/// Produced by the source generator. The filter itself is made by <see cref="Create"/>, a delegate to the declared property, so nothing is
/// read by reflection; the model calls it once. Whether it can be built and belongs to the class is checked when the model is activated. Experimental (D-64).
/// </remarks>
public sealed class GlobalFilterMetadata
{
    /// <summary>Creates the description.</summary>
    /// <param name="name">The filter's name; not empty.</param>
    /// <param name="canIgnore">Whether a query may leave the filter out.</param>
    /// <param name="create">Returns the filter; the model calls it once.</param>
    /// <exception cref="ArgumentException"><paramref name="name"/> is empty.</exception>
    public GlobalFilterMetadata(string name, bool canIgnore, Func<SpoFilter?> create)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(create);
        Name = name;
        CanIgnore = canIgnore;
        Create = create;
    }

    /// <summary>The filter's name.</summary>
    public string Name { get; }

    /// <summary>Whether a query may leave the filter out with <c>IgnoreFilter</c>.</summary>
    public bool CanIgnore { get; }

    /// <summary>Returns the filter the declared property gives.</summary>
    public Func<SpoFilter?> Create { get; }
}
