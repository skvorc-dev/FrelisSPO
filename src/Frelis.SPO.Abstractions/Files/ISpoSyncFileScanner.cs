namespace Frelis.SPO.Abstractions.Files;

/// <summary>A scanner that also works without awaiting, as <c>FromStream</c> needs (D-81, D-90, card P1.F5d.6).</summary>
/// <remarks>Experimental (D-64). A synchronous upload with a scanner without this is refused (SPO1618).</remarks>
public interface ISpoSyncFileScanner : ISpoFileScanner
{
    /// <summary>The synchronous form of <see cref="ISpoFileScanner.ScanAsync"/>.</summary>
    /// <param name="content">The content from its start, read-only.</param>
    /// <param name="file">What is known about the content.</param>
    /// <returns>Whether the content may be taken in.</returns>
    SpoFileScanResult Scan(Stream content, SpoFileScanContext file);
}
