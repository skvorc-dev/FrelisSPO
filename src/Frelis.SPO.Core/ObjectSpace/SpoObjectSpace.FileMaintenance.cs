using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Files;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Files;
using Frelis.SPO.Core.Protection;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.ObjectSpace;

// The maintenance of file content (D-90, card P1.F5d.5b). It reads file rows around the query filters, because a row a filter hides still
// explains its content. File row maintenance shares those checks and removes rows only on an explicit purge request.
internal sealed partial class SpoObjectSpace : ISpoFiles
{
    /// <summary>No content younger than this is ever removed, whatever age a call asks for: a commit in flight has no visible row yet.</summary>
    internal static readonly TimeSpan MinimumGrace = TimeSpan.FromHours(1);

    private static readonly TimeSpan DefaultGrace = TimeSpan.FromHours(24);
    private const int FilePage = 200;

    ISpoFiles ISpoObjectSpace.Files
    {
        get
        {
            RefuseRemote("Files"); // the server maintains its own files
            return this;
        }
    }

    Task<SpoFileCleanupReport> ISpoFiles.CleanupOrphanFilesAsync(TimeSpan? olderThan, CancellationToken cancellationToken) =>
        CleanupCoreAsync(true, olderThan, cancellationToken).AsTask();

    SpoFileCleanupReport ISpoFiles.CleanupOrphanFiles(TimeSpan? olderThan) =>
        CleanupCoreAsync(false, olderThan, CancellationToken.None).GetAwaiter().GetResult();

    Task<SpoOrphanFileRows> ISpoFiles.FindOrphanFileRowsAsync(int maxKeys, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxKeys);
        return FindOrphanRowsAsync(maxKeys, cancellationToken).AsTask();
    }

    Task<SpoOrphanFileRows> ISpoFiles.PurgeOrphanFileRowsAsync(bool dryRun, TimeSpan? olderThan, int maxKeys, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxKeys);
        return PurgeOrphanRowsAsync(dryRun, olderThan, maxKeys, cancellationToken);
    }

    Task<SpoFileMoveReport> ISpoFiles.MoveFilesAsync(Enum from, Enum to, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        return MoveCoreAsync(from, to, cancellationToken).AsTask();
    }

    // The checks in front of every maintenance call.
    private FileStorage Maintenance(string member)
    {
        RefuseRemote(member);
        RefuseNested(member);
        ObjectDisposedException.ThrowIf(disposed, this);
        ThrowIfDiscarded();
        if (!IsSystem || block is not null)
            throw new SpoObjectSpaceException(SpoObjectSpaceException.FileMaintenanceRefused, CoreMessages.ObjectSpaceFileMaintenanceRefused(member));
        return model.FileStorage is { Stores: not null } storage ? storage : throw FileErrors.Store(SpoFileStoreException.NoStore, string.Empty);
    }

    private EntityInfo[] FileRoots() => [InfoFor(typeof(SpoFile)), InfoFor(typeof(SpoImage))];

    private static string ColumnName(EntityInfo info, int fieldNumber) => info.Table.Columns[info.FindColumnByNumber(fieldNumber)].Name;

    // Rows of a table around the query filters, inside the tenant of the context; the columns asked for, by their index.
    private async ValueTask<IReadOnlyList<IReadOnlyList<object?>>> UnfilteredRowsAsync(
        bool async, EntityInfo info, SpoPredicate? where, int[] columns, int? take, CancellationToken ct)
    {
        Checkpoint(ct);
        var order = take is null ? Array.Empty<SpoOrdering>() : [new SpoOrdering(info.Table.PrimaryKey[0], false)];
        var query = rowScope.Unfiltered(new SpoQuery(info.Table, where, order, null, take, [.. columns.Select(c => info.Table.Columns[c].Name)]));
        TraceAs(Diagnostics.SpoTraceOperation.Query, info);
        try
        {
            return async ? await connection.QueryAsync(query, ct).ConfigureAwait(false) : connection.Query(query);
        }
        catch (Exception failure) when (LockError(failure) is { } mapped)
        {
            throw mapped;
        }
    }

    // The pages of the rows of a table in key order; the first column asked for is the key.
    private async IAsyncEnumerable<IReadOnlyList<object?>> PagedRowsAsync(
        bool async, EntityInfo info, SpoPredicate? where, int[] columns, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        object? after = null;
        while (true)
        {
            SpoPredicate? page = after is null ? null : new SpoComparisonPredicate(info.Table.PrimaryKey[0], SpoComparisonOperator.GreaterThan, after);
            var both = where is null ? page : page is null ? where : new SpoAndPredicate(where, page);
            var rows = await UnfilteredRowsAsync(async, info, both, columns, FilePage, ct).ConfigureAwait(false);
            foreach (var row in rows)
                yield return row;
            if (rows.Count < FilePage)
                yield break;
            after = rows[^1][0];
        }
    }

    // A live content locator, in either file table, and when its row last changed. Soft-deleted rows keep their content until purge.
    private async ValueTask<(string Store, DateTime? Changed)?> FileRowAsync(bool async, Guid id, CancellationToken ct)
    {
        foreach (var info in FileRoots())
        {
            var key = info.KeyColumns[0];
            var changed = info.ModifiedColumn;
            int[] columns = changed >= 0 ? [key, info.FindColumnByNumber(FileStoreNumber), changed] : [key, info.FindColumnByNumber(FileStoreNumber)];
            var content = ColumnName(info, FilesModule.ContentIdNumber);
            var current = new SpoComparisonPredicate(content, SpoComparisonOperator.Equal, id);
            var initial = new SpoAndPredicate(new SpoNullCheckPredicate(content, true),
                new SpoComparisonPredicate(info.Table.PrimaryKey[0], SpoComparisonOperator.Equal, id));
            var rows = await UnfilteredRowsAsync(async, info, new SpoOrPredicate(current, initial), columns, 1, ct).ConfigureAwait(false);
            if (rows.Count > 0)
                return ((string)rows[0][1]!, changed >= 0 ? rows[0][2] as DateTime? : null); // Safe: the store column is required
        }
        return null;
    }

    private const int FileStoreNumber = 5;

    // Whether content with this row is an orphan where it lies. Kept when in doubt.
    private static bool IsOrphan((string Store, DateTime? Changed)? row, FileStoreEntry lies, FileStoreRegistry stores, DateTime cutoff)
    {
        if (row is not { } found)
            return true;
        if (stores.TryNamed(found.Store) is not { } named)
            return false; // perhaps this very store under a name that was not given
        if (ReferenceEquals(named.External, lies.External))
            return false; // two database entries too: both have no store object
        return found.Changed is { } changed && changed.ToUniversalTime() < cutoff; // moved away long enough ago
    }

    private async ValueTask<SpoFileCleanupReport> CleanupCoreAsync(bool async, TimeSpan? olderThan, CancellationToken cancellationToken)
    {
        var storage = Maintenance("CleanupOrphanFiles");
        var stores = storage.Stores!; // Safe: checked
        var age = olderThan ?? DefaultGrace;
        var cutoff = model.UtcNow() - (age < MinimumGrace ? MinimumGrace : age);
        var errors = new List<string>();
        var nested = Enter(CallKind.Commit, "CleanupOrphanFiles");
        try
        {
            var ct = await BeginCommitCallAsync(nested, cancellationToken, async, "CleanupOrphanFilesAsync").ConfigureAwait(false);
            await EnsureOpenAsync(async, ct);
            // In tenant mode content outside the database is explained by the rows of every tenant, or not at all.
            // The same holds for company-owned file tables: content of a company the context does not see has no row in this view.
            var storesSkipped = (model.TenantMode && !rowScope.AllTenants)
                || (model.CompanyMode && !rowScope.AllCompanies && FileRoots().Any(info => info.Table.CompanyColumn is not null));
            var databaseSkipped = model.TenantMode && rowScope.AllTenants;
            var outside = 0;
            if (!storesSkipped)
                foreach (var entry in stores.External)
                    outside += await CleanStoreAsync(async, entry, stores, cutoff, errors, ct);
            var inside = 0;
            if (!databaseSkipped && model.FileContents.Count > 0)
                foreach (var info in FileRoots())
                    inside += await CleanPiecesAsync(async, info, stores, cutoff, errors, ct);
            // Card P1.F5d.10: uploads nobody claimed, expired for longer than the grace period.
            var uploads = 0;
            if (!databaseSkipped && model.FileUploads is not null)
            {
                var transaction = async ? await connection.BeginTransactionAsync(new SpoTransactionStart(model.LockWait), ct) : connection.BeginTransaction(new SpoTransactionStart(model.LockWait));
                try
                {
                    uploads = await RemoveExpiredUploadsAsync(async, transaction, null, cutoff, ct);
                    if (async)
                        await transaction.CommitAsync(ct);
                    else
                        transaction.Commit();
                }
                finally
                {
                    if (async)
                        await transaction.DisposeAsync();
                    else
                        transaction.Dispose();
                }
            }
            return new SpoFileCleanupReport(outside, inside, CleanStaging(storage, cutoff, errors), storesSkipped, databaseSkipped, errors) { ExpiredUploadsRemoved = uploads };
        }
        finally
        {
            Leave(nested);
        }
    }

    private async ValueTask<int> CleanStoreAsync(bool async, FileStoreEntry entry, FileStoreRegistry stores, DateTime cutoff, List<string> errors, CancellationToken ct)
    {
        var sync = async ? null : VerifyingStream.Synchronous(entry);
        var removed = 0;
        try
        {
            var old = new List<Guid>();
            var listing = entry.Store.ListAsync(new DateTimeOffset(cutoff, TimeSpan.Zero), ct);
            if (async)
                await foreach (var id in listing.WithCancellation(ct).ConfigureAwait(false))
                    old.Add(id);
            else
                // A synchronous call has only the store's listing, which is asynchronous by contract.
                old.AddRange(Task.Run(async () => await listing.ToListAsync(ct).ConfigureAwait(false), ct).GetAwaiter().GetResult());
            foreach (var id in old)
            {
                if (!IsOrphan(await FileRowAsync(async, id, ct), entry, stores, cutoff))
                    continue;
                try
                {
                    if (sync is null)
                        await entry.Store.DeleteAsync(id, ct).ConfigureAwait(false);
                    else
                        sync.Delete(id);
                    removed++;
                }
                catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
                {
                    errors.Add(entry.Name + " " + id.ToString("D") + ": " + ex.GetType().Name);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SpoFileStoreException)
        {
            errors.Add(entry.Name + ": " + ex.GetType().Name);
        }
        return removed;
    }

    // The pieces of files without a row, or of files that were moved out of the database long enough ago. A piece's own id says when it was made.
    private async ValueTask<int> CleanPiecesAsync(bool async, EntityInfo file, FileStoreRegistry stores, DateTime cutoff, List<string> errors, CancellationToken ct)
    {
        var info = ContentOf(file);
        var young = new HashSet<Guid>();
        var old = new HashSet<Guid>();
        await foreach (var row in PagedRowsAsync(async, info, null, [info.KeyColumns[0], info.FindColumnByNumber(FilesModule.ContentFileNumber)], ct))
            (MadeAt((Guid)row[0]!) < cutoff ? old : young).Add((Guid)row[1]!); // Safe: both columns are required
        old.ExceptWith(young); // a file with a young piece may be in the middle of being written
        var database = stores.Database;
        var removed = 0;
        foreach (var id in old)
        {
            if (database is not null && !IsOrphan(await FileRowAsync(async, id, ct), database, stores, cutoff))
                continue;
            var transaction = async ? await connection.BeginTransactionAsync(new SpoTransactionStart(model.LockWait), ct) : connection.BeginTransaction(new SpoTransactionStart(model.LockWait));
            try
            {
                await DeletePiecesAsync(async, transaction, info, id, ct);
                if (async)
                    await transaction.CommitAsync(ct);
                else
                    transaction.Commit();
                removed++;
            }
            catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
            {
                errors.Add("database " + id.ToString("D") + ": " + ex.GetType().Name);
            }
            finally
            {
                if (async)
                    await transaction.DisposeAsync();
                else
                    transaction.Dispose();
            }
        }
        return removed;
    }

    // The moment a UUIDv7 carries: its first 48 bits, in milliseconds.
    private static DateTime MadeAt(Guid id)
    {
        Span<byte> bytes = stackalloc byte[16];
        id.TryWriteBytes(bytes, bigEndian: true, out _);
        long milliseconds = 0;
        for (var i = 0; i < 6; i++)
            milliseconds = (milliseconds << 8) | bytes[i];
        return DateTimeOffset.FromUnixTimeMilliseconds(milliseconds).UtcDateTime;
    }

    // Only a staging folder of the model's own: the shared temp folder is not swept.
    private int CleanStaging(FileStorage storage, DateTime cutoff, List<string> errors)
    {
        if (storage.StagingFolder is null)
            return 0;
        var options = storage.Staging(model.FileTablePrefix);
        var folder = Path.Combine(options.Root, options.ModelPrefix);
        var removed = 0;
        if (Directory.Exists(folder))
            foreach (var path in Directory.EnumerateFiles(folder, "*" + FileStaging.Suffix))
                try
                {
                    if (File.GetLastWriteTimeUtc(path) < cutoff)
                    {
                        File.Delete(path);
                        removed++;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    errors.Add("staging: " + ex.GetType().Name);
                }
        return removed;
    }

    private readonly record struct OrphanFileRow(EntityInfo Root, Guid Id);

    private async ValueTask<SpoOrphanFileRows> FindOrphanRowsAsync(int maxKeys, CancellationToken cancellationToken)
    {
        Maintenance("FindOrphanFileRows");
        var (count, rows) = await ScanOrphanRowsAsync(null, maxKeys, cancellationToken);
        return new SpoOrphanFileRows(count, rows.Select(row => row.Id).ToArray());
    }

    private async Task<SpoOrphanFileRows> PurgeOrphanRowsAsync(bool dryRun, TimeSpan? olderThan, int maxKeys, CancellationToken ct)
    {
        Maintenance("PurgeOrphanFileRowsAsync");
        if (!dryRun)
        {
            RefuseAllTenants();
            if (IsModified)
                throw new SpoObjectSpaceException(SpoObjectSpaceException.FileMaintenanceRefused, CoreMessages.OrphanFilePurgeNeedsCleanSpace);
            if (model.AuditTable is null)
                throw new SpoObjectSpaceException(SpoObjectSpaceException.FileMaintenanceRefused, CoreMessages.OrphanFilePurgeNeedsAudit);
        }
        var age = olderThan ?? DefaultGrace;
        var cutoff = model.UtcNow() - (age < MinimumGrace ? MinimumGrace : age);
        var (count, rows) = await ScanOrphanRowsAsync(cutoff, maxKeys, ct);
        if (dryRun)
            return new SpoOrphanFileRows(count, rows.Select(row => row.Id).ToArray());
        if (rows.Count == 0)
            return new SpoOrphanFileRows(0, []);

        try
        {
            var options = new SpoTransactionOptions { Isolation = SpoIsolationLevel.Serializable };
            return await ExecuteInTransactionAsync(_ => PurgeOrphanBatchAsync(rows, cutoff, ct), options, ct);
        }
#pragma warning disable CA1031 // a failed attempt must not leave a pending purge on the caller's initially clean ObjectSpace
        catch (Exception failure) when (failure is not SpoAfterCommitException && !disposed && !discarded && IsModifiedCore())
        {
            try
            {
                Rollback();
            }
            catch
            {
                // The original failure is the reason the purge did not complete.
            }
            throw;
        }
#pragma warning restore CA1031
    }

    private async Task<SpoOrphanFileRows> PurgeOrphanBatchAsync(List<OrphanFileRow> rows, DateTime cutoff, CancellationToken ct)
    {
        var selected = new List<(OrphanFileRow Row, SpoFileBase File)>();
        foreach (var row in rows)
        {
            if (!await IsStillOrphanedAsync(row, cutoff, ct) || await LoadOrphanFileAsync(row, ct) is not { } file)
                continue;
            if (model.ResolveAuditLevel(TrackedOf(file).Info.Metadata) < SpoAuditLevel.Changes)
                throw new SpoObjectSpaceException(SpoObjectSpaceException.FileMaintenanceRefused, CoreMessages.OrphanFilePurgeNeedsAudit);
            selected.Add((row, file));
        }
        if (selected.Count == 0)
            return new SpoOrphanFileRows(0, []);

        foreach (var (row, file) in selected)
        {
            if (!file.SystemIsDeleted)
                Delete(file);
            if (row.Root.HasSoftDelete)
                Purge(file);
        }
        var commit = await CommitChangesAsync(ct);
        var removed = new HashSet<SPOLiteObject>(commit.Purged, ReferenceEqualityComparer.Instance);
        removed.UnionWith(commit.Deleted);
        var ids = selected.Where(item => removed.Contains(item.File)).Select(item => item.Row.Id).ToArray();
        return new SpoOrphanFileRows(ids.Length, ids);
    }

    private async Task<SpoFileBase?> LoadOrphanFileAsync(OrphanFileRow row, CancellationToken ct) =>
        row.Root.Metadata.Id == SpoImage.SpoMetadata.Id
            ? await LoadFileAsync<SpoImage>(row, ct)
            : await LoadFileAsync<SpoFile>(row, ct);

    private Task<T?> LoadFileAsync<T>(OrphanFileRow row, CancellationToken ct) where T : SpoFileBase
    {
        var query = Query<T>();
        if (row.Root.HasSoftDelete)
            query = query.IncludeDeleted();
        return query.FirstOrDefaultAsync(file => file.Id == row.Id, ct);
    }

    private async ValueTask<bool> IsStillOrphanedAsync(OrphanFileRow row, DateTime cutoff, CancellationToken cancellationToken)
    {
        var nested = Enter(CallKind.Read, "PurgeOrphanFileRowsAsync");
        try
        {
            var ct = await BeginReadCallAsync(nested, cancellationToken, true, "PurgeOrphanFileRowsAsync").ConfigureAwait(false);
            var id = new SpoComparisonPredicate(row.Root.Table.PrimaryKey[0], SpoComparisonOperator.Equal, row.Id);
            var where = new SpoAndPredicate(id, OlderFileRows(row.Root, cutoff));
            var matches = await UnfilteredRowsAsync(true, row.Root, where, OrphanColumns(row.Root), 1, ct);
            return matches.Count != 0 && !await IsPointedAtAsync(row.Root, row.Id, (Guid)matches[0][1]!, OwnerField(matches[0]), ct);
        }
        finally
        {
            Leave(nested);
        }
    }

    private async ValueTask<(long Count, List<OrphanFileRow> Rows)> ScanOrphanRowsAsync(DateTime? cutoff, int maxKeys, CancellationToken cancellationToken)
    {
        var nested = Enter(CallKind.Read, "FindOrphanFileRows");
        try
        {
            var ct = await BeginReadCallAsync(nested, cancellationToken, true, "FindOrphanFileRowsAsync").ConfigureAwait(false);
            await EnsureOpenAsync(true, ct);
            long count = 0;
            var rows = new List<OrphanFileRow>();
            foreach (var info in FileRoots())
            {
                // A missing change timestamp cannot establish that the row is outside the grace period.
                if (cutoff is not null && info.ModifiedColumn < 0)
                    continue;
                var where = cutoff is { } time ? OlderFileRows(info, time) : null;
                await foreach (var row in PagedRowsAsync(true, info, where, OrphanColumns(info), ct))
                {
                    var id = (Guid)row[0]!; // Safe: the file key is Guid.
                    if (await IsPointedAtAsync(info, id, (Guid)row[1]!, OwnerField(row), ct))
                        continue;
                    count++;
                    if (rows.Count < maxKeys)
                        rows.Add(new OrphanFileRow(info, id));
                }
            }
            return (count, rows);
        }
        finally
        {
            Leave(nested);
        }
    }

    private static int[] OrphanColumns(EntityInfo info) =>
        [info.KeyColumns[0], info.FindColumnByNumber(FilesModule.OwnerTypeNumber), info.FindColumnByNumber(FilesModule.OwnerFieldNumber)];

    private static int OwnerField(IReadOnlyList<object?> row) => Convert.ToInt32(row[2], System.Globalization.CultureInfo.InvariantCulture);

    private static SpoComparisonPredicate OlderFileRows(EntityInfo info, DateTime cutoff) =>
        new(info.Table.Columns[info.ModifiedColumn].Name, SpoComparisonOperator.LessThan, cutoff);

    // Whether the property the row's owner columns name still points at the file. A row whose owner class the model does not know counts
    // as owned: it is not for this model to say.
    private async ValueTask<bool> IsPointedAtAsync(EntityInfo file, Guid id, Guid ownerType, int ownerField, CancellationToken ct)
    {
        if (model.FindEntity(ownerType) is not { } root)
            return true;
        // An attachment owns itself through its reference back to its object.
        if (RootIdOf(root) == RootIdOf(file))
        {
            foreach (var info in model.ClassesOf(root))
                if (info.FindColumnByNumber(ownerField) is var back and >= 0)
                    return (await UnfilteredRowsAsync(true, root, new SpoAndPredicate(
                        new SpoComparisonPredicate(root.Table.PrimaryKey[0], SpoComparisonOperator.Equal, id),
                        new SpoNullCheckPredicate(info.Table.Columns[back].Name, false)), [root.KeyColumns[0]], null, ct)).Count > 0;
            return true;
        }
        foreach (var info in model.ClassesOf(root))
            if (info.Metadata.Associations.Any(a => FileOwnership.IsFileReference(a) && a.ForeignKeyFieldNumbers[0] == ownerField)
                && info.FindColumnByNumber(ownerField) is var column and >= 0)
                return (await UnfilteredRowsAsync(true, info, new SpoComparisonPredicate(info.Table.Columns[column].Name, SpoComparisonOperator.Equal, id),
                    [info.KeyColumns[0]], null, ct)).Count > 0;
        return true;
    }

    private async ValueTask<SpoFileMoveReport> MoveCoreAsync(Enum from, Enum to, CancellationToken cancellationToken)
    {
        var storage = Maintenance("MoveFiles");
        var stores = storage.Stores!; // Safe: checked
        var (source, target) = (stores.Of(from), stores.Of(to));
        if (source.Name == target.Name)
            throw new ArgumentException(null, nameof(to));
        var moved = 0;
        var errors = new List<string>();
        var nested = Enter(CallKind.Commit, "MoveFiles");
        try
        {
            var ct = await BeginCommitCallAsync(nested, cancellationToken, true, "MoveFilesAsync").ConfigureAwait(false);
            await EnsureOpenAsync(true, ct);
            RefuseAllTenants();
            foreach (var info in FileRoots())
            {
                var named = new SpoComparisonPredicate(ColumnName(info, FileStoreNumber), SpoComparisonOperator.Equal, source.Name);
                int[] columns = [info.KeyColumns[0], info.FindColumnByNumber(FileSizeNumber), info.FindColumnByNumber(FileHashNumber), info.FindColumnByNumber(FileMimeNumber),
                    info.FindColumnByNumber(FilesModule.OwnerTypeNumber), info.FindColumnByNumber(FilesModule.OwnerFieldNumber),
                    info.FindColumnByNumber(FilesModule.ContentIdNumber)];
                await foreach (var row in PagedRowsAsync(true, info, named, columns, ct))
                {
                    var (id, size, sha256, mime) = ((Guid)row[0]!, Convert.ToInt64(row[1], System.Globalization.CultureInfo.InvariantCulture), (byte[])row[2]!, (string)row[3]!);
                    // Card P1.F5d.11: encrypted content is moved as it is stored.
                    var encrypted = row[4] is Guid ownerType && ProtectedFileOf(ownerType, Convert.ToInt32(row[5], System.Globalization.CultureInfo.InvariantCulture)) is not null;
                    try
                    {
                        await MoveOneAsync(storage, info, id, (Guid?)row[6] ?? id, size, sha256, mime, encrypted, source, target, ct);
                        moved++;
                    }
                    catch (Exception ex) when (ex is SpoFileStoreException or SpoFileRejectedException or SpoCiphertextInvalidException or IOException or UnauthorizedAccessException)
                    {
                        errors.Add(id.ToString("D") + ": " + (ex is SpoFileStoreException store ? store.Code : ex is SpoFileRejectedException refused ? refused.Code
                            : ex is SpoCiphertextInvalidException ? SpoCiphertextInvalidException.ErrorCode : ex.GetType().Name));
                    }
                }
            }
            return new SpoFileMoveReport(moved, errors);
        }
        finally
        {
            Leave(nested);
        }
    }

    private const int FileMimeNumber = 2;
    private const int FileSizeNumber = 3;
    private const int FileHashNumber = 4;

    // One file: its content copied and checked first, then its row, in one transaction. Nothing of the old store is touched.
    private async ValueTask MoveOneAsync(FileStorage storage, EntityInfo info, Guid id, Guid contentId, long size, byte[] sha256, string mime, bool encrypted,
        FileStoreEntry source, FileStoreEntry target, CancellationToken ct)
    {
        // Card P1.F5d.11: encrypted content is moved byte for byte: the stores check the encrypted bytes, the plain content is checked by decrypting it.
        var storedLength = encrypted ? ContentFormat.StoredLength(size) : size;
        var content = source.IsDatabase
            ? new DatabaseContentStream((async, seq, token) => PullPieceAsync(async, info, contentId, seq, token), storedLength,
                () => FileErrors.Store(SpoFileStoreException.ContentMismatch, source.Name))
            : await VerifyingStream.OpenAsync(true, source, contentId, ct).ConfigureAwait(false);
        StagedContent staged;
        // Not the store's limits: those are checked below on what the row says about the plain content.
        var reading = encrypted ? FileLimits.Default with { MaxSize = null } : FileLimits.Default;
        await using (content.ConfigureAwait(false))
            staged = await FileStaging.StageAsync(content, new FileDescription(string.Empty), reading, storage.Staging(model.FileTablePrefix), ct).ConfigureAwait(false);
        using (staged)
        {
            if (encrypted)
            {
                if (staged.Size != storedLength)
                    throw FileErrors.Store(SpoFileStoreException.ContentMismatch, source.Name);
                await CheckMovedPlainAsync(info, id, staged, size, sha256, source.Name, ct);
                CheckPlainLimits(target.Limits, size, mime);
            }
            else
            {
                if (staged.Size != size || !staged.Sha256.AsSpan().SequenceEqual(sha256))
                    throw FileErrors.Store(SpoFileStoreException.ContentMismatch, source.Name);
                // The limits of the new store hold; the file keeps the type its row has.
                CheckStagedLimits(target.Limits, staged);
            }
            if (!target.IsDatabase && !await HoldsAlreadyAsync(target, contentId, staged.Size, staged.Sha256, ct))
                await VerifyingStream.WriteCheckedAsync(true, target, contentId, staged, ct).ConfigureAwait(false);
            await using var transaction = await connection.BeginTransactionAsync(new SpoTransactionStart(model.LockWait), ct);
            if (await LockCurrentFileContentAsync(info, id, contentId, source.Name, ct) is null)
                throw FileErrors.Store(SpoFileStoreException.ContentMismatch, source.Name);
            if (target.IsDatabase)
            {
                var pieces = ContentOf(info);
                // Card P1.F5d.12: the pieces carry the company of the file's row, which the caller sees or the file would not have been listed.
                Guid? company = null;
                if (pieces.Table.CompanyColumn is not null)
                    company = await ReadCompanyAsync(true, info, new SpoKeyValue(id), null, ct)
                        ?? throw new SpoObjectSpaceException(SpoObjectSpaceException.RowMissing, CoreMessages.ObjectSpaceRowMissing(info.Metadata.ClrName), new SpoKeyValue(id));
                await DeletePiecesAsync(true, transaction, pieces, contentId, ct); // what an earlier life of the file left
                await InsertPiecesAsync(true, transaction, pieces, contentId, staged, company, ct);
            }
            await NameStoreAsync(transaction, info, id, target.Name, ct);
            await transaction.CommitAsync(ct);
        }
    }

    // Card P1.F5d.11: the encrypted content decrypts, chunk by chunk, to the row's length and hash. Content whose key is destroyed is erased: it is moved
    // as it is, since nothing can read it to check, and nothing is lost by moving it.
    private async ValueTask CheckMovedPlainAsync(EntityInfo info, Guid id, StagedContent staged, long size, byte[] sha256, string store, CancellationToken ct)
    {
        var company = info.Table.CompanyColumn is null ? Guid.Empty
            : await ReadCompanyAsync(true, info, new SpoKeyValue(id), null, ct)
              ?? throw new SpoObjectSpaceException(SpoObjectSpaceException.RowMissing, CoreMessages.ObjectSpaceRowMissing(info.Metadata.ClrName), new SpoKeyValue(id));
        Stream plain;
        try
        {
            plain = await DecryptAsync(true, staged.View(), info.Metadata.ClrName, company, id, inCall: true, ct);
        }
        catch (SpoContentErasedException)
        {
            return;
        }
        await ReadCheckedAsync(true, plain, size, sha256, store, ct);
    }

    private static void CheckPlainLimits(FileLimits limits, long size, string mime)
    {
        if (limits.MaxSize is { } most && size > most)
            throw FileErrors.Rejected(SpoFileRejection.TooLarge, most.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (!limits.Allows(mime))
            throw FileErrors.Rejected(SpoFileRejection.TypeNotAllowed, mime);
    }

    private static async ValueTask<bool> HoldsAlreadyAsync(FileStoreEntry entry, Guid id, long size, byte[] sha256, CancellationToken ct)
    {
        try
        {
            return await VerifyingStream.HoldsAsync(true, entry, id, size, sha256, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
        {
            return false;
        }
    }

    private async ValueTask<byte[]?> PullPieceAsync(bool async, EntityInfo file, Guid id, int seq, CancellationToken ct)
    {
        var info = ContentOf(file);
        var rows = await PieceRowsAsync(async, info, id, seq, info.FindColumnByNumber(FilesModule.ContentDataNumber), ct);
        return rows.Count == 0 ? null : rows[0][0] as byte[];
    }

    // The system write of a move: the store's name and the time of the change, and no version step, so an edit of the file does not conflict.
    private async ValueTask NameStoreAsync(ISpoTransaction transaction, EntityInfo info, Guid id, string store, CancellationToken ct)
    {
        var (table, name) = info.StoredColumn(info.FindColumnByNumber(FileStoreNumber));
        var changes = new List<SpoColumnValue> { new(name, store) };
        var key = new SpoKeyValue(id);
        TraceAs(Diagnostics.SpoTraceOperation.Update, info);
        if (info.ModifiedColumn >= 0)
        {
            var (modifiedTable, modified) = info.StoredColumn(info.ModifiedColumn);
            if (ReferenceEquals(modifiedTable, table))
                changes.Add(new(modified, model.UtcNow()));
        }
        if (await rowScope.UpdateAsync(connection, transaction, table, key, changes, null, null, ct, operation: null) == 0)
            throw FileErrors.Store(SpoFileStoreException.ContentMismatch, store); // the row went while its content was copied
    }
}
