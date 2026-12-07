using Frelis.SPO.Abstractions.Entities;

namespace Frelis.SPO.Core.ObjectSpace;

/// <summary>A class whose objects still refer to an object that was to be deleted for good, with the keys of some of them.</summary>
/// <remarks>Part of <see cref="SpoReferencedObjectException"/>. Experimental (D-64).</remarks>
public sealed class SpoReferringClass
{
    internal SpoReferringClass(string entity, IReadOnlyList<SpoKeyValue> keys, int hiddenCount = 0)
    {
        Entity = entity;
        Keys = keys;
        HiddenCount = hiddenCount;
    }

    /// <summary>The name of the referring entity type.</summary>
    public string Entity { get; }

    /// <summary>The keys of up to five referring objects, in key order; never values.</summary>
    public IReadOnlyList<SpoKeyValue> Keys { get; }

    /// <summary>
    /// How many more objects of this class refer to it that the query filters of the data layer hide from the ObjectSpace's context
    /// (card P1.F10.7): they block the delete too, but their keys are not named. 0 without a query filter on the class.
    /// </summary>
    public int HiddenCount { get; }
}
