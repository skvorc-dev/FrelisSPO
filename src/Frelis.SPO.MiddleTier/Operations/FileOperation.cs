using Microsoft.AspNetCore.Http;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Remote;
using Frelis.SPO.MiddleTier.Pipeline;

namespace Frelis.SPO.MiddleTier.Operations;

/// <summary>
/// The <c>file</c> and <c>upload</c> routes (D-90, card P1.F5d.10). <c>file</c>: the content of one stored file, streamed from its store to the response. By the time it runs,
/// the pipeline has checked the identity and the allowlist; the ObjectSpace then gives the content only through an owner the caller may read,
/// and a file that is missing, hidden or another tenant's is the same "not stored" answer.
/// </summary>
/// <remarks>
/// One piece of the content is in memory at a time. An error before the first byte is the usual envelope; one behind it cuts the connection,
/// and the client checks the length and the hash of the row besides. Neither a file name nor content goes into a header or a log.
/// </remarks>
internal sealed class FileOperation(SpoMiddleTierOptions options, RemoteAllowlist allowlist)
{
    private const int PieceSize = 80 * 1024;

    // The transfers running per user, of this server instance; an entry goes with its last transfer.
    private readonly Dictionary<(Guid? Tenant, string User), int> running = [];

    public async Task DownloadAsync(RemoteRequest request, CancellationToken ct)
    {
        var asked = (SpoRemoteFileRequest)request.Body;
        var caller = (request.Identity.TenantId, request.Identity.UserId!); // Safe: the pipeline refuses an identity without a user
        Enter(caller);
        try
        {
            var found = await ReadOperations.SpaceOf(request, allowlist)
                .ServerOpenFileAsync(asked.Entity, asked.Id, id => allowlist.Allows(id, SpoRemoteAccess.Read), ct).ConfigureAwait(false)
                ?? throw RemoteError.Of(StatusCodes.Status404NotFound, SpoFileStoreException.ContentNotStored);
            await using (found.Content.ConfigureAwait(false))
            {
                var buffer = new byte[PieceSize];
                // The first piece before the status: a store that cannot give the content still answers with an error envelope.
                var read = await found.Content.ReadAsync(buffer, ct).ConfigureAwait(false);
                var response = request.Http.Response;
                response.StatusCode = StatusCodes.Status200OK;
                response.ContentType = SpoWireProtocol.ContentMediaType;
                response.ContentLength = found.Size;
                response.Headers.CacheControl = "no-store";
                response.Headers.XContentTypeOptions = "nosniff";
                long sent = 0;
                while (read > 0 && sent + read <= found.Size)
                {
                    await response.Body.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    sent += read;
                    read = await found.Content.ReadAsync(buffer, ct).ConfigureAwait(false);
                }
                // Stored content that is not as long as its row says: never end it like a whole answer.
                if (read > 0 || sent != found.Size)
                    request.Http.Abort();
            }
        }
        finally
        {
            Leave(caller);
        }
    }

    /// <summary>The <c>upload</c> route: takes the content that follows the request's JSON part in, and answers the token a commit claims it with.</summary>
    public async ValueTask<byte[]> UploadAsync(RemoteRequest request, CancellationToken ct)
    {
        var asked = (SpoRemoteUploadRequest)request.Body;
        var caller = (request.Identity.TenantId, request.Identity.UserId!); // Safe: the pipeline refuses an identity without a user
        Enter(caller);
        try
        {
            var bounds = new ServerUploadBounds(options.MaxUploadBytes, options.MaxPendingUploadsPerUser, options.MaxPendingUploadBytesPerUser, options.UploadLifetime);
            var answer = await ReadOperations.SpaceOf(request, allowlist).ServerUploadAsync(asked, request.Http.Request.Body, bounds, ct).ConfigureAwait(false);
            return SpoWireJson.Write(answer, SpoWireJsonContext.Default.SpoRemoteUploadAnswer);
        }
        finally
        {
            Leave(caller);
        }
    }

    private void Enter((Guid? Tenant, string User) caller)
    {
        lock (running)
        {
            var count = running.GetValueOrDefault(caller);
            if (count >= options.MaxFileTransfersPerUser)
                throw RemoteError.Limit(StatusCodes.Status429TooManyRequests, nameof(SpoMiddleTierOptions.MaxFileTransfersPerUser));
            running[caller] = count + 1;
        }
    }

    private void Leave((Guid? Tenant, string User) caller)
    {
        lock (running)
        {
            if (running[caller] <= 1)
                running.Remove(caller);
            else
                running[caller]--;
        }
    }
}
