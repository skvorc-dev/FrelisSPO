namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>One <see cref="SpoFileLimitAttribute"/> as the metadata holds it (D-90, card P1.F5d.3).</summary>
/// <remarks>Experimental (D-64). Built by the generator.</remarks>
public sealed class SpoFileLimitMetadata
{
    /// <summary>Creates the limit.</summary>
    /// <param name="maxSize">The largest content as the attribute writes it, or null.</param>
    /// <param name="maxPixels">The most pixels, or zero.</param>
    /// <param name="allowedTypes">The media types, or none.</param>
    public SpoFileLimitMetadata(string? maxSize, long maxPixels, params string[] allowedTypes)
    {
        ArgumentNullException.ThrowIfNull(allowedTypes);
        MaxSize = maxSize;
        MaxPixels = maxPixels;
        AllowedTypes = [.. allowedTypes];
    }

    /// <summary>The largest content as the attribute writes it, or null.</summary>
    public string? MaxSize { get; }

    /// <summary>The most pixels an image may declare, or zero.</summary>
    public long MaxPixels { get; }

    /// <summary>The media types allowed; empty for no type limit.</summary>
    public IReadOnlyList<string> AllowedTypes { get; }
}
