using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Files;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Files;
using Frelis.SPO.Core.Protection;

namespace Frelis.SPO.Core.ObjectSpace;

// Encrypted file content (D-93, cards P1.F16.2b and P1.F5d.11). A file property marked [SpoGdpr] or [SpoPrivacy] has its file's content stored
// encrypted under the key of the owner's data subject (or the privacy, retention or unattributed key, by the rules of protected values), bound to the
// tenant, the file's company and the file's id. The row's Size and Sha256 describe the plain content; a store checks the encrypted bytes it took with
// their own count and hash. Staged content stays plain until the commit: it is encrypted inside the commit's transaction, where the key is made on
// first need, and then written like any content (the database pieces, a store outside the database). A read finds the key the header names.
internal sealed partial class SpoObjectSpace
{
    // The new files of the running commit attempt whose content is encrypted before it is written, and the encrypted copies to release at its end.
    private List<(Tracked File, StagedContent Plain, FileStoreEntry Store, Tracked Owner, ProtectedFileProperty Property)>? SealingFiles
    {
        get => fileWork?.Sealing;
        set
        {
            if (value is not null || fileWork is not null)
                (fileWork ??= new()).Sealing = value;
        }
    }

    /// <summary>The declaration of a file property of an owner whose file's content is encrypted, or null.</summary>
    private static ProtectedFileProperty? ProtectedFileOf(EntityInfo owner, AssociationMetadata property) =>
        owner.ProtectedFiles is { } all && property.ForeignKeyFieldNumbers.Count == 1
        && all.TryGetValue(property.ForeignKeyFieldNumbers[0], out var found) && found.Association.Name == property.Name ? found : null;

    /// <summary>
    /// The declaration that encrypts the content of a stored file, by the owner its row names, or null. The model decides, not the stored bytes, so a
    /// declared property never hands out what it holds as it is.
    /// </summary>
    private ProtectedFileProperty? ProtectedFileOf(Guid ownerType, int ownerField) =>
        model.HasProtectedContent && ownerType != Guid.Empty && model.FindEntity(ownerType) is { ProtectedFiles: { } all }
        && all.TryGetValue(ownerField, out var found) ? found : null;

    private ProtectedFileProperty? ProtectedFileOf(SpoFileBase file) => ProtectedFileOf(file.OwnerType, file.OwnerField);

    // In the commit's transaction, in front of the first statement: each new file of an encrypted property is encrypted under its owner's key, then
    // written to a store outside the database here, or kept for the pieces that go in behind the file's row. A failure fails the commit.
    private async ValueTask SealFileContentAsync(bool async, ISpoTransaction transaction, CancellationToken ct)
    {
        if (SealingFiles is not { Count: > 0 } sealing || model.FileStorage is not { } storage)
            return;
        var chain = TenantKeyChain ?? throw new InvalidOperationException("A model with encrypted file content has a key chain.");
        var scope = RunningKeys();
        foreach (var (file, plain, store, owner, property) in sealing)
        {
            Checkpoint(ct);
            var ownerCompany = owner.Info.Table.CompanyColumn is null ? Guid.Empty : await CompanyOfAsync(async, owner.Info, owner.Entity, 0, ct) ?? Guid.Empty;
            var fileCompany = file.Info.Table.CompanyColumn is null ? Guid.Empty : await CompanyOfAsync(async, file.Info, file.Entity, 0, ct) ?? Guid.Empty;
            var slot = await SlotOfAsync(async, owner, property.Protection, property.SubjectPath, property.Association.Name, ownerCompany, ct, checkFirstReference: true);
            var id = ((SpoFileBase)file.Entity).Id;
            StagedContent encrypted;
            using (var key = await chain.GetActiveKeyAsync(async, connection, transaction, () => new SpoSavepoint(RunSavepointDepth, ++runSavepoints), scope,
                KeyTenant, slot, ct))
            {
                SealFileName(file.Info, (SpoFileBase)file.Entity, fileCompany, key);
                encrypted = await FileStaging.SealAsync(async, plain, new ContentCipherTransform(key, KeyTenant, fileCompany, id),
                    storage.Staging(model.FileTablePrefix), ct);
            }
            (fileWork!.Sealed ??= []).Add(encrypted); // Safe: SealingFiles lives there
            if (store.IsDatabase)
                (DatabaseContentWrites ??= []).Add((file, encrypted));
            else
            {
                if (serverApply is not null)
                    serverApply.StagedOut = true;
                await VerifyingStream.WriteCheckedAsync(async, store, LocatorOf((SpoFileBase)file.Entity), encrypted, ct);
                (fileWork!.Written ??= new(ReferenceEqualityComparer.Instance))[(SpoFileBase)file.Entity] = (store.Name, model.UtcNow());
            }
        }
    }

    // At the end of a commit attempt, whatever its outcome: the encrypted copies are released.
    private void ReleaseSealedContent()
    {
        if (fileWork is not { } work)
            return;
        work.SealedNames = null;
        if (work.Sealed is not { } all)
            return;
        foreach (var one in all)
            one.Dispose();
        work.Sealed = null;
    }

    /// <summary>The stored bytes of a file, pinned to the content locator read before opening it.</summary>
    private async ValueTask<Stream> OpenStoredBytesAsync(bool async, SpoFileBase file, FileStoreEntry store, Guid contentId,
        bool encrypted, CancellationToken ct) =>
        store.IsDatabase
            ? DatabaseContent(file, store.Name, contentId, encrypted ? ContentFormat.StoredLength(file.Size) : file.Size)
            : await VerifyingStream.OpenAsync(async, store, contentId, ct).ConfigureAwait(false);

    /// <summary>Opens the plain content, decrypted and authenticated for a protected file.</summary>
    private async ValueTask<Stream> OpenPlainContentAsync(bool async, SpoFileBase file, FileStoreEntry store, CancellationToken ct,
        bool verifyPiecePlaces = false)
    {
        if (ProtectedFileOf(file) is null)
            return await OpenStoredBytesAsync(async, file, store, file.StoredContentId, encrypted: false, ct);

        var nested = Enter(CallKind.Read, "OpenRead");
        Guid company;
        Guid contentId;
        try
        {
            ct = await BeginReadCallAsync(nested, ct, async, "OpenReadAsync").ConfigureAwait(false);
            await EnsureOpenAsync(async, ct);
            var info = InfoFor(file.GetType());
            company = info.Table.CompanyColumn is null ? Guid.Empty
                : await CompanyOfAsync(async, info, file, 0, ct) ?? throw new SpoCiphertextInvalidException(info.Metadata.ClrName, "Content");
            // Resolve the locator anew so a tracked file can open content after rotation and cleanup of its older copy.
            var rows = await UnfilteredRowsAsync(async, info,
                new SpoComparisonPredicate(info.Table.PrimaryKey[0], SpoComparisonOperator.Equal, file.Id),
                [info.FindColumnByNumber(FileStoreNumber), info.FindColumnByNumber(FilesModule.ContentIdNumber)], 1, ct);
            if (rows.Count != 1 || rows[0][0] is not string storeName || model.FileStorage?.Stores?.TryNamed(storeName) is not { } current)
                throw FileErrors.Store(SpoFileStoreException.ContentMismatch, store.Name);
            store = current;
            contentId = rows[0][1] as Guid? ?? file.Id;
        }
        finally
        {
            Leave(nested);
        }

        if (verifyPiecePlaces && store.IsDatabase)
            await VerifyPiecePlacesAsync(async, file, store.Name, contentId, ContentFormat.StoredLength(file.Size), ct).ConfigureAwait(false);
        var stored = await OpenStoredBytesAsync(async, file, store, contentId, encrypted: true, ct).ConfigureAwait(false);
        return await DecryptAsync(async, stored, file.GetType().Name, company, file.Id, inCall: false, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// A stream that decrypts <paramref name="stored"/>, which it owns: the header is read to find the key it names, and handed back in front of the rest.
    /// <paramref name="inCall"/> says whether the caller already runs a call of this ObjectSpace (maintenance), which the key read then joins.
    /// </summary>
    private async ValueTask<Stream> DecryptAsync(bool async, Stream stored, string entity, Guid company, Guid fileId, bool inCall, CancellationToken ct)
    {
        var kept = false;
        try
        {
            var header = new byte[ContentFormat.HeaderLength];
            var read = async
                ? await stored.ReadAtLeastAsync(header, header.Length, throwOnEndOfStream: false, ct).ConfigureAwait(false)
                : stored.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
            if (read != header.Length || !ContentFormat.TryReadKeyId(header, out var keyId))
                throw new SpoCiphertextInvalidException(entity, "Content");
            using var key = await ContentKeyAsync(async, keyId, inCall, ct).ConfigureAwait(false);
            // The stream keeps a copy of the key bytes; a destroyed key is the erased error here, before a byte is read.
            var plain = new ContentCipherTransform(key, KeyTenant, company, fileId).OpenRead(new PrefixedStream(header, stored));
            kept = true;
            return plain;
        }
        finally
        {
            if (!kept)
                await DisposeQuietlyAsync(async, stored);
        }
    }

    private async ValueTask<UnwrappedKey> ContentKeyAsync(bool async, Guid keyId, bool inCall, CancellationToken ct)
    {
        if (remote is not null || TenantKeyChain is not { } chain)
            throw new InvalidOperationException("Encrypted content is opened by a server ObjectSpace of a model with a key chain.");
        if (inCall)
            return await chain.GetKeyAsync(async, connection, KeyTenant, keyId, ct).ConfigureAwait(false);
        var nested = Enter(CallKind.Read, "OpenRead");
        try
        {
            ct = await BeginReadCallAsync(nested, ct, async, "OpenReadAsync").ConfigureAwait(false);
            await EnsureOpenAsync(async, ct);
            return await chain.GetKeyAsync(async, connection, KeyTenant, keyId, ct).ConfigureAwait(false);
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

    private static async ValueTask DisposeQuietlyAsync(bool async, Stream stream)
    {
        try
        {
            if (async)
                await stream.DisposeAsync().ConfigureAwait(false);
            else
                stream.Dispose();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
        }
    }

    /// <summary>Reads the plain content to its end through the row's length and hash: a changed chunk, a cut-off end or another content fail.</summary>
    private static async ValueTask ReadCheckedAsync(bool async, Stream plain, long size, byte[] sha256, string store, CancellationToken ct)
    {
        var checking = new VerifyingStream(plain, size, sha256, store);
        await using (checking.ConfigureAwait(false))
        {
            if (async)
                await checking.CopyToAsync(Stream.Null, ct).ConfigureAwait(false);
            else
                checking.CopyTo(Stream.Null);
        }
    }
}
