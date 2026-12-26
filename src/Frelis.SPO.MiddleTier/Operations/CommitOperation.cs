using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Remote;
using Frelis.SPO.Hosting;
using Frelis.SPO.MiddleTier.Pipeline;

namespace Frelis.SPO.MiddleTier.Operations;

/// <summary>
/// The <c>commit</c> and <c>outcome</c> routes (D-164, card P1.F26.9). A commit reads the caller's marker for its request id first: a committed marker
/// with the same body hash answers from the marker with the current rows of the accepted keys, another hash is <c>SPO1222</c>, a void marker is
/// <c>SPO1223</c>. Without a marker the change set is applied by the request's server ObjectSpace, and the committed marker is written inside the
/// commit's transaction, just before it commits. <c>outcome</c> answers committed (with the answer per entry a repeat gets, card P1.F26.36), not
/// committed, or, for an id it does not know, writes a void marker under the caller's key so that a commit still running with that id fails on the
/// key and rolls back.
/// </summary>
/// <remarks>
/// <para>A marker insert that meets an existing marker (a void one from <c>outcome</c>, or a concurrent commit with the same id) rolls the whole commit
/// back; the answer then comes from the marker that won. A commit that writes nothing leaves no marker, so a lost answer to it is voided by
/// <c>outcome</c> and the client reports it not done (<c>SPO1223</c>); nothing was written either way. Every failure of the commit itself (a refused
/// field, a hook's rejection, a conflict, a lock timeout or deadlock) rolls back with the marker, so a repeat runs the request again.</para>
/// <para>An <c>OnSaved</c> or <c>OnDeleted</c> hook that throws after the commit is durable does not turn the answer into an error: the answer is
/// built from the marker, as for a repeat. Rows of entities not exposed for <see cref="SpoRemoteAccess.Read"/> never travel in an answer: an entry's
/// row is answered as hidden and a created row is left out.</para>
/// <para>What an <c>OnSaved</c> or <c>OnDeleted</c> hook changes after the commit is a change for a next commit, and a request has none: it is
/// discarded before the answer is written and logged at Warning, never committed (D-164 (6), card P1.F26.20). Server-side changes belong in
/// <c>OnSavingServer</c>.</para>
/// </remarks>
internal sealed class CommitOperation(SpoMiddleTierOptions options, RemoteAllowlist allowlist)
{
    private static readonly Action<ILogger, Exception?> ServerChangesDiscarded = LoggerMessage.Define(
        LogLevel.Warning, new EventId(3, "ServerChangesDiscarded"),
        "A server OnSaved or OnDeleted hook left changes pending after a middle-tier commit; they were discarded, not committed. Make server-side changes in OnSavingServer.");

    public void Register(RemoteOperations operations)
    {
        operations.Set(RemoteRoute.Commit, CommitAsync);
        operations.Set(RemoteRoute.Outcome, OutcomeAsync);
    }

    private async ValueTask<byte[]> CommitAsync(RemoteRequest request, CancellationToken ct)
    {
        var set = (SpoChangeSet)request.Body;
        // Safe: the pipeline hashes the body of every commit.
        var hash = request.BodyHash!;
        var key = RequestLog.KeyOf(request, set.RequestId);
        var space = ReadOperations.SpaceOf(request, allowlist);

        if (await RequestLog.ReadAsync(space, key, ct).ConfigureAwait(false) is { } known)
            return Write(await FromMarkerAsync(space, set.RequestId, known, hash, ct).ConfigureAwait(false));

        // Safe: MapSpoMiddleTier refuses a model without the request log.
        var table = space.RequestLogTable!;
        var collided = false;
        SpoRemoteCommitAnswer answer;
        try
        {
            answer = await space.ApplyChangeSetAsync(true, set, async (accepted, token) =>
            {
                try
                {
                    await RequestLog.WriteCommittedAsync(accepted, table, key, hash, space.RequestLogNow, token).ConfigureAwait(false);
                }
                catch (Exception failure) when (failure is not OperationCanceledException)
                {
                    collided = true;
                    throw;
                }
            }, ct, options.MaxFailedCommitsPerUpload).ConfigureAwait(false);
        }
        catch (SpoAfterCommitException)
        {
            // The commit is durable and its marker exists; only an after-commit hook failed. The answer comes from the marker.
            DiscardPending(request, space);
            if (await InFreshSpaceAsync(request, allowlist, s => RequestLog.ReadAsync(s, key, ct), ct).ConfigureAwait(false) is not { Void: false } written)
                throw;
            return Write(await InFreshSpaceAsync(request, allowlist, s => FromMarkerAsync(s, set.RequestId, written, hash, ct), ct).ConfigureAwait(false));
        }
        catch (Exception failure) when (collided && failure is not OperationCanceledException)
        {
            // The marker insert met a marker written meanwhile; the commit rolled back. The request's ObjectSpace holds the failed commit, so a
            // fresh one reads the winner under the same context.
            if (await InFreshSpaceAsync(request, allowlist, s => RequestLog.ReadAsync(s, key, ct), ct).ConfigureAwait(false) is not { } winner)
                throw;
            return Write(await InFreshSpaceAsync(request, allowlist, s => FromMarkerAsync(s, set.RequestId, winner, hash, ct), ct).ConfigureAwait(false));
        }
        // Card P1.F5d.10: an upload that is gone may be one the same request claimed a moment ago; then its marker holds the answer.
        catch (SpoFileStoreException gone) when (gone.Code == SpoFileStoreException.ContentNotStored)
        {
            if (await InFreshSpaceAsync(request, allowlist, s => RequestLog.ReadAsync(s, key, ct), ct).ConfigureAwait(false) is not { } winner)
                throw;
            return Write(await InFreshSpaceAsync(request, allowlist, s => FromMarkerAsync(s, set.RequestId, winner, hash, ct), ct).ConfigureAwait(false));
        }
        // Card P1.F26.24b: a key held by a soft-deleted row is SPO1071, as locally, only for a caller who may read that row (its class exposed for
        // read, the row through the caller's filters); for any other it stays the plain unique violation, so a hidden row cannot be probed.
        catch (SpoObjectSpaceException held) when (held.Code == SpoObjectSpaceException.IdHeldByDeletedRow && EntryOf(set, space, held) is { } index)
        {
            var entry = set.Entries[index];
            if (allowlist.Allows(entry.Entity, SpoRemoteAccess.Read) && await InFreshSpaceAsync(request, allowlist, async s =>
                    (await s.ServerRefreshAsync(true, new SpoRemoteRefresh { Entity = entry.Entity, Keys = [entry.Key] }, ct).ConfigureAwait(false)).Rows.Count > 0,
                    ct).ConfigureAwait(false))
                throw new RemoteError(StatusCodes.Status409Conflict, new SpoWireError { Code = held.Code, Entity = entry.Entity, Index = index });
            // Byte for byte the answer of a key a live row holds: the unique violation, without an entry index.
            throw;
        }
        // Card P1.F26.24b: a failure that names a row the caller sent travels with that entry's index, so the client names its own object.
        catch (Exception failure) when (!collided && failure is not OperationCanceledException && EntryOf(set, space, failure) is { } index)
        {
            throw new RemoteEntryFailure(index, failure);
        }
        DiscardPending(request, space);
        return Write(Exposed(answer, index => set.Entries[index].Entity));
    }

    // The entry of the change set whose row a commit failure names by its class and key (a conflict, a lost row, a delete blocked by referrers, a
    // key held by a soft-deleted row): the first row entry of that class and key; for a lost row, which names no class, the only row entry with
    // that key. Null when the caller did not send that row, so nothing it did not send is ever named. A constraint violation gets no index: a
    // unique violation must answer the same whether a live or a hidden soft-deleted row holds the key.
    private static int? EntryOf(SpoChangeSet set, SpoObjectSpace space, Exception failure)
    {
        var (entity, key) = failure switch
        {
            SpoConcurrencyException conflict => (conflict.Entity, conflict.Key),
            SpoReferencedObjectException referenced => (referenced.Entity, referenced.Key),
            SpoObjectSpaceException { Code: SpoObjectSpaceException.IdHeldByDeletedRow, InnerException: SpoConstraintViolationException unique } held => (unique.Entity, held.Key),
            SpoObjectSpaceException { Code: SpoObjectSpaceException.RowMissing } missing => (null, missing.Key),
            _ => ((string?)null, (SpoKeyValue?)null),
        };
        if (key is not { } named)
            return null;
        int? found = null;
        for (var i = 0; i < set.Entries.Count; i++)
        {
            var change = set.Entries[i];
            if (change is SpoChangeLink or SpoChangeUnlink || space.Model.FindEntity(change.Entity) is not { KeyColumns.Count: 1 } info
                || (entity is not null && !string.Equals(info.Metadata.ClrName, entity, StringComparison.Ordinal)))
                continue;
            object? sent;
            try
            {
                sent = change.Key.ToClr(info.PropertyAt(info.KeyColumns[0]));
            }
            catch (SpoWireException)
            {
                continue;
            }
            if (sent is null || new SpoKeyValue(sent) != named)
                continue;
            if (entity is not null)
                return i;
            if (found is not null)
                return null;
            found = i;
        }
        return found;
    }

    // After a commit nothing of the request's ObjectSpace is ever committed again: what the after-commit hooks left pending is dropped, loudly.
    internal static void DiscardPending(RemoteRequest request, SpoObjectSpace space)
    {
        if (!space.IsModified)
            return;
        space.Rollback();
        if (request.Http.RequestServices.GetService<ILoggerFactory>() is { } loggers)
            ServerChangesDiscarded(loggers.CreateLogger(RemotePipeline.LogCategory), null);
    }

    private async ValueTask<byte[]> OutcomeAsync(RemoteRequest request, CancellationToken ct)
    {
        var asked = ((SpoRemoteOutcomeRequest)request.Body).RequestId;
        var key = RequestLog.KeyOf(request, asked);
        if (request.OutcomeStatusOnly)
        {
            // The caller was authenticated and authorized for its own existing marker only. Do not replay rows or create markers here.
            var factory = request.Http.RequestServices.GetRequiredService<ISpoObjectSpaceFactory>();
            var scope = request.Identity.TenantId is { } tenant ? SpoTenantScope.ForTenant(tenant) : default;
            await using var statusSpace = factory.CreateSystemObjectSpace("locked request outcome status", scope);
            var existing = await RequestLog.ReadAsync((SpoObjectSpace)statusSpace, key, ct).ConfigureAwait(false);
            if (existing is null)
                throw RemoteError.Of(StatusCodes.Status403Forbidden, RemoteErrorCodes.IdentityRefused);
            return WriteOutcome(new SpoRemoteOutcome { Status = existing.Void ? SpoRemoteOutcomeStatus.NotCommitted : SpoRemoteOutcomeStatus.Committed });
        }
        var space = ReadOperations.SpaceOf(request, allowlist);
        var marker = await RequestLog.ReadAsync(space, key, ct).ConfigureAwait(false);
        if (marker is null)
        {
            // The marker of a commit that old may be purged already, so "voided" would be a guess: the id is refused as for a commit.
            if (RemotePipeline.OutlivesItsMarker(asked, options.RequestLogRetention))
                throw RemoteError.Of(StatusCodes.Status400BadRequest, RemoteErrorCodes.RequestIdNotFresh);
            if (await RequestLog.TryWriteVoidAsync(space, key, ct).ConfigureAwait(false))
                return WriteOutcome(new SpoRemoteOutcome { Status = SpoRemoteOutcomeStatus.Voided });
            // A marker appeared between the read and the insert: it answers.
            marker = await RequestLog.ReadAsync(space, key, ct).ConfigureAwait(false)
                ?? throw new InvalidOperationException("The request log refused a void marker without holding one.");
        }
        if (marker.Void)
            return WriteOutcome(new SpoRemoteOutcome { Status = SpoRemoteOutcomeStatus.NotCommitted });
        // Without a company in company mode (the factory's outcome call) no row is read: the answer is the status alone.
        if (request.CompanyIds.Count == 0 && space.Model.CompanyMode)
            return WriteOutcome(new SpoRemoteOutcome { Status = SpoRemoteOutcomeStatus.Committed });
        // Card P1.F26.36: the answer per entry a repeat of the commit gets, so the client decodes it as a commit answer (an unchanged entry stays
        // unchanged, the rows server hooks created arrive).
        var replay = await ReplayAsync(space, marker, ct).ConfigureAwait(false);
        return WriteOutcome(new SpoRemoteOutcome { Status = SpoRemoteOutcomeStatus.Committed, Entries = replay.Entries, Created = replay.Created });
    }

    // A committed marker with the same body answers with the current rows; another body, or a void marker, is a typed error.
    private async Task<SpoRemoteCommitAnswer> FromMarkerAsync(SpoObjectSpace space, Guid requestId, RequestMarker marker, string hash, CancellationToken ct)
    {
        if (marker.Void)
            throw new RemoteError(StatusCodes.Status409Conflict, new SpoWireError { Code = RemoteErrorCodes.RequestVoided, RequestId = requestId });
        // An action's marker (card P1.F26.11) is another request under that id, whatever its body was.
        if (marker.ActionName is not null || !string.Equals(marker.BodyHash, hash, StringComparison.Ordinal))
            throw new RemoteError(StatusCodes.Status409Conflict, new SpoWireError { Code = RemoteErrorCodes.RequestReused, RequestId = requestId });
        return await ReplayAsync(space, marker, ct).ConfigureAwait(false);
    }

    // The answer of a committed request rebuilt from its marker: refresh semantics, read now under the caller's filters and field grants. An entry that
    // wrote nothing is unchanged, a link entry saved, a hard delete saved without a row; any other written row is saved with its current row, or saved
    // and hidden when it is gone or the caller may no longer read it. Rows server hooks created come back as created rows, when still readable.
    private async Task<SpoRemoteCommitAnswer> ReplayAsync(SpoObjectSpace space, RequestMarker marker, CancellationToken ct)
    {
        var wanted = new Dictionary<Guid, List<SpoWireValue>>();
        foreach (var entry in marker.Accepted)
            if (NeedsRow(space, entry) && allowlist.Allows(entry.Entity, SpoRemoteAccess.Read))
            {
                if (!wanted.TryGetValue(entry.Entity, out var keys))
                    wanted[entry.Entity] = keys = [];
                keys.Add(entry.Key);
            }

        var current = new Dictionary<(Guid Entity, string Key), SpoRemoteRow>();
        foreach (var (entity, keys) in wanted)
        {
            try
            {
                var rows = await space.ServerRefreshAsync(true, new SpoRemoteRefresh { Entity = entity, Keys = keys }, ct).ConfigureAwait(false);
                foreach (var row in rows.Rows)
                    current[(entity, KeyText(row.Key))] = row;
            }
            catch (SpoAccessDeniedException)
            {
                // A caller who may write the class but not read it: the commit was made, and its rows are answered as hidden, as the first answer did.
            }
        }

        var answers = new List<SpoRemoteEntryAnswer>();
        List<SpoRemoteRow>? created = null;
        foreach (var entry in marker.Accepted)
        {
            var row = current.GetValueOrDefault((entry.Entity, KeyText(entry.Key)));
            if (entry.Index < 0)
            {
                if (row is not null)
                    (created ??= []).Add(row with { Entity = row.Entity ?? entry.Entity });
                continue;
            }
            var status = !entry.Written ? SpoRemoteEntryStatus.Unchanged
                : !NeedsRow(space, entry) || row is not null ? SpoRemoteEntryStatus.Saved
                : SpoRemoteEntryStatus.SavedHidden;
            answers.Add(new SpoRemoteEntryAnswer { Index = entry.Index, Status = status, Row = status == SpoRemoteEntryStatus.Saved ? row : null });
        }
        var answer = new SpoRemoteCommitAnswer { Entries = answers, Created = created };
        return Exposed(answer, index => EntityOfIndex(marker, index));
    }

    // A written row entry has a row to read back, except a link and a hard delete.
    private static bool NeedsRow(SpoObjectSpace space, RequestLogEntry entry) =>
        entry.Written && entry.Operation switch
        {
            ServerAcceptedOperation.Link or ServerAcceptedOperation.Unlink => false,
            ServerAcceptedOperation.Delete => space.ServerKeepsDeletedRows(entry.Entity),
            _ => true,
        };

    private static Guid EntityOfIndex(RequestMarker marker, int index) => marker.Accepted.First(e => e.Index == index).Entity;

    // D-164: rows of an answer are of entities exposed for read only. An entry's row of any other entity is answered as hidden (it leaves the client's
    // ObjectSpace), and a created row of one is left out.
    private SpoRemoteCommitAnswer Exposed(SpoRemoteCommitAnswer answer, Func<int, Guid> entityOf)
    {
        var entries = answer.Entries.Select(e => e.Row is not null && !allowlist.Allows(entityOf(e.Index), SpoRemoteAccess.Read)
            ? e with { Status = SpoRemoteEntryStatus.SavedHidden, Row = null }
            : e).ToList();
        var created = answer.Created?.Where(r => r.Entity is { } entity && allowlist.Allows(entity, SpoRemoteAccess.Read)).ToList();
        return answer with { Entries = entries, Created = created is { Count: > 0 } ? created : null };
    }

    // A key in one canonical text, whether it came from the database or from the marker's JSON.
    private static string KeyText(SpoWireValue key) => JsonSerializer.Serialize(key, RequestLogJsonContext.Default.SpoWireValue);

    // A second ObjectSpace of the request's identity, for the reads after the request's own ObjectSpace failed or committed.
    internal static async Task<T> InFreshSpaceAsync<T>(RemoteRequest request, RemoteAllowlist allowlist, Func<SpoObjectSpace, Task<T>> work, CancellationToken ct)
    {
        var scope = request.Http.RequestServices.GetRequiredService<IServiceScopeFactory>().CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            scope.ServiceProvider.GetRequiredService<SpoScopeOverride>().Set(request.Context, ct);
            // Safe: the scoped ObjectSpace of the default layer is the Core ObjectSpace, as in ReadOperations.SpaceOf.
            var space = (SpoObjectSpace)scope.ServiceProvider.GetRequiredService<ISpoObjectSpace>();
            space.RunningSide = SpoHookSide.Server;
            space.RevealsRowsOf = entity => allowlist.Allows(entity, SpoRemoteAccess.Read); // as ReadOperations.SpaceOf
            return await work(space).ConfigureAwait(false);
        }
    }

    private static byte[] Write(SpoRemoteCommitAnswer answer) => SpoWireJson.Write(answer, SpoWireJsonContext.Default.SpoRemoteCommitAnswer);

    private static byte[] WriteOutcome(SpoRemoteOutcome outcome) => SpoWireJson.Write(outcome, SpoWireJsonContext.Default.SpoRemoteOutcome);
}
