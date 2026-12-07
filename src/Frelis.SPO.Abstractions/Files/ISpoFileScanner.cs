namespace Frelis.SPO.Abstractions.Files;

/// <summary>An application's check of content before it is taken in, for example by an antivirus service (D-90, card P1.F5d.6).</summary>
/// <remarks>
/// <para>Experimental (D-64). Registered with <c>UseScanner</c>. It runs on every content taken from a stream, after its size, type and limits
/// were checked and before it can be stored; a copy and a move do not run it, because they carry content that was taken in before.</para>
/// <para>It fails closed: a rejection and an exception both refuse the content. The token carries the caller's cancellation and the ObjectSpace's
/// call timeout; a scanner that ignores it is abandoned when the token is cancelled.</para>
/// </remarks>
public interface ISpoFileScanner
{
    /// <summary>Checks content.</summary>
    /// <param name="content">The content from its start, read-only; it belongs to FrankenSPO and is not disposed by the scanner.</param>
    /// <param name="file">What is known about the content.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <returns>Whether the content may be taken in.</returns>
    Task<SpoFileScanResult> ScanAsync(Stream content, SpoFileScanContext file, CancellationToken cancellationToken);
}
