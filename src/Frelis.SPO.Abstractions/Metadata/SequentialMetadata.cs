using System.Collections.ObjectModel;

namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>Immutable description of a sequential property (<see cref="SpoSequentialAttribute"/>, D-87): its series fields and its condition.</summary>
/// <remarks>
/// Produced by the source generator and carried by <see cref="PropertyMetadata.Sequential"/>; the property's own field number is
/// <see cref="PropertyMetadata.Number"/>. It describes the declaration; the commit assigns the number. Experimental (D-64).
/// </remarks>
public sealed class SequentialMetadata
{
    /// <summary>Creates the description; the field number list is copied.</summary>
    /// <param name="seriesFieldNumbers">The field numbers of the series fields, in <see cref="SpoSequentialAttribute.SeriesBy"/> order; empty for one series per class.</param>
    /// <param name="assignWhen">Reads the <see cref="SpoSequentialAttribute.AssignWhen"/> property from an entity instance, or null when the number is assigned at insert.</param>
    /// <exception cref="ArgumentException">More than four series fields, or one listed twice.</exception>
    public SequentialMetadata(IEnumerable<int> seriesFieldNumbers, Func<object, bool>? assignWhen = null)
    {
        ArgumentNullException.ThrowIfNull(seriesFieldNumbers);
        var numbers = seriesFieldNumbers.ToArray();
        if (numbers.Length > SpoSequentialAttribute.MaxSeriesFields)
            throw new ArgumentException("A series has at most four fields.", nameof(seriesFieldNumbers));
        if (numbers.Distinct().Count() != numbers.Length)
            throw new ArgumentException("A series field can be listed once.", nameof(seriesFieldNumbers));
        SeriesFieldNumbers = new ReadOnlyCollection<int>(numbers);
        AssignWhen = assignWhen;
    }

    /// <summary>The field numbers of the series fields, in declared order; empty for one series per class.</summary>
    public IReadOnlyList<int> SeriesFieldNumbers { get; }

    /// <summary>Reads the condition from an entity instance without reflection, or null when the number is assigned at insert.</summary>
    public Func<object, bool>? AssignWhen { get; }
}
