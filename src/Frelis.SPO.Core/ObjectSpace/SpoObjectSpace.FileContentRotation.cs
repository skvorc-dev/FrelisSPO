using System.Runtime.CompilerServices;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Files;
using Frelis.SPO.Core.Protection;

namespace Frelis.SPO.Core.ObjectSpace;

internal sealed partial class SpoObjectSpace
{
    private sealed record EncryptedFileRow(EntityInfo Entity, Guid Id, Guid ContentId, string Store, long Size, byte[] Hash, byte[]? Name);

    private async IAsyncEnumerable<EncryptedFileRow> EncryptedFileRowsAsync([EnumeratorCancellation] CancellationToken ct)
    {
        foreach (var info in FileRoots())
        {
            int[] columns = [info.KeyColumns[0], info.FindColumnByNumber(FilesModule.ContentIdNumber),
                info.FindColumnByNumber(FileStoreNumber), info.FindColumnByNumber(FileSizeNumber), info.FindColumnByNumber(FileHashNumber),
                info.FindColumnByNumber(FilesModule.OwnerTypeNumber), info.FindColumnByNumber(FilesModule.OwnerFieldNumber),
                info.FindColumnByNumber(FilesModule.ProtectedNameNumber)];
            await foreach (var row in PagedRowsAsync(true, info, null, columns, ct))
            {
                if (row[5] is Guid ownerType && ProtectedFileOf(ownerType, Convert.ToInt32(row[6], System.Globalization.CultureInfo.InvariantCulture)) is not null
                    && row[0] is Guid id && row[2] is string store && row[4] is byte[] hash)
                    yield return new EncryptedFileRow(info, id, row[1] as Guid? ?? id, store,
                        Convert.ToInt64(row[3], System.Globalization.CultureInfo.InvariantCulture), hash, row[7] as byte[]);
            }
        }
    }

    private ValueTask<Stream> OpenRotatingFileAsync(EncryptedFileRow file, FileStoreEntry store, CancellationToken ct) =>
        store.IsDatabase
            ? ValueTask.FromResult<Stream>(new DatabaseContentStream(
                (async, seq, token) => PullPieceAsync(async, file.Entity, file.ContentId, seq, token), ContentFormat.StoredLength(file.Size),
                () => FileErrors.Store(SpoFileStoreException.ContentMismatch, file.Store)))
            : VerifyingStream.OpenAsync(true, store, file.ContentId, ct);

    private async ValueTask<Guid> ReadFileContentKeyAsync(EncryptedFileRow file, CancellationToken ct)
    {
        if (model.FileStorage?.Stores?.TryNamed(file.Store) is not { } store)
            return Guid.Empty;
        try
        {
            await using var stored = await OpenRotatingFileAsync(file, store, ct);
            var header = new byte[ContentFormat.HeaderLength];
            var read = await stored.ReadAtLeastAsync(header, header.Length, throwOnEndOfStream: false, ct);
            return read == header.Length && ContentFormat.TryReadKeyId(header, out var keyId) ? keyId : Guid.Empty;
        }
        catch (Exception ex) when (ex is SpoFileStoreException or IOException or UnauthorizedAccessException)
        {
            // Use the absent key id so unreadable content never counts as unused.
            return Guid.Empty;
        }
    }

    private async ValueTask<bool> RotateFileContentsAsync(KeyChain chain, RotationState state, SpoKeyRotationOptions options, int batches,
        CancellationToken ct)
    {
        var complete = true;
        var inBatch = 0;
        await foreach (var file in EncryptedFileRowsAsync(ct))
        {
            var keyId = await ReadFileContentKeyAsync(file, ct);
            if (state.Destroyed.Contains(keyId))
            {
                state.Erased++;
                continue;
            }
            if (keyId == Guid.Empty && state.Retired.Count > 0)
                state.NotMoved++;
            if (!state.Retired.TryGetValue(keyId, out var retired))
                continue;
            if (inBatch == 0)
            {
                if (options.MaxBatches is { } limit && batches >= limit)
                {
                    state.NotMoved++;
                    complete = false;
                    continue;
                }
                batches++;
            }
            inBatch = (inBatch + 1) % options.BatchSize;
            await RotateFileContentAsync(chain, state, retired, file, ct);
        }
        return complete;
    }

    private async ValueTask RotateFileContentAsync(KeyChain chain, RotationState state, KeyRecord retired, EncryptedFileRow file,
        CancellationToken ct)
    {
        if (!state.Replacements.TryGetValue(retired.Id, out var replacement))
            state.Replacements[retired.Id] = replacement = await chain.GetReplacementAsync(true, connection, KeyTenant, retired, ct);
        if (replacement is null || model.FileStorage is not { Stores: { } stores } storage || stores.TryNamed(file.Store) is not { } store)
        {
            state.NotMoved++;
            return;
        }

        try
        {
            var company = file.Entity.Table.CompanyColumn is null ? Guid.Empty
                : await ReadCompanyAsync(true, file.Entity, new SpoKeyValue(file.Id), null, ct)
                  ?? throw FileErrors.Store(SpoFileStoreException.ContentMismatch, file.Store);
            var source = await OpenRotatingFileAsync(file, store, ct);
            var plain = await DecryptAsync(true, source, file.Entity.Metadata.ClrName, company, file.Id, inCall: true, ct);
            await using var checking = new VerifyingStream(plain, file.Size, file.Hash, file.Store);
            using var staged = await FileStaging.SealAsync(true, checking, file.Size,
                new ContentCipherTransform(replacement, KeyTenant, company, file.Id), storage.Staging(model.FileTablePrefix), ct);
            var next = SpoGuid.NewVersion7(model.TimeProvider);
            if (!store.IsDatabase)
                await VerifyingStream.WriteCheckedAsync(true, store, next, staged, ct);

            var changed = await RunWriteAsync(true, async transaction =>
            {
                var locked = await LockCurrentFileContentAsync(file.Entity, file.Id, file.ContentId, file.Store, ct);
                if (locked is null)
                    return 0;
                if (store.IsDatabase)
                {
                    var pieces = ContentOf(file.Entity);
                    await InsertPiecesAsync(true, transaction, pieces, next, staged,
                        pieces.Table.CompanyColumn is null ? null : company, ct);
                }
                var column = file.Entity.FindColumnByNumber(FilesModule.ContentIdNumber);
                var (table, name) = file.Entity.StoredColumn(column);
                var changes = new List<SpoColumnValue> { new(name, next) };
                var nameColumn = file.Entity.FindColumnByNumber(FilesModule.ProtectedNameNumber);
                if (locked.Value.Name is not { } nameBytes)
                    throw InvalidFileName(file.Entity);
                var field = NameField(file.Entity);
                if (ValueCodec.ReadKeyId(field, nameBytes) == retired.Id)
                {
                    using var old = await chain.GetKeyAsync(true, connection, KeyTenant, retired.Id, ct);
                    if (old.IsDestroyed)
                        throw new SpoContentErasedException(file.Id);
                    var bound = NameBinding(file.Entity, company, file.Id);
                    var plainName = FileNameCodec.Decrypt(field, nameBytes, old.Id, old.Key, bound);
                    var sealedName = FileNameCodec.Encrypt(field, plainName, replacement.Id, replacement.Key, bound);
                    changes.Add(new SpoColumnValue(file.Entity.Table.Columns[nameColumn].Name, sealedName));
                }
                return await rowScope.UpdateAsync(connection, transaction, table, new SpoKeyValue(file.Id), changes,
                    null, null, ct, operation: null);
            }, ct);
            if (changed == 1)
                state.Moved++;
            else
            {
                state.Contended++;
                state.NotMoved++;
            }
        }
        catch (SpoContentErasedException)
        {
            state.Erased++;
        }
        catch (Exception ex) when (ex is SpoFileStoreException or SpoCiphertextInvalidException or IOException or UnauthorizedAccessException)
        {
            state.NotMoved++;
        }
    }

    // Move and rotation can both stage bytes before the transaction. Only the current locator can be switched.
    private readonly record struct LockedFileContent(byte[]? Name);

    private async ValueTask<LockedFileContent?> LockCurrentFileContentAsync(EntityInfo info, Guid fileId, Guid contentId, string store, CancellationToken ct)
    {
        if (connection is not IRowLockConnection locks)
            throw new SpoCapabilityMissingException(SpoCapability.RowLocks, model.Provider.Name);
        var root = info.Levels is { } levels ? levels[0].Table : info.Table;
        await rowScope.LockLevelRowAsync(true, locks, root, new SpoKeyValue(fileId), SpoLockMode.Exclusive,
            new SpoLockWait(model.LockWait), ct);
        var rows = await UnfilteredRowsAsync(true, info,
            new SpoComparisonPredicate(info.Table.PrimaryKey[0], SpoComparisonOperator.Equal, fileId),
            [info.FindColumnByNumber(FileStoreNumber), info.FindColumnByNumber(FilesModule.ContentIdNumber),
                info.FindColumnByNumber(FilesModule.ProtectedNameNumber)], 1, ct);
        return rows.Count == 1
            && string.Equals(rows[0][0] as string, store, StringComparison.Ordinal)
            && (rows[0][1] as Guid? ?? fileId) == contentId
            ? new LockedFileContent(rows[0][2] as byte[])
            : null;
    }
}
