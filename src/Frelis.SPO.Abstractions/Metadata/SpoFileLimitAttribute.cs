namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>Limits the content of files: on a file property, on a class that declares file properties, or on a file class (D-90, card P1.F5d.3).</summary>
/// <remarks>
/// <para>Experimental (D-64). Every limit that applies to a file holds, so the strictest wins. A limit that is wider than the model's fails when the model is defined.</para>
/// <para><c>[SpoFileLimit("20MB", "image/*")]</c>. The limits of a file's class apply while the content is read; those of its owner at the commit.</para>
/// </remarks>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Property, Inherited = true)]
public sealed class SpoFileLimitAttribute : Attribute
{
    /// <summary>A limit with neither a size nor types; set <see cref="MaxPixels"/>.</summary>
    public SpoFileLimitAttribute()
    {
    }

    /// <summary>A limit of size and types.</summary>
    /// <param name="maxSize">The largest content, as <c>"500"</c> (bytes), <c>"64KB"</c>, <c>"20MB"</c> or <c>"1GB"</c> (1 KB is 1024 bytes); null for no size limit.</param>
    /// <param name="allowedTypes">The media types, as <c>"application/pdf"</c> or <c>"image/*"</c>; none for no type limit.</param>
    public SpoFileLimitAttribute(string? maxSize, params string[] allowedTypes)
    {
        MaxSize = maxSize;
        ArgumentNullException.ThrowIfNull(allowedTypes);
        AllowedTypes = Array.AsReadOnly(allowedTypes.ToArray());
    }

    /// <summary>The largest content, or null.</summary>
    public string? MaxSize { get; }

    /// <summary>A read-only snapshot of the allowed media types; empty for no type limit.</summary>
    public IReadOnlyList<string> AllowedTypes { get; } = Array.Empty<string>();

    /// <summary>The most pixels an image may declare; zero for no limit of its own.</summary>
    public long MaxPixels { get; set; }
}
