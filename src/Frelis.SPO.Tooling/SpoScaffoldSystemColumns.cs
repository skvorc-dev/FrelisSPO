using Frelis.SPO.Core.Model;

namespace Frelis.SPO.Tooling;

/// <summary>The column names used to identify an existing table's system properties.</summary>
public sealed class SpoScaffoldSystemColumns
{
    /// <summary>The audit creation time column.</summary>
    public string CreatedAt { get; init; } = "CreatedAt";

    /// <summary>The audit modification time column.</summary>
    public string ModifiedAt { get; init; } = "ModifiedAt";

    /// <summary>The audit creation actor column.</summary>
    public string CreatedBy { get; init; } = "CreatedBy";

    /// <summary>The audit modification actor column.</summary>
    public string ModifiedBy { get; init; } = "ModifiedBy";

    /// <summary>The standard soft-delete flag column.</summary>
    public string IsDeleted { get; init; } = "IsDeleted";

    /// <summary>The standard soft-delete time column.</summary>
    public string DeletedAt { get; init; } = "DeletedAt";

    /// <summary>The standard soft-delete actor column.</summary>
    public string DeletedBy { get; init; } = "DeletedBy";

    /// <summary>The standard concurrency version column.</summary>
    public string Version { get; init; } = "Version";

    /// <summary>A nullable legacy integer soft-delete marker, when used by the inspected tables.</summary>
    public string? LegacyDeleteMarker { get; init; }

    /// <summary>A nullable legacy integer lock counter, when used by the inspected tables.</summary>
    public string? LegacyLockCounter { get; init; }

    internal void Validate()
    {
        var properties = new Dictionary<string, string>(StringComparer.Ordinal);
        Add(CreatedAt, nameof(CreatedAt));
        Add(ModifiedAt, nameof(ModifiedAt));
        Add(CreatedBy, nameof(CreatedBy));
        Add(ModifiedBy, nameof(ModifiedBy));
        Add(IsDeleted, nameof(IsDeleted));
        Add(DeletedAt, nameof(DeletedAt));
        Add(DeletedBy, nameof(DeletedBy));
        Add(Version, nameof(Version));
        Add(LegacyDeleteMarker, nameof(IsDeleted));
        Add(LegacyLockCounter, nameof(Version));

        void Add(string? column, string property)
        {
            if (column is null)
                return;
            if (properties.TryGetValue(column, out var previous) && previous != property)
                throw new SpoModelException(SpoModelException.ScaffoldRefused,
                    $"Column '{column}' maps to both system properties '{previous}' and '{property}'. Choose distinct column names.");
            properties[column] = property;
        }
    }
}
