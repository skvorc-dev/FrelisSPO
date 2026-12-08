using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Metadata;

namespace Frelis.SPO.Abstractions.Files;

/// <summary>An image an object owns, in the table <c>spo_image</c> (D-90, card P1.F5d.1a).</summary>
/// <remarks>Experimental (D-64). Only in a model that calls <c>UseFileStorage</c>; extended as <see cref="SpoFile"/> is.</remarks>
[SpoEntity("01a241b9-bb00-7853-976c-a4c4bb8e7231", Table = "spo_image")]
public partial class SpoImage : SpoFileBase
{
    /// <summary>The width in pixels, or null when unknown; set by FrankenSPO.</summary>
    [SpoField(10)] public int? Width { get => field; protected set => SetPropertyValue(nameof(Width), ref field, value); }

    /// <summary>The height in pixels, or null when unknown; set by FrankenSPO.</summary>
    [SpoField(11)] public int? Height { get => field; protected set => SetPropertyValue(nameof(Height), ref field, value); }

    /// <summary>Creates a new image from <paramref name="content"/>; see <see cref="SpoFileBase.CreateFromStreamAsync{TFile}(ISpoObjectSpace, Stream, string, CancellationToken)"/>.</summary>
    /// <param name="space">The ObjectSpace the new image belongs to.</param>
    /// <param name="content">The content; it must be an image with a readable header.</param>
    /// <param name="fileName">The name of the file.</param>
    /// <param name="cancellationToken">Cancels the reading.</param>
    /// <returns>The new image, with its width and height.</returns>
    public static Task<SpoImage> FromStreamAsync(ISpoObjectSpace space, Stream content, string fileName, CancellationToken cancellationToken = default) =>
        CreateFromStreamAsync<SpoImage>(space, content, fileName, cancellationToken);

    /// <summary>The synchronous form of <see cref="FromStreamAsync(ISpoObjectSpace, Stream, string, CancellationToken)"/>.</summary>
    /// <param name="space">The ObjectSpace the new image belongs to.</param>
    /// <param name="content">The content.</param>
    /// <param name="fileName">The name of the file.</param>
    /// <returns>The new image.</returns>
    public static SpoImage FromStream(ISpoObjectSpace space, Stream content, string fileName) => CreateFromStream<SpoImage>(space, content, fileName);

    internal (int? Width, int? Height) SpoPixelStamp { get; private set; }

    // The system write of the pixel size.
    internal void SpoSetPixels(int? width, int? height)
    {
        SpoPixelStamp = (width, height);
        (Width, Height) = (width, height);
    }
}
