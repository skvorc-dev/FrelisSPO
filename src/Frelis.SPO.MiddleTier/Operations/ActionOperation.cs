using System.Text;
using Microsoft.AspNetCore.Http;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Remote;
using Frelis.SPO.MiddleTier.Pipeline;

namespace Frelis.SPO.MiddleTier.Operations;

/// <summary>
/// The <c>action/{name}</c> route (D-164, card P1.F26.11). The caller's marker for the request id is read first: an action marker of the same action
/// and body answers its stored result, any other marker under that id is <c>SPO1222</c>, a void marker <c>SPO1223</c>. Without a marker the handler runs
/// inside one <c>ExecuteInTransactionAsync</c> block of the request's server ObjectSpace, and the action marker with the serialized result is written in
/// that block, just before it commits.
/// </summary>
/// <remarks>
/// A handler failure, a result past <see cref="SpoMiddleTierOptions.MaxActionResultBytes"/> or a marker insert that meets a marker written meanwhile
/// rolls the whole block back; in the last case the answer comes from the marker that won. <c>outcome</c> answers an action's id as committed with no
/// rows, since an action has no change-set entries.
/// </remarks>
internal sealed class ActionOperation(SpoMiddleTierOptions options, RemoteAllowlist allowlist)
{
    public void Register(RemoteOperations operations) => operations.Set(RemoteRoute.Action, RunAsync);

    private async ValueTask<byte[]> RunAsync(RemoteRequest request, CancellationToken ct)
    {
        var call = (ActionCall)request.Body;
        // Safe: the pipeline hashes the body of every action.
        var hash = request.BodyHash!;
        var name = call.Action.Name;
        var key = RequestLog.KeyOf(request, request.RequestId);
        var space = ReadOperations.SpaceOf(request, allowlist);

        if (await RequestLog.ReadAsync(space, key, ct).ConfigureAwait(false) is { } known)
            return FromMarker(known, name, hash, request.RequestId);

        var context = new SpoActionContext(space, request.Identity, request.Http.User, name, request.RequestId);
        var collided = false;
        try
        {
            var answer = await space.ExecuteInTransactionAsync(async _ =>
            {
                var result = await call.Action.RunAsync(context, call.Arguments, ct).ConfigureAwait(false);
                // Stored whole or not at all: a longer result fails the action, so a repeat never answers a cut or missing result.
                if (result.Length > options.MaxActionResultBytes)
                    throw RemoteError.Limit(StatusCodes.Status400BadRequest, nameof(SpoMiddleTierOptions.MaxActionResultBytes));
                try
                {
                    await RequestLog.WriteActionAsync(space, key, name, hash, Encoding.UTF8.GetString(result), ct).ConfigureAwait(false);
                }
                catch (Exception failure) when (failure is not OperationCanceledException)
                {
                    collided = true;
                    throw;
                }
                return result;
            }, null, ct).ConfigureAwait(false);
            // The action's ObjectSpace is never committed again: edits it left pending are dropped, loudly, as after a commit (card P1.F26.26).
            CommitOperation.DiscardPending(request, space);
            return answer;
        }
        catch (SpoAfterCommitException)
        {
            CommitOperation.DiscardPending(request, space);
            // The block is durable with its marker; only an after-commit hook failed. The answer is the stored result.
            if (await CommitOperation.InFreshSpaceAsync(request, allowlist, s => RequestLog.ReadAsync(s, key, ct), ct).ConfigureAwait(false) is not { Void: false } written)
                throw;
            return FromMarker(written, name, hash, request.RequestId);
        }
        catch (Exception failure) when (collided && failure is not OperationCanceledException)
        {
            // The marker insert met a marker written meanwhile (a concurrent repeat, or outcome's void marker); the block rolled back.
            if (await CommitOperation.InFreshSpaceAsync(request, allowlist, s => RequestLog.ReadAsync(s, key, ct), ct).ConfigureAwait(false) is not { } winner)
                throw;
            return FromMarker(winner, name, hash, request.RequestId);
        }
    }

    // The stored result of the same action with the same body; any other marker under this id is a typed error.
    private static byte[] FromMarker(RequestMarker marker, string name, string hash, Guid requestId)
    {
        if (marker.Void)
            throw new RemoteError(StatusCodes.Status409Conflict, new SpoWireError { Code = RemoteErrorCodes.RequestVoided, RequestId = requestId });
        if (marker.ActionResult is not { } result || !string.Equals(marker.ActionName, name, StringComparison.Ordinal)
            || !string.Equals(marker.BodyHash, hash, StringComparison.Ordinal))
            throw new RemoteError(StatusCodes.Status409Conflict, new SpoWireError { Code = RemoteErrorCodes.RequestReused, RequestId = requestId });
        return Encoding.UTF8.GetBytes(result);
    }
}
