using System.Text.Json.Serialization.Metadata;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Remote;
using Frelis.SPO.Abstractions.Entities;

namespace Frelis.SPO.MiddleTier.Client;

/// <summary>The seam of one remote ObjectSpace over the transport: encodes a request, reads a bounded answer, and turns an error into the exception a local ObjectSpace throws.</summary>
internal sealed class RemoteOperations(ClientCore core, IServiceProvider scope, SessionCache cache, PermissionCache permissions, IReadOnlyList<Guid> companies) : ISpoRemoteOperations
{
    public async ValueTask<SpoRemoteSession> OpenAsync(bool async, SpoRemoteSessionRequest request, CancellationToken cancellationToken)
    {
        var token = await TokenAsync(async, cancellationToken).ConfigureAwait(false);
        if (cache.Find(token, companies) is { } cached)
            return cached;
        var session = await CallAsync(async, SpoWireProtocol.SessionRoute, SpoGuid.NewVersion7(), request, SpoWireJsonContext.Default.SpoRemoteSessionRequest,
            SpoWireJsonContext.Default.SpoRemoteSession, token, cancellationToken).ConfigureAwait(false);
        cache.Store(token, companies, session);
        return session;
    }

    internal async ValueTask<SpoPermissionSnapshot> GetPermissionsAsync(CancellationToken cancellationToken)
    {
        var token = await TokenAsync(true, cancellationToken).ConfigureAwait(false);
        if (permissions.Find(token, companies) is { } cached)
            return cached;
        var wire = await CallAsync(true, SpoWireProtocol.PermissionsRoute, SpoGuid.NewVersion7(), new SpoRemotePermissionsRequest(),
            SpoWireJsonContext.Default.SpoRemotePermissionsRequest, SpoWireJsonContext.Default.SpoRemotePermissions, token, cancellationToken).ConfigureAwait(false);
        var snapshot = new SpoPermissionSnapshot(core.Model, companies, wire);
        permissions.Store(token, companies, snapshot);
        return snapshot;
    }

    public async ValueTask<SpoRemoteRows> ReadAsync(bool async, SpoRemoteRead read, CancellationToken cancellationToken)
    {
        var token = await TokenAsync(async, cancellationToken).ConfigureAwait(false);
        return await CallAsync(async, SpoWireProtocol.ReadRoute, SpoGuid.NewVersion7(), read, SpoWireJsonContext.Default.SpoRemoteRead,
            SpoWireJsonContext.Default.SpoRemoteRows, token, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<object?> ScalarAsync(bool async, SpoRemoteQuery query, CancellationToken cancellationToken)
    {
        var token = await TokenAsync(async, cancellationToken).ConfigureAwait(false);
        var answer = await CallAsync(async, SpoWireProtocol.ScalarRoute, SpoGuid.NewVersion7(), new SpoRemoteScalar { Query = query },
            SpoWireJsonContext.Default.SpoRemoteScalar, SpoWireJsonContext.Default.SpoRemoteScalarAnswer, token, cancellationToken).ConfigureAwait(false);
        return answer.Value;
    }

    public async ValueTask<Stream> OpenFileAsync(bool async, SpoRemoteFileRequest request, CancellationToken cancellationToken)
    {
        var token = await TokenAsync(async, cancellationToken).ConfigureAwait(false);
        var body = SpoWireJson.Write(request, SpoWireJsonContext.Default.SpoRemoteFileRequest);
        TransportDownload answer;
        try
        {
            answer = await core.Transport.DownloadAsync(async, new TransportRequest(SpoWireProtocol.FileRoute, SpoGuid.NewVersion7(), companies, token, body), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (TransportException) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellationToken);
        }
        catch (TransportException e)
        {
            core.Monitor.ReportFailure(SpoMiddleTierClientException.Unreachable);
            throw SpoMiddleTierClientException.Unreached(e.InnerException);
        }
        if (answer.Content is not { } content)
            throw Failure(new TransportAnswer(answer.Status, answer.Body), file: request);
        core.Monitor.ReportSuccess();
        return content;
    }

    public async ValueTask<SpoRemoteUploadAnswer> UploadAsync(bool async, SpoRemoteUploadRequest request, Stream content, CancellationToken cancellationToken)
    {
        var token = await TokenAsync(async, cancellationToken).ConfigureAwait(false);
        var head = SpoWireJson.Write(request, SpoWireJsonContext.Default.SpoRemoteUploadRequest);
        if (head.Length > SpoRemoteUploadRequest.MaxLength)
            throw new ArgumentException(null, nameof(request));
        TransportAnswer answer;
        try
        {
            answer = await core.Transport.UploadAsync(async, new TransportRequest(SpoWireProtocol.UploadRoute, SpoGuid.NewVersion7(), companies, token, head), content,
                cancellationToken).ConfigureAwait(false);
        }
        catch (TransportException) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellationToken);
        }
        catch (TransportException e)
        {
            core.Monitor.ReportFailure(SpoMiddleTierClientException.Unreachable);
            throw SpoMiddleTierClientException.Unreached(e.InnerException);
        }
        if (answer.Status != 200)
            throw Failure(answer);
        core.Monitor.ReportSuccess();
        return SpoWireJson.Read(answer.Body, SpoWireJsonContext.Default.SpoRemoteUploadAnswer);
    }

    public async ValueTask<SpoRemoteCommitAnswer> CommitAsync(bool async, SpoChangeSet changes, CancellationToken cancellationToken)
    {
        var token = await TokenAsync(async, cancellationToken).ConfigureAwait(false);
        try
        {
            return await CallAsync(async, SpoWireProtocol.CommitRoute, changes.RequestId, changes, SpoWireJsonContext.Default.SpoChangeSet,
                SpoWireJsonContext.Default.SpoRemoteCommitAnswer, token, cancellationToken, lostIsTransport: true, changes).ConfigureAwait(false);
        }
        catch (Exception lost) when (IsLost(lost, cancellationToken))
        {
            // The answer is lost; the request may have arrived. The outcome route with the same request ID settles it: a void marker makes a commit
            // still running fail, so the answer is definite. Only when the server cannot settle that either is the commit uncertain.
            SpoRemoteOutcome outcome;
            try
            {
                outcome = await OutcomeCoreAsync(async, changes.RequestId, token, CancellationToken.None).ConfigureAwait(false);
            }
            // A server that cannot be reached or answers the question with an error (its own commit of the void marker uncertain or failed, card
            // P1.F26.24b) has not settled it either.
            catch (Exception askFailed) when (askFailed is TransportException or SpoMiddleTierClientException)
            {
                throw new SpoRemoteCommitLostException(lost);
            }
            if (outcome.Status != SpoRemoteOutcomeStatus.Committed)
                // A commit the caller's token or the per-call timeout cancelled and the server then voided did not happen: the cancellation is the
                // answer, as locally. SPO1223 is for an answer lost without a cancel.
                throw cancellationToken.IsCancellationRequested ? new OperationCanceledException(cancellationToken) : SpoMiddleTierClientException.NotDone();
            // Card P1.F26.36: the server answers per entry, as a repeat of the commit; the ObjectSpace decodes it as every commit answer, so a
            // malformed one is SPO1200 before any object is touched. A committed request with entries and no answer per entry is malformed too.
            // A status-only receipt (a locked caller may read the status of its own marker, never its rows) says the commit is durable but cannot
            // give the answer: the commit is uncertain for this ObjectSpace, which keeps the request ID and is discarded. Rows are never replayed.
            if (outcome.Entries is null && changes.Entries.Count > 0)
                throw new SpoRemoteCommitLostException(lost);
            return new SpoRemoteCommitAnswer
            {
                Entries = outcome.Entries ?? [],
                Created = outcome.Created,
            };
        }
    }

    /// <summary>
    /// Posts a raw body to a route with the given request ID (a named server action, card P1.F26.11) and returns the bounded answer body of a success;
    /// an error answer is thrown as for every other call. A lost answer is thrown as <see cref="TransportException"/> so that the caller can repeat it.
    /// </summary>
    internal async ValueTask<byte[]> PostAsync(string route, Guid requestId, byte[] body, CancellationToken cancellationToken)
    {
        var token = await TokenAsync(true, cancellationToken).ConfigureAwait(false);
        TransportAnswer answer;
        try
        {
            answer = await core.Transport.PostAsync(true, new TransportRequest(route, requestId, companies, token, body), cancellationToken).ConfigureAwait(false);
        }
        catch (TransportException)
        {
            core.Monitor.ReportFailure(SpoMiddleTierClientException.Unreachable); // card P1.F26.44
            throw;
        }
        if (answer.Status is >= 200 and < 300)
        {
            core.Monitor.ReportSuccess();
            if (answer.SecurityVersion is { } securityVersion)
                permissions.ObserveVersion(securityVersion);
            return answer.Body;
        }
        throw Failure(answer);
    }

    public async ValueTask<SpoRemoteOutcome> OutcomeAsync(bool async, Guid requestId, CancellationToken cancellationToken)
    {
        var token = await TokenAsync(async, cancellationToken).ConfigureAwait(false);
        return await OutcomeCoreAsync(async, requestId, token, cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<SpoRemoteOutcome> OutcomeCoreAsync(bool async, Guid requestId, string? token, CancellationToken cancellationToken)
    {
        var outcome = await CallAsync(async, SpoWireProtocol.OutcomeRoute, SpoGuid.NewVersion7(), new SpoRemoteOutcomeRequest { RequestId = requestId },
            SpoWireJsonContext.Default.SpoRemoteOutcomeRequest, SpoWireJsonContext.Default.SpoRemoteOutcome, token, cancellationToken).ConfigureAwait(false);
        // A status-only receipt is how the server answers a locked caller (it is not told apart from any other status-only answer). It carries no
        // security version, so it cannot invalidate the snapshot itself: fail closed and treat it as "no session", as a 403 does. For an unlocked
        // caller this costs one refetch of the session items and permissions.
        if (outcome.Entries is null)
        {
            cache.Clear();
            permissions.Clear();
        }
        return outcome;
    }

    // A cancelled call, a client failure or a server's definite answer is not a lost answer; a broken connection, a cut answer, a timeout (ours
    // or the server's SPO1214), the server's uncertain commit (SPO1014) or a gateway's non-protocol 5xx is.
    private static bool IsLost(Exception e, CancellationToken cancellationToken) => e switch
    {
        TransportException => true,
        SpoMiddleTierClientException { Code: SpoMiddleTierClientException.Unreachable } => true,
        SpoMiddleTierClientException { Code: "SPO1214" } => true,
        // The commit's answer was too long to read: the commit itself may be durable.
        SpoMiddleTierClientException { Code: SpoMiddleTierClientException.ResponseTooLarge } => true,
        // The server's own commit is uncertain (card P1.F26.24b): its marker settles it as for a lost answer.
        SpoMiddleTierClientException { Code: SpoCommitUncertainException.ErrorCode } => true,
        OperationCanceledException => cancellationToken.IsCancellationRequested,
        _ => false,
    };

    private async ValueTask<string?> TokenAsync(bool async, CancellationToken cancellationToken)
    {
        var options = core.Options;
        if (async)
            return options.AccessToken is { } asyncToken
                ? await asyncToken(scope, cancellationToken).ConfigureAwait(false)
                : options.AccessTokenSync?.Invoke(scope);
        if (options.AccessTokenSync is { } syncToken)
            return syncToken(scope);
        return options.AccessToken is null ? null : throw SpoMiddleTierClientException.NoSyncToken();
    }

    private async ValueTask<TResponse> CallAsync<TRequest, TResponse>(bool async, string route, Guid requestId, TRequest request,
        JsonTypeInfo<TRequest> requestInfo, JsonTypeInfo<TResponse> responseInfo, string? token, CancellationToken cancellationToken, bool lostIsTransport = false,
        SpoChangeSet? changes = null)
        where TResponse : class
    {
        var body = SpoWireJson.Write(request, requestInfo);
        TransportAnswer answer;
        try
        {
            answer = await core.Transport.PostAsync(async, new TransportRequest(route, requestId, companies, token, body), cancellationToken).ConfigureAwait(false);
        }
        catch (TransportException) when (cancellationToken.IsCancellationRequested)
        {
            // A transport that wrapped the caller's cancellation as a lost answer: it is still the caller's cancellation (card P1.F26.43).
            throw new OperationCanceledException(cancellationToken);
        }
        catch (TransportException e)
        {
            // Card P1.F26.44: a call that finds the server unreachable starts the monitor's retries at once.
            core.Monitor.ReportFailure(SpoMiddleTierClientException.Unreachable);
            if (lostIsTransport)
                throw;
            throw SpoMiddleTierClientException.Unreached(e.InnerException);
        }

        if (answer.Status is >= 200 and < 300)
        {
            core.Monitor.ReportSuccess();
            if (answer.SecurityVersion is { } securityVersion)
                permissions.ObserveVersion(securityVersion);
            try
            {
                return SpoWireJson.Read(answer.Body, responseInfo);
            }
            catch (SpoWireException e) when (lostIsTransport)
            {
                // A 2xx body that does not parse is an answer cut or mangled on the way: the commit may have happened.
                throw SpoMiddleTierClientException.Unreached(e);
            }
        }
        throw Failure(answer, changes);
    }

    private Exception Failure(TransportAnswer answer, SpoChangeSet? changes = null, SpoRemoteFileRequest? file = null)
    {
        if (answer.Status is 401 or 403)
        {
            cache.Clear();
            permissions.Clear();
        }
        SpoWireError? error;
        try
        {
            error = SpoWireJson.Read(answer.Body, SpoWireJsonContext.Default.SpoWireError);
        }
        catch (SpoWireException)
        {
            return SpoMiddleTierClientException.Unreached(null, answer.Status);
        }
        if (answer.Status == 404 && error.Code == SpoWireProtocol.RouteUnknownCode
            && SpoWireProtocol.TryReadVersionMismatch(error.Reason, out var requested, out var supported))
            return SpoMiddleTierClientException.ProtocolVersionMismatch(answer.Status, requested, supported);
        // Card P1.F26.24b: an error of one change-set entry names that entry; its class and key are the ones this client sent.
        if (error.Index is { } index && changes is not null && index >= 0 && index < changes.Entries.Count
            && changes.Entries[index] is { } entry and not (SpoChangeLink or SpoChangeUnlink) && (error.Entity is null || error.Entity == entry.Entity))
            error = error with { Entity = entry.Entity, Key = error.Key ?? entry.Key };
        // Erased content is about the file this client asked for; the server sends no id.
        if (file is not null && error.Code == SpoContentErasedException.ErrorCode)
            error = error with { Entity = file.Entity, Key = SpoWireValue.From(file.Id) };
        return SpoWireErrorReader.ToException(error, core.Model)
            ?? SpoMiddleTierClientException.FromServer(SpoWireErrorReader.UntypedCode(error), answer.Status, error.Entity, error.Field ?? error.Fields?.FirstOrDefault(), error.Limit);
    }
}
