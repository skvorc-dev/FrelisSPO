using System.Security.Cryptography;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Files;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Files;

namespace Frelis.SPO.Core.ObjectSpace;

// Content kept in the database (D-90, card P1.F5d.4): rows of pieces beside the file's table, written and removed in the transaction of
// the file's row. One piece is in memory at a time.
internal sealed partial class SpoObjectSpace
{
    /// <summary>The length of every piece but the last.</summary>
    internal const int ContentPieceLength = 1 << 20;

    private EntityInfo ContentOf(EntityInfo file) => model.FileContents[RootIdOf(file)];

    private async ValueTask WriteDatabaseContentAsync(bool async, ISpoTransaction transaction, CancellationToken ct)
    {
        if (DatabaseContentWrites is null)
            return;
        foreach (var (file, staged) in DatabaseContentWrites)
        {
            if (serverApply is not null)
                serverApply.StagedOut = true; // the content write starts here; a cancellation before it has cost the server no write
            var pieces = ContentOf(file.Info);
            // Card P1.F5d.12: the pieces of a file are rows of the file's company.
            var company = pieces.Table.CompanyColumn is null ? null : await CompanyOfAsync(async, file.Info, file.Entity, 0, ct);
            await InsertPiecesAsync(async, transaction, pieces, file.Key.ValueAt(0), staged, company, ct);
        }
    }

    private async ValueTask InsertPiecesAsync(bool async, ISpoTransaction transaction, EntityInfo info, object fileId, StagedContent staged, Guid? company, CancellationToken ct)
    {
        var (fileColumn, seqColumn, dataColumn) = (info.FindColumnByNumber(FilesModule.ContentFileNumber),
            info.FindColumnByNumber(FilesModule.ContentSeqNumber), info.FindColumnByNumber(FilesModule.ContentDataNumber));
        var source = staged.Read();
        byte[]? piece = null;
        var left = staged.Size;
        for (var seq = 0; left > 0; seq++)
        {
            Checkpoint(ct); // a statement boundary (D-81)
            var length = (int)Math.Min(left, ContentPieceLength);
            if (piece?.Length != length)
                piece = new byte[length];
            if (async)
                await source.ReadExactlyAsync(piece, ct);
            else
                source.ReadExactly(piece);
            var values = new object?[info.Table.Columns.Count];
            values[info.KeyColumns[0]] = SpoGuid.NewVersion7(model.TimeProvider);
            (values[fileColumn], values[seqColumn], values[dataColumn]) = (fileId, seq, piece);
            TraceAs(Diagnostics.SpoTraceOperation.Insert, info);
            if (async)
                await rowScope.InsertAsync(connection, transaction, info.Table, values, company, ct);
            else
                rowScope.Insert(connection, transaction, info.Table, values, company);
            left -= length;
        }
    }

    // The rows of one piece of a file, or of all of them, with the columns asked for.
    private async ValueTask<IReadOnlyList<IReadOnlyList<object?>>> PieceRowsAsync(bool async, EntityInfo info, object fileId, int? seq, int column, CancellationToken ct,
        bool allCompanies = false)
    {
        var columns = info.Table.Columns;
        SpoPredicate where = new SpoComparisonPredicate(columns[info.FindColumnByNumber(FilesModule.ContentFileNumber)].Name, SpoComparisonOperator.Equal, fileId);
        if (seq is { } at)
            where = new SpoAndPredicate(where, new SpoComparisonPredicate(columns[info.FindColumnByNumber(FilesModule.ContentSeqNumber)].Name, SpoComparisonOperator.Equal, at));
        var query = allCompanies
            ? new SpoQuery(RowScope.StoredOf(info.Table), TenantAllCompaniesWhere(RowScope.StoredOf(info.Table), where), [], null, null, [columns[column].Name])
            : rowScope.Query(new SpoQuery(info.Table, where, [], null, null, [columns[column].Name]));
        TraceAs(Diagnostics.SpoTraceOperation.Query, info);
        if (seq is null)
            return async ? await connection.QueryAsync(query, ct).ConfigureAwait(false) : connection.Query(query);

        // A specified place has one row. Use the provider's streaming reader, which uses SequentialAccess on SQL Server.
        if (!async)
            return connection.Stream(query).FirstOrDefault() is { } first ? [first] : [];
        await foreach (var piece in connection.StreamAsync(query, ct).ConfigureAwait(false))
            return [piece];
        return [];
    }

    // A file row that goes for good takes its pieces along, in the same transaction.
    private ValueTask DeleteDatabaseContentAsync(bool async, ISpoTransaction transaction, Tracked file, CancellationToken ct) =>
        DeletePiecesAsync(async, transaction, ContentOf(file.Info), CurrentContentId((SpoFileBase)file.Entity), ct);

    private async ValueTask DeletePiecesAsync(bool async, ISpoTransaction transaction, EntityInfo info, object fileId, CancellationToken ct)
    {
        foreach (var row in await PieceRowsAsync(async, info, fileId, null, info.KeyColumns[0], ct))
        {
            Checkpoint(ct); // a statement boundary (D-81)
            var key = new SpoKeyValue(row[0]!); // Safe: the one column asked for is the key
            TraceAs(Diagnostics.SpoTraceOperation.Delete, info);
            if (async)
                await rowScope.DeleteAsync(connection, transaction, info.Table, key, null, null, ct);
            else
                rowScope.Delete(connection, transaction, info.Table, key);
        }
    }

    // The piece at one place of a stored file, or null when there is none: one call of its own, so a stream holds nothing open between reads.
    internal async ValueTask<byte[]?> ReadPieceAsync(bool async, Type fileClass, Guid fileId, int seq, CancellationToken ct)
    {
        var nested = Enter(CallKind.Read, "OpenRead");
        try
        {
            ct = await BeginReadCallAsync(nested, ct, async, "OpenReadAsync").ConfigureAwait(false);
            await EnsureOpenAsync(async, ct);
            var info = ContentOf(InfoFor(fileClass));
            var rows = await PieceRowsAsync(async, info, fileId, seq, info.FindColumnByNumber(FilesModule.ContentDataNumber), ct);
            return rows.Count == 0 ? null : rows[0][0] as byte[];
        }
        catch (Exception failure) when (LockError(failure) is { } typed)
        {
            throw typed;
        }
        finally
        {
            Leave(nested);
        }
    }

    // The check of a stored file: its pieces are at the places 0 to n-1 and nowhere else, and together have the row's length and hash.
    private async ValueTask VerifyDatabaseContentAsync(bool async, SpoFileBase file, string store, CancellationToken ct)
    {
        var (type, id, size, sha256) = (file.GetType(), file.StoredContentId, file.Size, file.Sha256);
        var places = await PiecePlacesAsync(async, type, id, ct);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long read = 0;
        for (var seq = 0; seq < places.Count; seq++)
        {
            if (places[seq] != seq || await ReadPieceAsync(async, type, id, seq, ct) is not { Length: > 0 } piece)
                throw FileErrors.Store(SpoFileStoreException.ContentMismatch, store);
            hash.AppendData(piece);
            read += piece.Length;
        }
        if (read != size || !hash.GetHashAndReset().AsSpan().SequenceEqual(sha256))
            throw FileErrors.Store(SpoFileStoreException.ContentMismatch, store);
    }

    // Card P1.F5d.11: the pieces of encrypted content are at the places 0 to n-1 and nowhere else, n given by the encrypted length; their bytes are
    // checked by decrypting them.
    private async ValueTask VerifyPiecePlacesAsync(bool async, SpoFileBase file, string store, Guid contentId, long storedLength, CancellationToken ct)
    {
        var places = await PiecePlacesAsync(async, file.GetType(), contentId, ct);
        var count = (storedLength + ContentPieceLength - 1) / ContentPieceLength;
        if (places.Count != count)
            throw FileErrors.Store(SpoFileStoreException.ContentMismatch, store);
        for (var seq = 0; seq < places.Count; seq++)
            if (places[seq] != seq)
                throw FileErrors.Store(SpoFileStoreException.ContentMismatch, store);
    }

    private async ValueTask<List<int>> PiecePlacesAsync(bool async, Type fileClass, Guid fileId, CancellationToken ct)
    {
        var nested = Enter(CallKind.Read, "Verify");
        try
        {
            ct = await BeginReadCallAsync(nested, ct, async, "VerifyAsync").ConfigureAwait(false);
            await EnsureOpenAsync(async, ct);
            var info = ContentOf(InfoFor(fileClass));
            var column = info.FindColumnByNumber(FilesModule.ContentSeqNumber);
            var places = (await PieceRowsAsync(async, info, fileId, null, column, ct)).Select(static row => Convert.ToInt32(row[0], System.Globalization.CultureInfo.InvariantCulture)).ToList();
            places.Sort();
            return places;
        }
        catch (Exception failure) when (LockError(failure) is { } typed)
        {
            throw typed;
        }
        finally
        {
            Leave(nested);
        }
    }
}
