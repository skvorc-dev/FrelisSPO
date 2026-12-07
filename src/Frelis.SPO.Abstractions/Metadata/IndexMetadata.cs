using System.Collections.ObjectModel;

namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>Immutable description of one index an entity class declares with <see cref="SpoIndexAttribute"/> (D-130).</summary>
/// <remarks>
/// Produced by the source generator. It names the indexed properties by their field numbers, so a renamed property keeps its
/// index. Whether the model can build it (the columns exist, the condition applies, the name is free) is checked when the model
/// is activated. Experimental (D-64).
/// </remarks>
public sealed class IndexMetadata
{
    /// <summary>Creates the description; the field number list is copied.</summary>
    /// <param name="fieldNumbers">The field numbers of the indexed properties, in column order; at least one, each once.</param>
    /// <param name="isUnique">Whether the index is unique.</param>
    /// <param name="name">The declared index name, or null for the name of the convention.</param>
    /// <param name="condition">The rows the index covers.</param>
    /// <exception cref="ArgumentException">There is no field number, one is listed twice, or the condition is not defined.</exception>
    public IndexMetadata(IEnumerable<int> fieldNumbers, bool isUnique = false, string? name = null, SpoIndexCondition condition = SpoIndexCondition.None)
    {
        ArgumentNullException.ThrowIfNull(fieldNumbers);
        var numbers = fieldNumbers.ToArray();
        if (numbers.Length == 0)
            throw new ArgumentException("An index needs at least one field.", nameof(fieldNumbers));
        if (numbers.Distinct().Count() != numbers.Length)
            throw new ArgumentException("A field can be listed once.", nameof(fieldNumbers));
        if (!Enum.IsDefined(condition))
            throw new ArgumentException("The index condition is not defined.", nameof(condition));
        FieldNumbers = new ReadOnlyCollection<int>(numbers);
        IsUnique = isUnique;
        Name = string.IsNullOrEmpty(name) ? null : name;
        Condition = condition;
    }

    /// <summary>The field numbers of the indexed properties, in column order.</summary>
    public IReadOnlyList<int> FieldNumbers { get; }

    /// <summary>Whether two covered rows may not have the same values.</summary>
    public bool IsUnique { get; }

    /// <summary>The declared index name, or null for the name of the convention.</summary>
    public string? Name { get; }

    /// <summary>The rows the index covers.</summary>
    public SpoIndexCondition Condition { get; }
}
