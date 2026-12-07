using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Metadata;

namespace Frelis.SPO.Abstractions.Files;

/// <summary>A file an object owns, in the table <c>spo_file</c> (D-90, card P1.F5d.1a).</summary>
/// <remarks>
/// Experimental (D-64). Only in a model that calls <c>UseFileStorage</c>. An application may derive from it, with
/// <see cref="SpoMapInheritanceAttribute"/> and field numbers from 1000; soft delete and versioning are set for the whole family on the
/// builder, never by an attribute on a subclass.
/// </remarks>
[SpoEntity("01a241b9-bab7-7bb6-8c5d-d9ea9b63511e", Table = "spo_file")]
public partial class SpoFile : SpoFileBase
{
    /// <summary>Creates a new file from <paramref name="content"/>; see <see cref="SpoFileBase.CreateFromStreamAsync{TFile}(ISpoObjectSpace, Stream, string, CancellationToken)"/>.</summary>
    /// <param name="space">The ObjectSpace the new file belongs to.</param>
    /// <param name="content">The content.</param>
    /// <param name="fileName">The name of the file.</param>
    /// <param name="cancellationToken">Cancels the reading.</param>
    /// <returns>The new file.</returns>
    public static Task<SpoFile> FromStreamAsync(ISpoObjectSpace space, Stream content, string fileName, CancellationToken cancellationToken = default) =>
        CreateFromStreamAsync<SpoFile>(space, content, fileName, cancellationToken);

    /// <summary>The synchronous form of <see cref="FromStreamAsync(ISpoObjectSpace, Stream, string, CancellationToken)"/>.</summary>
    /// <param name="space">The ObjectSpace the new file belongs to.</param>
    /// <param name="content">The content.</param>
    /// <param name="fileName">The name of the file.</param>
    /// <returns>The new file.</returns>
    public static SpoFile FromStream(ISpoObjectSpace space, Stream content, string fileName) => CreateFromStream<SpoFile>(space, content, fileName);
}
