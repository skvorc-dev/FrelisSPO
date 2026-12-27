using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Files;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Files;
using Frelis.SPO.Core.PersonalData;
using Frelis.SPO.Core.Protection;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.ObjectSpace;

internal sealed partial class SpoObjectSpace
{
    private sealed record StoredExportFile(
        EntityInfo Entity, Guid Id, Guid ContentId, string Name, string MimeType, long Size, byte[] Hash, string Store, Guid Company, byte[]? ProtectedName, int? Width, int? Height);

    // All statements and file-content opens join the export's existing snapshot. Only the stream form attaches content openers.
    private async ValueTask<IReadOnlyList<ExportFile>> ReadSubjectExportFilesAsync(
        bool async, SubjectSet set, SubjectStateInfo state, FieldGrants? grants, SpoSubjectExportOptions options, CancellationToken ct)
    {
        if (model.FileStorage is not { } storage)
            return [];

        var files = new List<ExportFile>();
        var remaining = options.MaxFileBytes;
        foreach (var owner in set.RelatedRows.Prepend(set.OwnRow))
        {
            foreach (var association in owner.Entity.Metadata.Associations)
            {
                if (!FileOwnership.IsFileReference(association) || association.ForeignKeyFieldNumbers is not [var field]
                    || owner.Entity.FindColumnByNumber(field) is not (var column and >= 0))
                    continue;

                var protection = ProtectedFileOf(owner.Entity, association);
                if (owner.Entity.PropertyAt(column).ExportExclude || protection?.Protection.ExportExclude == true)
                    continue;

                var file = await ReadStoredExportFileAsync(async, owner, association, column, ct).ConfigureAwait(false);
                if (file is null)
                    continue;

                var withheld = grants?.Of(owner.Entity)?.ReadDenied[column] == true
                    || (state.Value == "erased" && protection?.Protection.Retain != true)
                    || (protection is not null && !CanExportProtectedFile(set, owner, protection));
                var name = protection is not null && withheld ? string.Empty : file.Name;
                if (protection is not null && !withheld
                    && grants?.Of(file.Entity)?.ReadDenied[file.Entity.ProtectedFileNameColumn] != true)
                {
                    if (file.ProtectedName is not { } encryptedName)
                        throw InvalidFileName(file.Entity);
                    var nameKey = ValueCodec.ReadKeyId(NameField(file.Entity), encryptedName);
                    name = await SubjectFileKeyAllowedAsync(async, set, nameKey, protection.Protection.Retain, ct)
                        ? await OpenFileNameValueAsync(async, file.Entity, file.Id, file.Company, encryptedName, ct) ?? string.Empty
                        : string.Empty;
                }
                Func<bool, CancellationToken, ValueTask<Stream>>? openContent = null;
                if (options.IncludeFiles && !withheld)
                {
                    var store = storage.Stores?.Named(file.Store) ?? throw FileErrors.Store(SpoFileStoreException.NoStore, file.Store);
                    var keyId = protection is null
                        ? null
                        : await SubjectFileKeyAsync(async, set, file, store, protection.Protection.Retain, ct).ConfigureAwait(false);
                    withheld = protection is not null && keyId is null;
                    if (!withheld)
                    {
                        if (file.Size > remaining)
                            throw new SpoObjectSpaceException(SpoObjectSpaceException.SubjectExportFileLimit,
                                CoreMessages.ObjectSpaceSubjectExportFileLimit(set.Subject.Metadata.ClrName, options.MaxFileBytes))
                            { EntityName = set.Subject.Metadata.ClrName };
                        remaining -= file.Size;
                        openContent = (useAsync, token) => OpenExportFileAsync(useAsync, file, store, keyId, token);
                    }
                }
                files.Add(new ExportFile(
                    file.Id, file.Entity.Metadata.ClrName, new ExportEntityRef(owner.Entity.Metadata.ClrName, BoundData.RowKeyText(owner.Key.ValueAt(0)!)),
                    association.Name, protection is not null && withheld ? string.Empty : name, file.MimeType, file.Size, file.Hash, file.Width, file.Height, withheld, openContent));
            }
        }
        return files.OrderBy(file => file.Owner.Type, StringComparer.Ordinal).ThenBy(file => file.Owner.Key, StringComparer.Ordinal)
            .ThenBy(file => file.Member, StringComparer.Ordinal).ToArray();
    }

    private async ValueTask<StoredExportFile?> ReadStoredExportFileAsync(
        bool async, SetRow owner, AssociationMetadata association, int column, CancellationToken ct)
    {
        var ownerInfo = owner.Entity;
        var ownerKey = owner.Key.ValueAt(0)!;
        var ownerQuery = new SpoQuery(ownerInfo.Table,
            new SpoComparisonPredicate(ownerInfo.Table.Columns[ownerInfo.KeyColumns[0]].Name, SpoComparisonOperator.Equal, ownerKey),
            [], null, 1, [ownerInfo.Table.Columns[column].Name]);
        var references = await StreamRowsAsync(async, rowScope.Unfiltered(ownerQuery), ct).ConfigureAwait(false);
        if (references.Count == 0 || references[0][0] is not Guid id)
            return null;

        var file = InfoFor(association.TargetClrType);
        var keyColumn = file.Table.Columns[file.KeyColumns[0]].Name;
        var companyColumn = RowScope.StoredOf(file.Table).CompanyColumn;
        var image = typeof(SpoImage).IsAssignableFrom(association.TargetClrType);
        var columns = new List<string>
        {
            ExportFileColumn(file, nameof(SpoFileBase.FileName)),
            ExportFileColumn(file, nameof(SpoFileBase.MimeType)),
            ExportFileColumn(file, nameof(SpoFileBase.Size)),
            ExportFileColumn(file, nameof(SpoFileBase.Sha256)),
            ExportFileColumn(file, nameof(SpoFileBase.Store)),
            ColumnName(file, FilesModule.ContentIdNumber),
            ColumnName(file, FilesModule.ProtectedNameNumber),
        };
        if (companyColumn is not null)
            columns.Add(companyColumn);
        if (image)
        {
            columns.Add(ExportFileColumn(file, nameof(SpoImage.Width)));
            columns.Add(ExportFileColumn(file, nameof(SpoImage.Height)));
        }
        // Verify the stored ownership claim against both the actual reference and its owner and field. A mismatched row never supplies metadata or content.
        var predicate = new SpoAndPredicate(
            new SpoAndPredicate(new SpoComparisonPredicate(keyColumn, SpoComparisonOperator.Equal, id),
                new SpoComparisonPredicate(ExportFileColumn(file, nameof(SpoFileBase.OwnerType)), SpoComparisonOperator.Equal, owner.Root.Metadata.Id.Value)),
            new SpoAndPredicate(new SpoComparisonPredicate(ExportFileColumn(file, nameof(SpoFileBase.OwnerId)), SpoComparisonOperator.Equal, BoundData.RowKeyText(ownerKey)),
                new SpoComparisonPredicate(ExportFileColumn(file, nameof(SpoFileBase.OwnerField)), SpoComparisonOperator.Equal, ownerInfo.PropertyAt(column).Number)));
        var rows = await StreamRowsAsync(async, rowScope.Unfiltered(new SpoQuery(file.Table, predicate, [], null, 1, columns)), ct).ConfigureAwait(false);
        if (rows.Count != 1 || rows[0][2] is not long size || size < 0 || rows[0][3] is not byte[] hash || hash.Length != 32)
            throw FileErrors.Store(SpoFileStoreException.ContentMismatch, string.Empty);
        var row = rows[0];
        var company = companyColumn is null ? Guid.Empty : (Guid)row[7]!;
        return new StoredExportFile(file, id, row[5] as Guid? ?? id, (string)row[0]!, (string)row[1]!, size, hash, (string)row[4]!, company, row[6] as byte[],
            image ? (int)row[^2]! : null, image ? (int)row[^1]! : null);
    }

    private static string ExportFileColumn(EntityInfo file, string member)
    {
        // The metadata contains the columns of the built-in file base even when a file class is derived.
        for (var i = 0; i < file.ColumnProperties.Count; i++)
            if (file.PropertyAt(i).ClrName == member)
                return file.Table.Columns[i].Name;
        throw new InvalidOperationException("The file class has no metadata for " + member + ".");
    }

    private bool CanExportProtectedFile(SubjectSet set, SetRow owner, ProtectedFileProperty file)
    {
        if (!file.Protection.IsPersonalData)
            return false;
        if (file.SubjectPath is not { Count: > 0 } path)
            return owner.IsSubject;
        return model.SubjectPaths.EntriesOf(set.SubjectRoot.Metadata.Id).Any(entry => entry.Holder.Metadata.Id == owner.Entity.Metadata.Id
            && entry.Path.SequenceEqual(path) && owner.Paths.Contains(entry.PathText, StringComparer.Ordinal));
    }

    private async ValueTask<Guid?> SubjectFileKeyAsync(
        bool async, SubjectSet set, StoredExportFile file, FileStoreEntry store, bool retain, CancellationToken ct)
    {
        var stream = await OpenExportStoredBytesAsync(async, file, store, encrypted: true, ct).ConfigureAwait(false);
        try
        {
            var (_, keyId) = await ReadExportFileHeaderAsync(async, stream, file, ct).ConfigureAwait(false);
            return await SubjectFileKeyAllowedAsync(async, set, keyId, retain, ct).ConfigureAwait(false) ? keyId : null;
        }
        finally
        {
            if (async)
                await stream.DisposeAsync().ConfigureAwait(false);
            else
                stream.Dispose();
        }
    }

    private async ValueTask<bool> SubjectFileKeyAllowedAsync(bool async, SubjectSet set, Guid keyId, bool retain, CancellationToken ct)
    {
        var record = await TenantKeyChain!.FindKeyRecordAsync(async, connection, KeyTenant, keyId, ct).ConfigureAwait(false);
        if (record is null || record.State == KeyState.Destroyed)
            return false;
        var subjectOwner = KeyStore.Slot.Person(set.SubjectRoot.Metadata.Id, set.Key.ValueAt(0)!, Guid.Empty).Owner;
        return (record.Kind == KeyKind.Person && string.Equals(record.Owner, subjectOwner, StringComparison.Ordinal))
            || (retain && record.Kind == KeyKind.Retention);
    }

    private async ValueTask<Stream> OpenExportFileAsync(bool async, StoredExportFile file, FileStoreEntry store, Guid? approvedKeyId, CancellationToken ct)
    {
        var stored = await OpenExportStoredBytesAsync(async, file, store, approvedKeyId is not null, ct).ConfigureAwait(false);
        if (approvedKeyId is null)
            return new VerifyingStream(stored, file.Size, file.Hash, file.Store);

        byte[] header;
        try
        {
            Guid keyId;
            (header, keyId) = await ReadExportFileHeaderAsync(async, stored, file, ct).ConfigureAwait(false);
            if (keyId != approvedKeyId.Value)
                throw InvalidExportFile(file);
        }
        catch
        {
            await DisposeQuietlyAsync(async, stored).ConfigureAwait(false);
            throw;
        }

        // Check the header on the same stream that is decrypted, including external stores.
        var content = await DecryptAsync(async, new PrefixedStream(header, stored), file.Entity.Metadata.ClrName, file.Company, file.Id,
            inCall: true, ct).ConfigureAwait(false);
        return new VerifyingStream(content, file.Size, file.Hash, file.Store);
    }

    private static async ValueTask<(byte[] Header, Guid KeyId)> ReadExportFileHeaderAsync(
        bool async, Stream stream, StoredExportFile file, CancellationToken ct)
    {
        var header = new byte[ContentFormat.HeaderLength];
        var count = async
            ? await stream.ReadAtLeastAsync(header, header.Length, throwOnEndOfStream: false, ct).ConfigureAwait(false)
            : stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
        if (count != header.Length || !ContentFormat.TryReadKeyId(header, out var keyId))
            throw InvalidExportFile(file);
        return (header, keyId);
    }

    private static SpoCiphertextInvalidException InvalidExportFile(StoredExportFile file) => new(file.Entity.Metadata.ClrName, "Content");

    private async ValueTask<Stream> OpenExportStoredBytesAsync(
        bool async, StoredExportFile file, FileStoreEntry store, bool encrypted, CancellationToken ct)
    {
        if (!store.IsDatabase)
            return await VerifyingStream.OpenAsync(async, store, file.ContentId, ct).ConfigureAwait(false);
        var info = ContentOf(file.Entity);
        var column = info.FindColumnByNumber(FilesModule.ContentDataNumber);
        var length = encrypted ? ContentFormat.StoredLength(file.Size) : file.Size;
        return new DatabaseContentStream(async (useAsync, sequence, token) =>
        {
            var rows = await PieceRowsAsync(useAsync, info, file.ContentId, sequence, column, token).ConfigureAwait(false);
            return rows.Count == 0 ? null : rows[0][0] as byte[];
        }, length, () => FileErrors.Store(SpoFileStoreException.ContentMismatch, file.Store));
    }
}
