namespace Frelis.SPO.Core.Files;

/// <summary>What the configuration section <c>Spo:Files</c> says about the file tables (D-85, card P1.F5d.13); a null is "not set".</summary>
/// <remarks>Read and checked by the hosting package; applied under what the application's code set, see <see cref="SpoFileStorageBuilder"/>.</remarks>
internal sealed record FileConfiguration
{
    public bool? FileSoftDelete { get; init; }

    public bool? FileVersioning { get; init; }

    public bool? ImageSoftDelete { get; init; }

    public bool? ImageVersioning { get; init; }

    public long? MaxSize { get; init; }

    public long? MaxPixels { get; init; }

    public string[]? AllowedTypes { get; init; }

    public string? StagingRoot { get; init; }

    /// <summary>The file-system stores by the name of a member of the store enum, each with its folder.</summary>
    public IReadOnlyList<(string Name, string Root)> Stores { get; init; } = [];
}
