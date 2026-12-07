namespace Frelis.SPO.Core.Files;

/// <summary>What content may be (D-90, card P1.F5d.2): its size, its pixels and its detected type. A null means no limit of that kind.</summary>
/// <remarks>Limits only add up: <see cref="And"/> keeps the stricter of two, so no later one widens an earlier one.</remarks>
internal sealed record FileLimits
{
    /// <summary>Fifty megapixels: whoever decodes the image later is not handed a decompression bomb.</summary>
    public const long DefaultMaxPixels = 50_000_000;

    /// <summary>No size and type limit, and the default pixel limit.</summary>
    public static FileLimits Default { get; } = new();

    public long? MaxSize { get; init; }

    public long MaxPixels { get; init; } = DefaultMaxPixels;

    // Every list must allow a type: "image/png", or a family as "image/*".
    private IReadOnlyList<IReadOnlyList<string>> Allowed { get; init; } = [];

    public FileLimits AllowingOnly(params string[] types) => this with { Allowed = [.. Allowed, types] };

    public FileLimits And(FileLimits other) => new()
    {
        MaxSize = MaxSize is { } one && other.MaxSize is { } two ? Math.Min(one, two) : MaxSize ?? other.MaxSize,
        MaxPixels = Math.Min(MaxPixels, other.MaxPixels),
        Allowed = [.. Allowed, .. other.Allowed],
    };

    /// <summary>A size as the application writes it: bytes, or a whole number with KB, MB or GB, each 1024 of the one before.</summary>
    public static long ParseSize(string size)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(size);
        var text = size.Trim();
        var unit = 1L;
        foreach (var (suffix, bytes) in new[] { ("KB", 1L << 10), ("MB", 1L << 20), ("GB", 1L << 30) })
            if (text.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                (text, unit) = (text[..^2].TrimEnd(), bytes);
                break;
            }
        return long.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var count) && count <= long.MaxValue / unit
            ? count * unit
            : throw new ArgumentException("A size is written as \"500\", \"64KB\", \"20MB\" or \"1GB\".", nameof(size));
    }

    /// <summary>Type patterns as the application gave them, checked: each a media type, or a family ending in "/*".</summary>
    public static string[] Checked(string[] types)
    {
        ArgumentNullException.ThrowIfNull(types);
        if (types.Length == 0 || types.Any(static t => string.IsNullOrWhiteSpace(t) || t.IndexOf('/') <= 0))
            throw new ArgumentException("A list of allowed types holds media types as \"application/pdf\" or families as \"image/*\".", nameof(types));
        return [.. types];
    }

    public bool Allows(string type) => Allowed.All(list => list.Any(pattern => Matches(pattern, type)));

    private static bool Matches(string pattern, string type) =>
        pattern.EndsWith("/*", StringComparison.Ordinal)
            ? type.AsSpan().StartsWith(pattern.AsSpan(0, pattern.Length - 1), StringComparison.OrdinalIgnoreCase)
            : string.Equals(pattern, type, StringComparison.OrdinalIgnoreCase);
}
