using System.Collections.ObjectModel;
using Frelis.SPO.Abstractions.Metadata;

namespace Frelis.SPO.Abstractions.Entities;

/// <summary>One series of a sequential property (D-87): the entity, the property's field number and the values of its series fields.</summary>
/// <remarks>
/// Get one from the helper the generator adds to the entity class, for example <c>Invoice.NumberSeries("DEV1", 2026)</c>: its
/// parameters follow <see cref="SpoSequentialAttribute.SeriesBy"/> in order and type, so a series cannot be named with the wrong
/// values. Pass the series to a number-administration operation such as <c>ISpoObjectSpace.SetNextNumber</c>.
/// Immutable. Experimental (D-64).
/// </remarks>
public sealed class SpoSeries
{
    /// <summary>Creates the series; the value list is copied. Prefer the generated helper of the entity class.</summary>
    /// <param name="entityId">The entity that declares the sequential property.</param>
    /// <param name="fieldNumber">The field number of the sequential property.</param>
    /// <param name="values">The values of the series fields, in declared order; none of them null. Empty for the one series of a class.</param>
    /// <exception cref="ArgumentException">A value is null, or there are more than four.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="values"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="fieldNumber"/> is zero or negative.</exception>
    public SpoSeries(EntityId entityId, int fieldNumber, IEnumerable<object> values)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(fieldNumber);
        ArgumentNullException.ThrowIfNull(values);
        var list = values.ToArray();
        if (list.Length > SpoSequentialAttribute.MaxSeriesFields)
            throw new ArgumentException("A series has at most four values.", nameof(values));
        if (Array.Exists(list, static value => value is null))
            throw new ArgumentException("A series value cannot be null.", nameof(values));
        EntityId = entityId;
        FieldNumber = fieldNumber;
        Values = new ReadOnlyCollection<object>(list);
    }

    /// <summary>The entity that declares the sequential property.</summary>
    public EntityId EntityId { get; }

    /// <summary>The field number of the sequential property.</summary>
    public int FieldNumber { get; }

    /// <summary>The values of the series fields, in declared order; empty for the one series of a class.</summary>
    public IReadOnlyList<object> Values { get; }
}
