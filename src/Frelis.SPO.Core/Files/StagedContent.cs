namespace Frelis.SPO.Core.Files;

/// <summary>Content that passed the pipeline and waits to be stored (D-90, card P1.F5d.2); disposing it releases the memory or the temp file.</summary>
internal sealed class StagedContent : IDisposable
{
    private readonly Stream held;

    internal StagedContent(Stream held, byte[] sha256, string mimeType, (long Width, long Height)? image)
    {
        this.held = held;
        Size = held.Length;
        Sha256 = sha256;
        MimeType = mimeType;
        Width = image is { } size ? checked((int)size.Width) : null;
        Height = image is { } other ? checked((int)other.Height) : null;
    }

    public long Size { get; }

    public byte[] Sha256 { get; }

    /// <summary>The detected type.</summary>
    public string MimeType { get; }

    public int? Width { get; }

    public int? Height { get; }

    /// <summary>The content from its start, through the one handle it was written with; the stream belongs to this object.</summary>
    public Stream Read()
    {
        held.Position = 0;
        return held;
    }

    /// <summary>A read-only stream over the content with a place of its own; it holds nothing and fails once this content is released.</summary>
    public Stream View() => new StagedView(held);

    public void Dispose() => held.Dispose();
}
