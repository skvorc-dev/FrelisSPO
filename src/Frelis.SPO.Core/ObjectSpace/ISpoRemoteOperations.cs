using Frelis.SPO.Core.Remote;

namespace Frelis.SPO.Core.ObjectSpace;

/// <summary>
/// The seam of a remote ObjectSpace (D-163, D-164): the ObjectSpace operations a middle-tier client sends instead of calling a database.
/// </summary>
/// <remarks>
/// Implemented by <c>Frelis.SPO.MiddleTier.Client</c> over HTTP. The calls carry ObjectSpace operations and wire values, never SQL. With
/// <c>async: false</c> an implementation completes synchronously and never awaits, as every sync member of the ObjectSpace does.
/// </remarks>
internal interface ISpoRemoteOperations
{
    /// <summary>Asks the server for the sealed context of the caller and its limits (route <c>session</c>).</summary>
    ValueTask<SpoRemoteSession> OpenAsync(bool async, SpoRemoteSessionRequest request, CancellationToken cancellationToken);

    /// <summary>Get, query, load or refresh (route <c>read</c>).</summary>
    ValueTask<SpoRemoteRows> ReadAsync(bool async, SpoRemoteRead read, CancellationToken cancellationToken);

    /// <summary>Count, any or an aggregate (route <c>scalar</c>).</summary>
    ValueTask<object?> ScalarAsync(bool async, SpoRemoteQuery query, CancellationToken cancellationToken);

    /// <summary>A change set (route <c>commit</c>).</summary>
    ValueTask<SpoRemoteCommitAnswer> CommitAsync(bool async, SpoChangeSet changes, CancellationToken cancellationToken);

    /// <summary>The content of a stored file (route <c>file</c>), read from the connection as the caller reads the stream; the stream is the caller's.</summary>
    ValueTask<Stream> OpenFileAsync(bool async, SpoRemoteFileRequest request, CancellationToken cancellationToken);

    /// <summary>Uploads the content of a new file (route <c>upload</c>); the content is read from its position and stays the caller's.</summary>
    ValueTask<SpoRemoteUploadAnswer> UploadAsync(bool async, SpoRemoteUploadRequest request, Stream content, CancellationToken cancellationToken);

    /// <summary>What became of a request id whose answer was lost (route <c>outcome</c>).</summary>
    ValueTask<SpoRemoteOutcome> OutcomeAsync(bool async, Guid requestId, CancellationToken cancellationToken);
}
