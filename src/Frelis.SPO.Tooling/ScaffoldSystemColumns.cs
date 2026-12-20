namespace Frelis.SPO.Tooling;

/// <summary>The column names used to identify an existing table's system properties.</summary>
public sealed class ScaffoldSystemColumns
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
}
