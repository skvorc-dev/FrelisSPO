namespace Frelis.SPO.MiddleTier.Client;

/// <summary>The one HTTP-shaped call of the client, behind an interface so that another transport (gRPC) can follow (D-150).</summary>
internal interface ISpoRemoteTransport
{
    /// <summary>Posts a body to a route and returns the status and the bounded answer body.</summary>
    /// <exception cref="TransportException">The server could not be reached or the answer was cut off (the request may have arrived).</exception>
    /// <exception cref="SpoMiddleTierClientException">A redirect, or an answer past the bound.</exception>
    ValueTask<TransportAnswer> PostAsync(bool async, TransportRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// Posts a body to a route whose success is content: a 200 gives the answer's body as a stream, read from the connection as the caller
    /// reads; any other status gives the bounded error body, as <see cref="PostAsync"/> does.
    /// </summary>
    /// <exception cref="TransportException">The server could not be reached or its answer was cut off.</exception>
    /// <exception cref="SpoMiddleTierClientException">A redirect, or an error answer past the bound.</exception>
    ValueTask<TransportDownload> DownloadAsync(bool async, TransportRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// Posts <see cref="TransportRequest.Body"/> followed by the content of a stream, read from its position and not disposed, and returns the
    /// status and the bounded answer body.
    /// </summary>
    /// <exception cref="TransportException">The server could not be reached or the answer was cut off.</exception>
    /// <exception cref="SpoMiddleTierClientException">A redirect, or an answer past the bound.</exception>
    ValueTask<TransportAnswer> UploadAsync(bool async, TransportRequest request, Stream content, CancellationToken cancellationToken);

    /// <summary>Sends the anonymous availability ping (a <c>GET</c> with no header of the protocol) and returns the status; the body is not read.</summary>
    /// <exception cref="TransportException">The server could not be reached.</exception>
    /// <exception cref="SpoMiddleTierClientException">A redirect.</exception>
    ValueTask<int> PingAsync(CancellationToken cancellationToken);
}

internal readonly record struct TransportRequest(string Route, Guid RequestId, IReadOnlyList<Guid> Companies, string? Token, byte[] Body);

internal readonly record struct TransportAnswer(int Status, byte[] Body, long? SecurityVersion = null);

/// <summary>The answer of <see cref="ISpoRemoteTransport.DownloadAsync"/>: either the content stream, which the caller disposes, or a status and its body.</summary>
internal readonly record struct TransportDownload(int Status, Stream? Content, byte[] Body);

/// <summary>A failure below the protocol: nothing is known about whether the server saw the request.</summary>
internal sealed class TransportException(Exception inner) : Exception(inner.Message, inner);
