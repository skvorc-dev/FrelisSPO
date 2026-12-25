using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Files;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Files;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.ObjectSpace;

// File content (D-90, card P1.F5d.3). A new file holds its content staged; a commit writes it to the file's store before the database
// transaction opens, removes it again when the commit fails, and the row keeps the store's name.
internal sealed partial class SpoObjectSpace : ISpoFileSpace
{
    async ValueTask<SpoFileBase> ISpoFileSpace.CreateFileAsync(bool async, Type type, Stream content, string fileName, string? mimeType,
        CancellationToken cancellationToken)
    {
        if (remote is not null)
            return await UploadFileAsync(async, type, content, fileName, mimeType, cancellationToken).ConfigureAwait(false);
        var storage = FileIntake("FromStream", type);
        if (!async && storage.Scanner is not (null or ISpoSyncFileScanner))
            throw FileErrors.Store(SpoFileStoreException.NoSynchronousForm, "scanner");
        var staged = await TakeInAsync(async, storage, type, content, new FileDescription(fileName, mimeType, typeof(SpoImage).IsAssignableFrom(type)),
            cancellationToken).ConfigureAwait(false);
        return NewStagedFile(type, staged, fileName, staged.MimeType);
    }

    // One call of the ObjectSpace, so Cancel and the call timeout end a slow stream and a scanner that hangs. Staged and checked, then scanned.
    private async ValueTask<StagedContent> TakeInAsync(bool async, FileStorage storage, Type type, Stream content, FileDescription description,
        CancellationToken cancellationToken, long? most = null)
    {
        var nested = Enter(CallKind.Read, "FromStream");
        try
        {
            var ct = await BeginReadCallAsync(nested, cancellationToken, async, "FromStreamAsync").ConfigureAwait(false);
            var limits = storage.Limits.And(FileDeclarations.LimitsOf(InfoFor(type).Metadata));
            if (most is { } bound)
                limits = limits with { MaxSize = Math.Min(limits.MaxSize ?? long.MaxValue, bound) };
            var staged = async
                ? await FileStaging.StageAsync(content, description, limits, storage.Staging(model.FileTablePrefix), ct).ConfigureAwait(false)
                : FileStaging.Stage(content, description, limits, storage.Staging(model.FileTablePrefix));
            var kept = false;
            try
            {
                if (storage.Scanner is { } scanner)
                    await ScanAsync(async, scanner, staged, new SpoFileScanContext(description.FileName, staged.MimeType, staged.Size, type), ct).ConfigureAwait(false);
                kept = true;
                return staged;
            }
            finally
            {
                if (!kept)
                    staged.Dispose();
            }
        }
        finally
        {
            Leave(nested);
        }
    }

    private static async ValueTask ScanAsync(bool async, ISpoFileScanner scanner, StagedContent staged, SpoFileScanContext context, CancellationToken ct)
    {
        SpoFileScanResult? result;
        try
        {
            using var view = staged.View();
            // A synchronous call was refused above when the scanner has no synchronous form.
            result = async
                ? await scanner.ScanAsync(view, context, ct).WaitAsync(ct).ConfigureAwait(false)
                : ((ISpoSyncFileScanner)scanner).Scan(view, context);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Not as an inner exception: a scanner's message may quote what it read.
            throw FileErrors.Scanned(SpoFileRejection.ScannerFailed, null);
        }
        if (result is null)
            throw FileErrors.Scanned(SpoFileRejection.ScannerFailed, null);
        if (result.Reason is { } reason)
            throw FileErrors.Scanned(SpoFileRejection.RefusedByScanner, reason);
    }

    // The checks in front of taking content in, so nothing of the stream is read for a call that cannot end well.
    private FileStorage FileIntake(string member, Type type)
    {
        RefuseRemote(member);
        RefuseNested(member);
        ObjectDisposedException.ThrowIf(disposed, this);
        ThrowIfDiscarded();
        InfoFor(type);
        return model.FileStorage is { Stores: not null } storage ? storage : throw FileErrors.Store(SpoFileStoreException.NoStore, string.Empty);
    }

    private SpoFileBase NewStagedFile(Type type, StagedContent staged, string fileName, string mimeType, Action<Tracked>? onCreated = null)
    {
        var kept = false;
        try
        {
            var file = (SpoFileBase)CreateCore(type, key: null, onCreated: onCreated);
            (file.FileName, file.MimeType) = (fileName, mimeType);
            // The store's name is set by the commit, which knows the owner.
            file.SpoSetContent(staged.Size, staged.Sha256, string.Empty);
            if (file is SpoImage image)
                image.SpoSetPixels(staged.Width, staged.Height);
            (StagedFiles ??= new(ReferenceEqualityComparer.Instance))[file] = staged;
            kept = true;
            return file;
        }
        finally
        {
            if (!kept)
                staged.Dispose();
        }
    }

    // The stored content a call asks for: the row's store, and only for a file that has a row.
    private (FileStorage Storage, FileStoreEntry Store, Guid Id) StoredContent(SpoFileBase file, string member)
    {
        RefuseRemote(member);
        ObjectDisposedException.ThrowIf(disposed, this);
        ThrowIfDiscarded();
        if (!TryTracked(file, out var tracked) || tracked.IsNew)
            throw FileErrors.Store(SpoFileStoreException.ContentNotStored, string.Empty);
        return model.FileStorage is { Stores: { } stores } storage
            ? (storage, stores.Named(file.Store), file.StoredContentId)
            : throw FileErrors.Store(SpoFileStoreException.NoStore, string.Empty);
    }

    async ValueTask<Stream> ISpoFileSpace.OpenFileContentAsync(bool async, SpoFileBase file, CancellationToken cancellationToken)
    {
        if (!async && IsBrowserHost)
            throw new SpoObjectSpaceException(SpoObjectSpaceException.SyncCallInBrowser, CoreMessages.ObjectSpaceSyncCallInBrowser("OpenReadAsync"));
        // A new file reads from its staged content, until a commit stores it or it is dropped.
        if (StagedFiles?.TryGetValue(file, out var held) == true && TryTracked(file, out var mine) && mine.IsNew)
            return held.View();
        if (remote is not null)
            return await OpenRemoteContentAsync(async, file, "OpenRead", cancellationToken).ConfigureAwait(false);
        var (storage, store, _) = StoredContent(file, "OpenRead");
        var (size, sha256) = (file.Size, file.Sha256);
        // Card P1.F5d.11: the content of an encrypted file property is decrypted on the way; each chunk is checked before a byte of it is given.
        var content = await OpenPlainContentAsync(async, file, store, cancellationToken).ConfigureAwait(false);
        return storage.VerifyOnRead ? new VerifyingStream(content, size, sha256, store.Name) : content;
    }

    // A remote ObjectSpace asks the server (D-90, card P1.F5d.10), which finds the file under the caller's rules. The length and the hash of
    // the row are checked on what arrives, whatever the store verifies, so an answer cut off on the way is never taken for the file.
    private async ValueTask<Stream> OpenRemoteContentAsync(bool async, SpoFileBase file, string member, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ThrowIfDiscarded();
        if (!TryTracked(file, out var tracked) || tracked.IsNew)
            throw FileErrors.Store(SpoFileStoreException.ContentNotStored, string.Empty);
        var request = new Remote.SpoRemoteFileRequest { Entity = tracked.Info.Metadata.Id.Value, Id = file.Id };
        var (size, sha256, store) = (file.Size, file.Sha256, file.Store);
        var nested = Enter(CallKind.Read, member);
        try
        {
            var ct = await BeginReadCallAsync(nested, cancellationToken, async, member + "Async").ConfigureAwait(false);
            return new VerifyingStream(await remote!.OpenFileAsync(async, request, ct).ConfigureAwait(false), size, sha256, store); // Safe: asked for a remote one only
        }
        finally
        {
            Leave(nested);
        }
    }

    // The pieces hold the stored bytes, whose length is the row's size, or the encrypted length of it (card P1.F5d.11).
    private DatabaseContentStream DatabaseContent(SpoFileBase file, string store, Guid contentId, long storedLength)
    {
        var type = file.GetType();
        return new DatabaseContentStream((async, seq, ct) => ReadPieceAsync(async, type, contentId, seq, ct), storedLength,
            () => FileErrors.Store(SpoFileStoreException.ContentMismatch, store));
    }

    async ValueTask ISpoFileSpace.VerifyFileContentAsync(bool async, SpoFileBase file, CancellationToken cancellationToken)
    {
        if (remote is not null)
        {
            // Read to the end: the stream judges there.
            var arriving = await OpenRemoteContentAsync(async, file, "Verify", cancellationToken).ConfigureAwait(false);
            await using (arriving.ConfigureAwait(false))
            {
                if (async)
                    await arriving.CopyToAsync(Stream.Null, cancellationToken).ConfigureAwait(false);
                else
                    arriving.CopyTo(Stream.Null);
            }
            return;
        }
        var (_, store, id) = StoredContent(file, "Verify");
        // Card P1.F5d.11: encrypted content is checked by decrypting all of it, every chunk's tag and then the row's length and hash.
        if (ProtectedFileOf(file) is not null)
        {
            await ReadCheckedAsync(async, await OpenPlainContentAsync(async, file, store, cancellationToken, verifyPiecePlaces: true).ConfigureAwait(false), file.Size, file.Sha256,
                store.Name, cancellationToken).ConfigureAwait(false);
            return;
        }
        if (store.IsDatabase)
        {
            await VerifyDatabaseContentAsync(async, file, store.Name, cancellationToken).ConfigureAwait(false);
            return;
        }
        if (!await VerifyingStream.HoldsAsync(async, store, id, file.Size, file.Sha256, cancellationToken).ConfigureAwait(false))
            throw FileErrors.Store(SpoFileStoreException.ContentMismatch, store.Name);
    }

    async ValueTask<SpoFileBase> ISpoFileSpace.CopyFileAsync(bool async, SpoFileBase file, ISpoObjectSpace target, CancellationToken cancellationToken)
    {
        var (_, store, _) = StoredContent(file, "CopyAsync");
        var into = target as SpoObjectSpace ?? throw new ArgumentException(null, nameof(target));
        var type = file.GetType();
        var storage = into.FileIntake("CopyAsync", type);
        var source = await OpenPlainContentAsync(async, file, store, cancellationToken).ConfigureAwait(false);
        return await into.NewFileCopyAsync(async, file, storage, source, cancellationToken).ConfigureAwait(false);
    }

    // The destination keeps a plain staged copy. Its property and owner determine the encryption at commit.
    private async ValueTask<SpoFileBase> NewFileCopyAsync(bool async, SpoFileBase file, FileStorage storage, Stream source,
        CancellationToken ct, Action<Tracked>? onCreated = null)
    {
        StagedContent? staged = null;
        string name, mime;
        try
        {
            try
            {
                (name, mime) = (file.FileName, file.MimeType);
                // FileName can be edited. The bytes determine the content type, and the destination store limits apply at commit.
                var description = new FileDescription(string.Empty, Image: file is SpoImage);
                var options = storage.Staging(model.FileTablePrefix);
                staged = async
                    ? await FileStaging.StageAsync(source, description, storage.Limits, options, ct).ConfigureAwait(false)
                    : FileStaging.Stage(source, description, storage.Limits, options, ct);
            }
            finally
            {
                if (async)
                    await source.DisposeAsync().ConfigureAwait(false);
                else
                    source.Dispose();
            }
            if (staged.Size != file.Size || !staged.Sha256.AsSpan().SequenceEqual(file.Sha256))
                throw FileErrors.Store(SpoFileStoreException.ContentMismatch, file.Store);
        }
        catch
        {
            staged?.Dispose();
            throw;
        }
        return NewStagedFile(file.GetType(), staged, name, mime, onCreated);
    }

    // The stage-out of a commit (D-90, cards P1.F5d.3 and P1.F5d.5a): behind the saving passes and in front of the transaction. Each new
    // file is checked and, for a store outside the database, written under its id. A commit that fails behind this leaves what it wrote:
    // the next attempt finds it there, and what nobody refers to is for the removal of orphans.
    private async ValueTask WriteStagedFilesAsync(bool async, CancellationToken ct)
    {
        DatabaseContentWrites = null;
        SealingFiles = null;
        if (fileWork is not null)
            fileWork.Placed = null;
        if (StagedFiles is null || model.FileStorage is not { Stores: { } stores } storage)
            return;
        Dictionary<object, (EntityInfo Owner, AssociationMetadata Property)>? owners = null;
        Dictionary<object, Tracked>? owning = null; // card P1.F5d.11: the owner object, whose subject an encrypted file's key follows
        foreach (var (owner, association, column) in FileReferences())
            if (!owner.PendingDelete && CurrentReference(owner, column) is { } key)
            {
                (owners ??= [])[key] = (owner.Info, association);
                (owning ??= [])[key] = owner;
            }
        var outside = new List<(Tracked Tracked, SpoFileBase File, StagedContent Content, FileStoreEntry Store)>();
        // Every file is checked before the first one is written.
        foreach (var tracked in PendingSnapshot())
        {
            if (!tracked.IsNew || tracked.Forgotten || tracked.SkipsDatabase || tracked.PendingDelete
                || tracked.Entity is not SpoFileBase file || !StagedFiles.TryGetValue(file, out var staged))
                continue;
            // The owner is the property that names the file; an attachment's is its own reference back.
            var (info, property) = OwnerOfStaged(tracked, owners) ?? throw new SpoObjectSpaceException(
                SpoObjectSpaceException.FileWithoutOwner, CoreMessages.ObjectSpaceFileWithoutOwner(tracked.Info.Metadata.ClrName), tracked.Key);
            var entry = stores.Resolve(null, FileDeclarations.StoreOf(info.Metadata, property, tracked.Info.Metadata));
            // Content outside the database is written under the file's id, and a store replaces what lies there: a key that is the client's
            // (a remote commit) must not name content that a stored file holds, in either file table and for any tenant or company.
            if (!entry.IsDatabase && await FileRowAsync(async, file.Id, ct).ConfigureAwait(false) is not null)
                throw new SpoObjectSpaceException(SpoObjectSpaceException.FileIdTaken, CoreMessages.ObjectSpaceFileIdTaken(tracked.Info.Metadata.ClrName), tracked.Key);
            CheckStagedLimits(storage.Limits.And(FileDeclarations.LimitsOf(info.Metadata, property, tracked.Info.Metadata)).And(entry.Limits), staged);
            // The type is the content's; the application may only name it more closely.
            if (!ContentSniffer.TypeFits(file.MimeType, staged.MimeType))
                throw FileErrors.Rejected(SpoFileRejection.TypeMismatch, staged.MimeType);
            // Card P1.F5d.11: content of an encrypted property is encrypted and written in the transaction, where its key can be made.
            if (ProtectedFileOf(info, property) is { } sealedBy)
            {
                // Fail closed: content of an encrypted property is never written without the owner whose subject its key follows.
                var holder = owning?.GetValueOrDefault(tracked.Key.ValueAt(0)) ?? throw new InvalidOperationException("An encrypted file has no owner object.");
                (SealingFiles ??= []).Add((tracked, staged, entry, holder, sealedBy));
                Place(file, staged, entry.Name, entry.IsDatabase ? null : LocatorOf(file));
            }
            else if (entry.IsDatabase)
            {
                (DatabaseContentWrites ??= []).Add((tracked, staged)); // written inside the transaction, behind the file's row
                Place(file, staged, entry.Name, null);
            }
            else
                outside.Add((tracked, file, staged, entry));
        }
        // Card P1.AUD.F11b: a failure of a change set a middle tier applies counts against its uploads once content is written, not for the checks
        // above (a cancelled lookup, a refused file). Content that goes into the database is written inside the transaction, behind this method:
        // there StagedOut is set where the first piece is written (WriteDatabaseContentAsync), so a cancellation during the row work costs nothing.
        foreach (var (tracked, file, staged, entry) in outside)
        {
            Checkpoint(ct);
            if (serverApply is not null)
                serverApply.StagedOut = true;
            var locator = LocatorOf(file);
            if (!await IsAlreadyWrittenAsync(async, file, staged, entry, locator, ct).ConfigureAwait(false))
            {
                await VerifyingStream.WriteCheckedAsync(async, entry, locator, staged, ct).ConfigureAwait(false);
                (fileWork!.Written ??= new(ReferenceEqualityComparer.Instance))[file] = (entry.Name, model.UtcNow()); // Safe: there are staged files
            }
            Place(file, staged, entry.Name, locator);
        }
    }

    // A commit a middle tier applied for its client that failed for good, with a known outcome: what its attempts wrote into stores outside the database has no
    // row and is taken back now, so a client's repeated failing commits cannot fill a store until the next cleanup.
    // A local ObjectSpace keeps it for its own next attempt (D-90). Never fails the failure.
    private async ValueTask RemoveUncommittedContentAsync(bool async)
    {
        if (fileWork?.Written is not { Count: > 0 } written || model.FileStorage is not { Stores: { } stores })
            return;
        var gone = new List<(FileStoreEntry Store, Guid Id, string Class)>();
        // Only locators this attempt made: another request's content under the same file id is never named here.
        foreach (var (file, (store, _)) in written)
            if (stores.TryNamed(store) is { IsDatabase: false } entry && fileWork.Locators?.TryGetValue(file, out var locator) == true)
                gone.Add((entry, locator, file.GetType().Name));
        written.Clear();
        if (gone.Count > 0)
            await DeleteRemovedContentAsync(async, gone).ConfigureAwait(false);
    }

    private void Place(SpoFileBase file, StagedContent staged, string store, Guid? locator) =>
        ((fileWork ??= new()).Placed ??= []).Add((file, staged, store, locator));

    // The content of a new file in a store outside the database lies under a locator of this ObjectSpace's making, never under the file's id: a
    // second request with the same id and the same bytes writes its own copy, and what one takes back is not the other's (card P1.CR.13).
    private Guid LocatorOf(SpoFileBase file)
    {
        var locators = (fileWork ??= new()).Locators ??= new(ReferenceEqualityComparer.Instance);
        if (!locators.TryGetValue(file, out var locator))
            locators[file] = locator = SpoGuid.NewVersion7(model.TimeProvider);
        return locator;
    }

    // Inside the transaction and behind the start of the server capture, so the store's name is a server change like every system write
    // (D-80, card P1.F5d.8).
    private void NameStagedStores()
    {
        if (fileWork?.Placed is not { } placed)
            return;
        foreach (var (file, staged, store, locator) in placed)
        {
            file.SpoSetContent(staged.Size, staged.Sha256, store, staged.MimeType);
            if (locator is { } own)
                file.SpoSetLocator(own);
            else
                file.SpoClearLocator(); // a retry in a database store: the content lies under the file's id
        }
    }

    private async ValueTask<bool> IsAlreadyWrittenAsync(bool async, SpoFileBase file, StagedContent staged, FileStoreEntry entry, Guid locator, CancellationToken ct)
    {
        // An earlier copy that may soon be old enough for a cleanup to take is written again.
        if (fileWork?.Written is not { } written || !written.TryGetValue(file, out var earlier) || earlier.Store != entry.Name
            || model.UtcNow() - earlier.At >= MinimumGrace / 2)
            return false;
        try
        {
            return await VerifyingStream.HoldsAsync(async, entry, locator, staged.Size, staged.Sha256, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
        {
            return false; // whatever is there now, it is written again
        }
    }

    // The content of the rows a commit removed for good, in stores outside the database: deleted behind the commit, never in front of it.
    private List<(FileStoreEntry Store, Guid Id, string Class)>? RemovedContent(List<(Tracked Tracked, long? Version, SpoChangeOperation Operation)> written)
    {
        if (model.FileStorage is not { Stores: { } stores })
            return null;
        List<(FileStoreEntry, Guid, string)>? removed = null;
        foreach (var (tracked, _, operation) in written)
            if (tracked.Entity is SpoFileBase file
                && (operation == SpoChangeOperation.Purged || (operation == SpoChangeOperation.Deleted && !tracked.Info.HasSoftDelete)))
            {
                if (stores.TryNamed(file.Store) is not { } entry)
                    TraceNotDeleted(file.Id, tracked.Info.Metadata.ClrName, file.Store);
                else if (!entry.IsDatabase)
                    (removed ??= []).Add((entry, CurrentContentId(file), tracked.Info.Metadata.ClrName));
            }
        return removed;
    }

    // What may be deleted now. In the application's own transaction nothing: it can still be rolled back, and then the rows name this content again.
    // The orphan cleanup removes it once no row does.
    private List<(FileStoreEntry Store, Guid Id, string Class)> KeepForApplication(List<(FileStoreEntry Store, Guid Id, string Class)> removed)
    {
        if (!InApplicationTransaction)
            return removed;
        foreach (var one in removed)
            TraceNotDeleted(one.Id, one.Class, one.Store.Name);
        return [];
    }

    private async ValueTask DeleteRemovedContentAsync(bool async, List<(FileStoreEntry Store, Guid Id, string Class)> removed)
    {
        foreach (var (entry, id, entity) in removed)
        {
            // The commit stands: nothing here may fail it, and the caller's token is not asked.
            try
            {
                if (!async && entry.Store is ISpoSyncFileStore sync)
                    sync.Delete(id);
                else if (async)
                    await entry.Store.DeleteAsync(id, CancellationToken.None).ConfigureAwait(false);
                else
                    TraceNotDeleted(id, entity, entry.Name);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                TraceNotDeleted(id, entity, entry.Name);
            }
        }
    }

    // Behind the commit of a transaction block. A block inside it may have failed and taken a removal back, so each row is asked for first:
    // content is deleted only where no row is left. Nothing here fails the committed block.
    private async ValueTask DeleteContentRemovedByBlockAsync(bool async, List<(FileStoreEntry Store, Guid Id, string Class)> removed)
    {
        var gone = new List<(FileStoreEntry Store, Guid Id, string Class)>();
        try
        {
            await EnsureOpenAsync(async, CancellationToken.None);
            foreach (var one in removed)
                if (!await IsContentNamedAsync(async, one.Id, CancellationToken.None))
                    gone.Add(one);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            foreach (var one in removed)
                TraceNotDeleted(one.Id, one.Class, one.Store.Name);
            return;
        }
        await DeleteRemovedContentAsync(async, gone);
    }

    private void TraceNotDeleted(Guid id, string entity, string store)
    {
        if (model.Trace is { IsActive: true } sink)
            sink.Message(Diagnostics.SpoTraceEvent.FileContentNotDeleted, CoreMessages.TraceFileContentNotDeleted(id, entity, store));
    }

    private (EntityInfo Owner, AssociationMetadata Property)? OwnerOfStaged(
        Tracked file, Dictionary<object, (EntityInfo Owner, AssociationMetadata Property)>? owners)
    {
        if (owners is not null && owners.TryGetValue(file.Key.ValueAt(0), out var named))
            return named;
        foreach (var association in file.Info.Metadata.Associations)
            if (association.Kind == AssociationKind.Reference && IsOwnedBack(association))
                return (file.Info, association);
        return null;
    }

    private static void CheckStagedLimits(FileLimits limits, StagedContent staged)
    {
        if (limits.MaxSize is { } most && staged.Size > most)
            throw FileErrors.Rejected(SpoFileRejection.TooLarge, most.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (!limits.Allows(staged.MimeType))
            throw FileErrors.Rejected(SpoFileRejection.TypeNotAllowed, staged.MimeType);
        if (staged.Width is { } width && staged.Height is { } height && width > limits.MaxPixels / height)
            throw FileErrors.Rejected(SpoFileRejection.TooManyPixels, limits.MaxPixels.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    private void ReleaseStaged(SPOLiteObject entity)
    {
        if (entity is SpoFileBase uploaded)
            fileWork?.Uploads?.Remove(uploaded);
        if (entity is SpoFileBase file && StagedFiles is not null && StagedFiles.Remove(file, out var staged))
        {
            staged.Dispose();
            fileWork?.Written?.Remove(file);
            fileWork?.Locators?.Remove(file);
        }
    }

    private void ReleaseAllStaged()
    {
        if (fileWork is not null)
            (fileWork.Uploads, fileWork.Claims) = (null, null);
        if (StagedFiles is null)
            return;
        foreach (var staged in StagedFiles.Values)
            staged.Dispose();
        StagedFiles = null;
        if (fileWork is not null)
            (fileWork.Written, fileWork.Locators) = (null, null);
    }
}
