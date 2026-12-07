namespace Frelis.SPO.Core.Files;

/// <summary>The settings of one file store, given where it is registered (D-90, card P1.F5d.3).</summary>
/// <remarks>Experimental (D-64). Its limits add to the builder's; they never widen them.</remarks>
public sealed class SpoFileStoreOptions
{
    internal string? StoreName { get; private set; }

    internal FileLimits Limits { get; private set; } = FileLimits.Default;

    internal SpoFileStoreOptions()
    {
    }

    /// <summary>The name rows keep for this store; without it the enum member's name. Give the old name when a member is renamed.</summary>
    /// <param name="name">One to 64 characters, without spaces around it.</param>
    /// <returns>These options, for chaining.</returns>
    public SpoFileStoreOptions Name(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        StoreName = name;
        return this;
    }

    /// <summary>As <see cref="MaxSize(long)"/>, written as <c>"500"</c>, <c>"64KB"</c>, <c>"20MB"</c> or <c>"1GB"</c> (1 KB is 1024 bytes).</summary>
    /// <param name="size">The size.</param>
    /// <returns>This object, for chaining.</returns>
    public SpoFileStoreOptions MaxSize(string size) => MaxSize(FileLimits.ParseSize(size));

    /// <summary>The largest content the store takes, in bytes.</summary>
    /// <param name="bytes">At least zero.</param>
    /// <returns>These options, for chaining.</returns>
    public SpoFileStoreOptions MaxSize(long bytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(bytes);
        Limits = Limits.And(new FileLimits { MaxSize = bytes });
        return this;
    }

    /// <summary>The most pixels an image in the store may declare.</summary>
    /// <param name="pixels">At least one.</param>
    /// <returns>These options, for chaining.</returns>
    public SpoFileStoreOptions MaxPixels(long pixels)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pixels);
        Limits = Limits.And(new FileLimits { MaxPixels = pixels });
        return this;
    }

    /// <summary>The media types the store takes: <c>"application/pdf"</c>, or a family as <c>"image/*"</c>.</summary>
    /// <param name="types">At least one type.</param>
    /// <returns>These options, for chaining.</returns>
    public SpoFileStoreOptions AllowedTypes(params string[] types)
    {
        Limits = Limits.AllowingOnly(FileLimits.Checked(types));
        return this;
    }
}
