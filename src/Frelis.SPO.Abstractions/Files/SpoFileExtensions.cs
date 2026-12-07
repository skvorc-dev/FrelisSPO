using Frelis.SPO.Abstractions.ObjectSpace;

namespace Frelis.SPO.Abstractions.Files;

/// <summary>Calls on files whose result has the class of the file (D-90, card P1.F5d.3).</summary>
public static class SpoFileExtensions
{
    /// <summary>Creates a new, independent file in <paramref name="space"/> with a copy of the stored content, the name and the type.</summary>
    /// <typeparam name="TFile">The file or image class.</typeparam>
    /// <param name="file">The file to copy; its content is stored.</param>
    /// <param name="space">The ObjectSpace the new file belongs to; it may be the file's own.</param>
    /// <param name="cancellationToken">Cancels the copy.</param>
    /// <returns>The new file, of the class of <paramref name="file"/>. Assign it to a file property before the commit.</returns>
    /// <remarks>Experimental (D-64). The content is read from its store and checked against the row's hash; other columns are not copied.</remarks>
    /// <exception cref="Exceptions.SpoFileStoreException">The content is not stored, differs from the row, or its store is not registered.</exception>
    public static async Task<TFile> CopyAsync<TFile>(this TFile file, ISpoObjectSpace space, CancellationToken cancellationToken = default)
        where TFile : SpoFileBase
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(space);
        return (TFile)await file.CopyToAsync(space, cancellationToken).ConfigureAwait(false);
    }
}
