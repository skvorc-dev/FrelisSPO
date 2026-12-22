using System.Security.Cryptography;
using System.Text;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Files;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Files;
using Frelis.SPO.Core.Remote;

namespace Frelis.SPO.Core.ObjectSpace;

/// <summary>What a server allows of uploads (card P1.F5d.10).</summary>
/// <param name="MaxBytes">The largest content of one upload.</param>
/// <param name="MaxPending">The most unclaimed uploads one user may have.</param>
/// <param name="MaxPendingBytes">The most bytes the unclaimed uploads of one user may hold together.</param>
/// <param name="Lifetime">How long an upload can be claimed.</param>
internal readonly record struct ServerUploadBounds(long MaxBytes, int MaxPending, long MaxPendingBytes, TimeSpan Lifetime);

/// <summary>The bound of <see cref="ServerUploadBounds"/> an upload met.</summary>
internal enum ServerUploadBound
{
    Bytes,
    PendingCount,
    PendingBytes,
}

/// <summary>An upload past a bound of the server; nothing of it is kept.</summary>
internal sealed class SpoServerUploadLimitException(ServerUploadBound bound) : Exception
{
    public ServerUploadBound Bound { get; } = bound;
}

// Uploads through the middle tier (D-90, card P1.F5d.10). The content comes in through the same intake as a local file, waits in two system
// tables under the uploading user, tenant and company, and a commit claims it once, in its own transaction. Whoever may not claim an upload
// learns nothing: unknown, expired, used and somebody else's answer alike.
internal sealed partial class SpoObjectSpace
{
    // The upload each new file of a remote ObjectSpace names in its commit.
    private Dictionary<SpoFileBase, Guid>? RemoteUploads => fileWork?.Uploads;

    private Guid? UploadOf(SPOLiteObject entity) => entity is SpoFileBase file && RemoteUploads?.TryGetValue(file, out var upload) == true ? upload : null;

    // ---- Client ----

    private async ValueTask<SpoFileBase> UploadFileAsync(bool async, Type type, Stream content, string fileName, string? mimeType,
        CancellationToken cancellationToken, Action<Tracked>? onCreated = null)
    {
        RefuseNested("FromStream");
        ObjectDisposedException.ThrowIf(disposed, this);
        ThrowIfDiscarded();
        if (!async && IsBrowserHost)
            throw new SpoObjectSpaceException(SpoObjectSpaceException.SyncCallInBrowser, Resources.CoreMessages.ObjectSpaceSyncCallInBrowser("FromStreamAsync"));
        var info = InfoFor(type);
        if (model.FileStorage is null)
            throw FileErrors.Store(SpoFileStoreException.NoStore, string.Empty);
        SpoRemoteUploadAnswer answer;
        var nested = Enter(CallKind.Read, "FromStream");
        try
        {
            var ct = await BeginReadCallAsync(nested, cancellationToken, async, "FromStreamAsync").ConfigureAwait(false);
            var request = new SpoRemoteUploadRequest { Entity = info.Metadata.Id.Value, FileName = fileName, MimeType = mimeType };
            answer = await remote!.UploadAsync(async, request, content, ct).ConfigureAwait(false); // Safe: asked for a remote one only
        }
        finally
        {
            Leave(nested);
        }
        var file = (SpoFileBase)CreateCore(type, key: null, onCreated: onCreated);
        (file.FileName, file.MimeType) = (fileName, answer.MimeType);
        file.SpoSetContent(answer.Size, answer.Sha256, string.Empty);
        if (file is SpoImage image)
            image.SpoSetPixels(answer.Width, answer.Height);
        ((fileWork ??= new()).Uploads ??= new(ReferenceEqualityComparer.Instance))[file] = answer.Upload;
        return file;
    }

    // ---- Server: taking an upload in ----

    // The CLR class of a class a client may create, as its own factory makes it.
    private static Type ClassOf(EntityInfo info) => info.Metadata.CreateInstance!().GetType(); // Safe: asked for a usable class only

    private (FileStorage Storage, EntityInfo Uploads, EntityInfo Pieces) UploadStorage() =>
        model.FileStorage is { Stores: not null } storage && model.FileUploads is { } uploads
            ? (storage, uploads.Rows, uploads.Pieces)
            : throw FileErrors.Store(SpoFileStoreException.NoStore, string.Empty);

    // The user as the tables keep it: any length fits, the identity is not at rest, and no collation makes two users one.
    private string UploadUser() => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Context.UserId ?? string.Empty)));

    private Guid UploadCompany() => model.CompanyMode ? Context.CurrentCompanyId ?? Guid.Empty : Guid.Empty;

    /// <summary>
    /// Takes the content of one upload in: the size, type and scanner checks of a local file, while it is read, then the pieces and the row that
    /// a commit of the same user, tenant and company can claim until it expires.
    /// </summary>
    /// <exception cref="SpoServerUploadLimitException">A bound of the server; nothing is kept.</exception>
    internal async Task<SpoRemoteUploadAnswer> ServerUploadAsync(SpoRemoteUploadRequest request, Stream content, ServerUploadBounds bounds, CancellationToken ct)
    {
        if (model.FindEntity(request.Entity) is not { IsUsable: true } info || !FileOwnership.IsFile(new Abstractions.Metadata.EntityId(RootIdOf(info)))
            || string.IsNullOrWhiteSpace(request.FileName))
            throw Invalid();
        var (storage, uploads, pieces) = UploadStorage();
        var type = ClassOf(info);
        var held = await UploadStepAsync("ServerUpload", async token => await PendingUploadsAsync(uploads, token), ct);
        if (held.Count >= bounds.MaxPending)
            throw new SpoServerUploadLimitException(ServerUploadBound.PendingCount);
        var room = bounds.MaxPendingBytes - held.Bytes;
        if (room <= 0)
            throw new SpoServerUploadLimitException(ServerUploadBound.PendingBytes);
        var most = Math.Min(bounds.MaxBytes, room);
        var declared = storage.Limits.And(FileDeclarations.LimitsOf(info.Metadata));
        StagedContent staged;
        try
        {
            staged = await TakeInAsync(true, storage, type, content,
                new FileDescription(request.FileName, request.MimeType, typeof(SpoImage).IsAssignableFrom(type)), ct, most);
        }
        catch (SpoFileRejectedException refused) when (refused.Reason == SpoFileRejection.TooLarge && (declared.MaxSize is not { } own || own > most))
        {
            // The server's bound was the narrower one, so it is the one to name.
            throw new SpoServerUploadLimitException(most == bounds.MaxBytes ? ServerUploadBound.Bytes : ServerUploadBound.PendingBytes);
        }
        using (staged)
        {
            var id = await UploadStepAsync("ServerUpload", token => StoreUploadAsync(uploads, pieces, info, staged, bounds, token), ct);
            return new SpoRemoteUploadAnswer { Upload = id, Size = staged.Size, Sha256 = staged.Sha256, MimeType = staged.MimeType, Width = staged.Width, Height = staged.Height };
        }
    }

    private async Task<T> UploadStepAsync<T>(string call, Func<CancellationToken, ValueTask<T>> step, CancellationToken ct)
    {
        var nested = Enter(CallKind.Commit, call);
        try
        {
            var token = await BeginCommitCallAsync(nested, ct, true, call + "Async").ConfigureAwait(false);
            await EnsureOpenAsync(true, token);
            return await step(token);
        }
        catch (Exception failure) when (LockError(failure) is { } locked)
        {
            throw locked;
        }
        finally
        {
            Leave(nested);
        }
    }

    private static SpoPredicate Equal(EntityInfo info, int field, object value) =>
        new SpoComparisonPredicate(info.Table.Columns[info.FindColumnByNumber(field)].Name, SpoComparisonOperator.Equal, value);

    // The caller's uploads in the tenant of the context, around the query filters: the row says whose it is.
    private async ValueTask<IReadOnlyList<IReadOnlyList<object?>>> UploadRowsAsync(EntityInfo uploads, SpoPredicate where, int[] columns, CancellationToken ct) =>
        await UnfilteredRowsAsync(true, uploads, where, columns, null, ct);

    private async ValueTask<(int Count, long Bytes)> PendingUploadsAsync(EntityInfo uploads, CancellationToken ct)
    {
        var rows = await UploadRowsAsync(uploads, Equal(uploads, UploadUserNumber, UploadUser()),
            [uploads.FindColumnByNumber(UploadSizeNumber), uploads.FindColumnByNumber(UploadExpiresNumber)], ct);
        var now = model.UtcNow();
        var pending = rows.Where(row => AsUtc((DateTime)row[1]!) > now).ToList(); // Safe: both columns are required
        return (pending.Count, pending.Sum(static row => Convert.ToInt64(row[0], System.Globalization.CultureInfo.InvariantCulture)));
    }

    private static DateTime AsUtc(DateTime value) => value.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(value, DateTimeKind.Utc) : value.ToUniversalTime();

    private const int UploadUserNumber = 1;
    private const int UploadCompanyNumber = 2;
    private const int UploadClassNumber = 3;
    private const int UploadMimeNumber = 4;
    private const int UploadSizeNumber = 5;
    private const int UploadHashNumber = 6;
    private const int UploadWidthNumber = 7;
    private const int UploadHeightNumber = 8;
    private const int UploadExpiresNumber = 9;
    private const int UploadFailedNumber = 10;

    private async ValueTask<Guid> StoreUploadAsync(EntityInfo uploads, EntityInfo pieces, EntityInfo file, StagedContent staged, ServerUploadBounds bounds,
        CancellationToken ct)
    {
        var transaction = await connection.BeginTransactionAsync(new SpoTransactionStart(model.LockWait), ct);
        await using (transaction)
        {
            // What the same user let expire goes first, so it neither counts nor waits for the maintenance.
            await RemoveExpiredUploadsAsync(true, transaction, Equal(uploads, UploadUserNumber, UploadUser()), model.UtcNow(), ct);
            var held = await PendingUploadsAsync(uploads, ct);
            if (held.Count >= bounds.MaxPending)
                throw new SpoServerUploadLimitException(ServerUploadBound.PendingCount);
            if (staged.Size > bounds.MaxPendingBytes - held.Bytes)
                throw new SpoServerUploadLimitException(ServerUploadBound.PendingBytes);
            var id = SpoGuid.NewVersion7(model.TimeProvider);
            var values = new object?[uploads.Table.Columns.Count];
            values[uploads.KeyColumns[0]] = id;
            foreach (var (number, value) in new (int, object?)[]
            {
                (UploadUserNumber, UploadUser()), (UploadCompanyNumber, UploadCompany()), (UploadClassNumber, file.Metadata.Id.Value),
                (UploadMimeNumber, staged.MimeType), (UploadSizeNumber, staged.Size), (UploadHashNumber, staged.Sha256),
                (UploadWidthNumber, staged.Width), (UploadHeightNumber, staged.Height), (UploadExpiresNumber, model.UtcNow() + bounds.Lifetime), (UploadFailedNumber, 0),
            })
                values[uploads.FindColumnByNumber(number)] = value;
            TraceAs(Diagnostics.SpoTraceOperation.Insert, uploads);
            await rowScope.InsertAsync(connection, transaction, uploads.Table, values, null, ct);
            await InsertPiecesAsync(true, transaction, pieces, id, staged, null, ct); // the upload tables are not company-owned
            await transaction.CommitAsync(ct);
            return id;
        }
    }

    // ---- Server: claiming ----

    // The content of every upload a change set names, taken back out of the tables in front of the commit. The row decides who may.
    private async ValueTask<StagedContent> OpenUploadAsync(EntityInfo file, Guid id, CancellationToken ct)
    {
        var (storage, uploads, pieces) = UploadStorage();
        var row = await UploadStepAsync("ApplyChangeSet", async token =>
        {
            var rows = await UploadRowsAsync(uploads, Equal(uploads, Schema.BaseFieldNumbers.Id, id),
            [
                uploads.FindColumnByNumber(UploadUserNumber), uploads.FindColumnByNumber(UploadCompanyNumber), uploads.FindColumnByNumber(UploadClassNumber),
                uploads.FindColumnByNumber(UploadSizeNumber), uploads.FindColumnByNumber(UploadHashNumber), uploads.FindColumnByNumber(UploadExpiresNumber),
            ], token);
            return rows.Count == 1 ? rows[0] : null;
        }, ct);
        if (row is null || !string.Equals((string?)row[0], UploadUser(), StringComparison.Ordinal) || AsGuid(row[1]) != UploadCompany()
            || AsGuid(row[2]) != file.Metadata.Id.Value || AsUtc((DateTime)row[5]!) <= model.UtcNow()) // Safe: required columns
            throw NoUpload();
        var (size, sha256) = (Convert.ToInt64(row[3], System.Globalization.CultureInfo.InvariantCulture), (byte[])row[4]!);
        var source = new DatabaseContentStream((_, seq, token) => ReadUploadPieceAsync(pieces, id, seq, token), size, NoUpload);
        await using (source)
        {
            var staged = await FileStaging.StageAsync(source, new FileDescription(string.Empty, Image: typeof(SpoImage).IsAssignableFrom(ClassOf(file))),
                storage.Limits, storage.Staging(model.FileTablePrefix), ct);
            if (staged.Size == size && staged.Sha256.AsSpan().SequenceEqual(sha256))
                return staged;
            staged.Dispose();
            throw FileErrors.Store(SpoFileStoreException.ContentMismatch, string.Empty);
        }
    }

    private static Guid AsGuid(object? value) => value is Guid id ? id : Guid.Parse((string)value!); // Safe: a required column

    private static SpoFileStoreException NoUpload() => FileErrors.Store(SpoFileStoreException.ContentNotStored, string.Empty);

    private async ValueTask<byte[]?> ReadUploadPieceAsync(EntityInfo pieces, Guid id, int seq, CancellationToken ct) =>
        await UploadStepAsync("ApplyChangeSet", async token =>
        {
            var rows = await PieceRowsAsync(true, pieces, id, seq, pieces.FindColumnByNumber(FilesModule.ContentDataNumber), token);
            return rows.Count == 0 ? null : rows[0][0] as byte[];
        }, ct);

    // After a commit that used these uploads failed for good: counted outside the failed transaction, in a short one of its own, so the count
    // survives the rollback. The upload that reaches the bound is consumed, its row and pieces deleted. Bookkeeping never hides the failure.
    private async Task CountFailedUploadCommitsAsync(IReadOnlyList<Guid> used, int bound)
    {
        if (connection is null || disposed || model.FileUploads is null)
            return;
        try
        {
            var (_, uploads, pieces) = UploadStorage();
            foreach (var id in used.Distinct()) // a change set that names an upload twice counts one failed commit
            {
                var rows = await UploadRowsAsync(uploads, Equal(uploads, Schema.BaseFieldNumbers.Id, id), [uploads.FindColumnByNumber(UploadFailedNumber)], CancellationToken.None);
                if (rows.Count != 1)
                    continue; // claimed by a commit that succeeded meanwhile, or gone
                var failed = Convert.ToInt32(rows[0][0], System.Globalization.CultureInfo.InvariantCulture) + 1;
                var transaction = await connection.BeginTransactionAsync(new SpoTransactionStart(model.LockWait), CancellationToken.None);
                await using (transaction)
                {
                    if (failed >= bound)
                    {
                        TraceAs(Diagnostics.SpoTraceOperation.Delete, uploads);
                        await rowScope.DeleteAsync(connection, transaction, uploads.Table, new SpoKeyValue(id), null, null, CancellationToken.None);
                        await DeletePiecesAsync(true, transaction, pieces, id, CancellationToken.None);
                    }
                    else
                    {
                        TraceAs(Diagnostics.SpoTraceOperation.Update, uploads);
                        await rowScope.UpdateAsync(connection, transaction, uploads.Table, new SpoKeyValue(id),
                            [new SpoColumnValue(uploads.Table.Columns[uploads.FindColumnByNumber(UploadFailedNumber)].Name, failed)], null, null, CancellationToken.None, operation: null);
                    }
                    await transaction.CommitAsync(CancellationToken.None);
                }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The commit's own failure is the one to report; the upload stays claimable until it expires.
        }
    }

    // Inside the commit's transaction: the row goes with the commit that uses it. A row that is gone was used by another one.
    private async ValueTask ClaimUploadsAsync(bool async, ISpoTransaction transaction, CancellationToken ct)
    {
        if (fileWork?.Claims is not { Count: > 0 } claims)
            return;
        var (_, uploads, pieces) = UploadStorage();
        foreach (var id in claims)
        {
            Checkpoint(ct);
            TraceAs(Diagnostics.SpoTraceOperation.Delete, uploads);
            var gone = async
                ? await rowScope.DeleteAsync(connection, transaction, uploads.Table, new SpoKeyValue(id), null, null, ct)
                : rowScope.Delete(connection, transaction, uploads.Table, new SpoKeyValue(id));
            if (gone == 0)
                throw NoUpload();
            await DeletePiecesAsync(async, transaction, pieces, id, ct);
        }
    }

    // The uploads that expired before <before>, among those <where> picks.
    private async ValueTask<int> RemoveExpiredUploadsAsync(bool async, ISpoTransaction transaction, SpoPredicate? where, DateTime before, CancellationToken ct)
    {
        var (_, uploads, pieces) = UploadStorage();
        var key = uploads.KeyColumns[0];
        var expired = new List<Guid>();
        await foreach (var row in PagedRowsAsync(async, uploads, where, [key, uploads.FindColumnByNumber(UploadExpiresNumber)], ct))
            if (AsUtc((DateTime)row[1]!) < before) // Safe: a required column
                expired.Add(AsGuid(row[0]));
        foreach (var id in expired)
        {
            TraceAs(Diagnostics.SpoTraceOperation.Delete, uploads);
            if (async)
                await rowScope.DeleteAsync(connection, transaction, uploads.Table, new SpoKeyValue(id), null, null, ct);
            else
                rowScope.Delete(connection, transaction, uploads.Table, new SpoKeyValue(id));
            await DeletePiecesAsync(async, transaction, pieces, id, ct);
        }
        return expired.Count;
    }
}
