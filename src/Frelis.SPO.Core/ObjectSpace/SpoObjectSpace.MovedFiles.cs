using System.Globalization;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Files;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Files;
using Frelis.SPO.Core.Protection;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Core.ObjectSpace;

// The files of a row that moves to another person (D-93). Content and name are encrypted again under the new person's key inside the commit, behind the
// rows' own writes. The new copy lies under a locator of its own, so the old one stays whole until the transaction has committed: a store outside the
// database loses the old copy only behind the commit, and a commit that fails, or whose outcome is unknown, leaves the content its row names.
internal sealed partial class SpoObjectSpace
{
    private static bool FollowsPerson(ProtectedFileProperty file) =>
        file.Protection is { IsPersonalData: true, Retain: false } && file.SubjectPath is { Count: > 0 };

    // The encrypted files of a changed row whose own reference on the way to the person changed.
    private static List<ProtectedFileProperty>? MovedFilesOf(Tracked owner)
    {
        if (owner.IsNew || owner.Info.ProtectedFiles is not { } files)
            return null;
        List<ProtectedFileProperty>? moved = null;
        foreach (var file in files.Values)
            if (FollowsPerson(file) && owner.Info.FindColumnByNumber(file.SubjectPath![0]) is var first and >= 0 // Safe: checked by FollowsPerson
                && owner.Info.IsChanged(owner.Entity, first))
                (moved ??= []).Add(file);
        return moved;
    }

    private async ValueTask MoveFilesAsync(bool async, ISpoTransaction transaction, List<Tracked> writes, CancellationToken ct)
    {
        if (remote is not null || !model.HasProtectedContent)
            return;
        foreach (var owner in writes)
        {
            if (MovedFilesOf(owner) is not { } files)
                continue;
            var info = owner.Info;
            // The row as this commit wrote it: a file reference the caller may not read is followed too.
            var table = RowScope.StoredOf(info.Table);
            var names = files.Select(f => info.Table.Columns[info.FindColumnByNumber(f.Association.ForeignKeyFieldNumbers[0])].Name).ToList();
            if (table.CompanyColumn is { } companyColumn)
                names.Add(companyColumn);
            var where = TenantAllCompaniesWhere(table,
                new SpoComparisonPredicate(info.Table.Columns[info.KeyColumns[0]].Name, SpoComparisonOperator.Equal, owner.Key.ValueAt(0)));
            Checkpoint(ct);
            TraceAs(SpoTraceOperation.Query, info);
            var query = new SpoQuery(table, where, [], null, 1, names);
            var rows = async ? await connection.QueryAsync(query, ct) : connection.Query(query);
            if (rows.Count == 0)
                continue;
            var company = table.CompanyColumn is not null && rows[0][files.Count] is Guid own ? own : Guid.Empty;
            for (var i = 0; i < files.Count; i++)
            {
                if (rows[0][i] is not Guid fileId)
                    continue;
                var file = files[i];
                await MoveFileAsync(async, transaction, file.Association, fileId,
                    async () => await ActiveKeyAsync(async, transaction,
                        await SlotOfAsync(async, owner, file.Protection, file.SubjectPath, file.Association.Name, company, ct), ct), disposeTarget: true, ct);
            }
        }
    }

    private ValueTask<UnwrappedKey> ActiveKeyAsync(bool async, ISpoTransaction transaction, KeyStore.Slot slot, CancellationToken ct) =>
        (TenantKeyChain ?? throw new InvalidOperationException("A model with protected fields or files has a key chain."))
            .GetActiveKeyAsync(async, connection, transaction, () => new SpoSavepoint(RunSavepointDepth, ++runSavepoints), RunningKeys(), KeyTenant, slot, ct);

    // Encrypts the content and the name of one file again under the key given. A file whose key is destroyed stays erased. Anything that cannot be read
    // or written fails the commit: the file never stays behind under the former person's key without a word.
    private async ValueTask MoveFileAsync(bool async, ISpoTransaction transaction, AssociationMetadata property, Guid fileId,
        Func<ValueTask<UnwrappedKey>> getTarget, bool disposeTarget, CancellationToken ct)
    {
        var declared = model.FindEntity(property.TargetClrType) ?? throw new InvalidOperationException("A file property refers to a class of the model.");
        var info = model.FindEntity(RootIdOf(declared)) ?? declared;
        if (connection is not IBulkConnection bulk)
            throw new SpoObjectSpaceException(SpoObjectSpaceException.BulkRefused, Resources.CoreMessages.ObjectSpaceBulkRefused(info.Metadata.ClrName, "provider"));
        await LockFileRowAsync(async, info, fileId, ct);

        var table = RowScope.StoredOf(info.Table);
        string Name(int number) => info.Table.Columns[info.FindColumnByNumber(number)].Name;
        var byId = new SpoComparisonPredicate(info.Table.PrimaryKey[0], SpoComparisonOperator.Equal, fileId);
        var columns = new List<string>
        {
            Name(FilesModule.ProtectedNameNumber), Name(FilesModule.ContentIdNumber), Name(FileStoreNumber), Name(FileSizeNumber), Name(FileHashNumber),
        };
        if (table.CompanyColumn is { } companyColumn)
            columns.Add(companyColumn);
        TraceAs(SpoTraceOperation.Query, info);
        var query = new SpoQuery(table, TenantAllCompaniesWhere(table, byId), [], null, 1, columns);
        var rows = async ? await connection.QueryAsync(query, ct) : connection.Query(query);
        if (rows.Count == 0)
            return;
        var row = rows[0];
        var field = NameField(info);
        if (row[0] is not byte[] storedName || row[4] is not byte[] hash)
            throw InvalidFileName(info);
        // The name and the content of a file always change their person together.
        var nameKeyId = ValueCodec.ReadKeyId(field, storedName);
        using var former = await ContentKeyAsync(async, nameKeyId, inCall: true, ct);
        if (former.IsDestroyed)
            return;
        var target = await getTarget();
        using var ownedTarget = disposeTarget ? target : null;
        if (nameKeyId == target.Id)
            return;

        var stores = model.FileStorage?.Stores ?? throw FileErrors.Store(SpoFileStoreException.NoStore, string.Empty);
        var store = stores.Named(row[2] as string ?? string.Empty);
        var (contentId, size) = (row[1] as Guid? ?? fileId, Convert.ToInt64(row[3], CultureInfo.InvariantCulture));
        var company = table.CompanyColumn is not null && row[5] is Guid own ? own : Guid.Empty;

        var bound = NameBinding(info, company, fileId);
        var name = FileNameCodec.Encrypt(field, FileNameCodec.Decrypt(field, storedName, former.Id, former.Key, bound), target.Id, target.Key, bound);
        var next = SpoGuid.NewVersion7(model.TimeProvider);
        var stored = store.IsDatabase
            ? new DatabaseContentStream(async (useAsync, seq, token) =>
            {
                var pieces = ContentOf(info);
                var found = await PieceRowsAsync(useAsync, pieces, contentId, seq, pieces.FindColumnByNumber(FilesModule.ContentDataNumber), token, allCompanies: true);
                return found.Count == 0 ? null : found[0][0] as byte[];
            }, ContentFormat.StoredLength(size), () => FileErrors.Store(SpoFileStoreException.ContentMismatch, store.Name))
            : await VerifyingStream.OpenAsync(async, store, contentId, ct);
        Stream plain;
        try
        {
            plain = await DecryptAsync(async, stored, info.Metadata.ClrName, company, fileId, inCall: true, ct); // owns the stored stream
        }
        catch (SpoContentErasedException)
        {
            return;
        }
        using (var checking = new VerifyingStream(plain, size, hash, store.Name))
        using (var staged = await FileStaging.SealAsync(async, checking, size, new ContentCipherTransform(target, KeyTenant, company, fileId),
            model.FileStorage.Staging(model.FileTablePrefix), ct))
        {
            // Noted first: a copy that fails half-way is taken back too.
            ((fileWork ??= new()).Moved ??= []).Add((store, contentId, next, info.Metadata.ClrName));
            if (serverApply is not null)
                serverApply.StagedOut = true;
            if (store.IsDatabase)
            {
                var pieces = ContentOf(info);
                await InsertPiecesAsync(async, transaction, pieces, next, staged, pieces.Table.CompanyColumn is null ? null : company, ct);
                var pieceTable = RowScope.StoredOf(pieces.Table);
                var old = new SpoComparisonPredicate(pieces.Table.Columns[pieces.FindColumnByNumber(FilesModule.ContentFileNumber)].Name, SpoComparisonOperator.Equal, contentId);
                await ExecuteAsync(new BulkCommand(pieceTable, TenantAllCompaniesWhere(pieceTable, old), null, []), SpoTraceOperation.Delete, pieces);
            }
            else
                await VerifyingStream.WriteCheckedAsync(async, store, next, staged, ct);
        }

        // Only the locator that was read is switched: a file moved or rotated meanwhile fails the commit.
        SpoPredicate current = row[1] is Guid
            ? new SpoComparisonPredicate(Name(FilesModule.ContentIdNumber), SpoComparisonOperator.Equal, contentId)
            : new SpoNullCheckPredicate(Name(FilesModule.ContentIdNumber), IsNull: true);
        var affected = await ExecuteAsync(new BulkCommand(table, TenantAllCompaniesWhere(table, new SpoAndPredicate(byId, current)),
        [
            new BulkAssignment(Name(FilesModule.ContentIdNumber), new BulkConstant(next)),
            new BulkAssignment(Name(FilesModule.ProtectedNameNumber), new BulkConstant(name)),
        ], []), SpoTraceOperation.Update, info);
        if (affected != 1)
            throw new SpoConcurrencyException(info.Metadata.ClrName, new SpoKeyValue(fileId));

        async ValueTask<int> ExecuteAsync(BulkCommand command, SpoTraceOperation operation, EntityInfo of)
        {
            Checkpoint(ct);
            TraceAs(operation, of);
            return async ? await bulk.ExecuteBulkAsync(transaction, command, ct) : bulk.ExecuteBulk(transaction, command);
        }
    }

    // A file's row is locked before the key of its name is read, so a move and a rename at the same time cannot leave the name under the former key.
    private async ValueTask LockFileRowAsync(bool async, EntityInfo info, Guid fileId, CancellationToken ct)
    {
        if (connection is not IRowLockConnection locks)
            return;
        Checkpoint(ct);
        TraceAs(SpoTraceOperation.Get, info);
        await rowScope.LockLevelRowAsync(async, locks, info.Levels is { } levels ? levels[0].Table : info.Table, new SpoKeyValue(fileId), SpoLockMode.Exclusive,
            new SpoLockWait(block?.LockWait ?? model.LockWait), ct);
    }

    /// <summary>The locator of a held file's content: its own, or the one a move of its row gave it since it was read.</summary>
    private Guid CurrentContentId(SpoFileBase file)
    {
        var id = file.StoredContentId;
        while (fileWork?.MovedLocators?.TryGetValue(id, out var next) == true)
            id = next;
        return id;
    }

    // Behind a commit: the old copies in stores outside the database join the content to delete.
    private List<(FileStoreEntry Store, Guid Id, string Class)>? WithMovedContent(List<(FileStoreEntry Store, Guid Id, string Class)>? removed)
    {
        if (fileWork is not { Moved: { } moved } work)
            return removed;
        work.Moved = null;
        foreach (var (store, old, next, entity) in moved)
        {
            (work.MovedLocators ??= [])[old] = next;
            if (block is { } running)
                (running.Layers[^1].MovedLocators ??= []).Add(old);
            if (!store.IsDatabase)
                (removed ??= []).Add((store, old, entity));
        }
        return removed;
    }

    // Behind an attempt that certainly committed nothing: the new copies outside the database have no row. Never fails the failure.
    private async ValueTask DropMovedContentAsync(bool async)
    {
        if (fileWork is not { Moved: { } moved } work)
            return;
        work.Moved = null;
        List<(FileStoreEntry Store, Guid Id, string Class)> gone = [.. moved.Where(static m => !m.Store.IsDatabase).Select(static m => (m.Store, m.New, m.Class))];
        if (gone.Count > 0)
            await DeleteRemovedContentAsync(async, gone).ConfigureAwait(false);
    }

    // Whether a row of any company of the tenant names this content.
    private async ValueTask<bool> IsContentNamedAsync(bool async, Guid id, CancellationToken ct)
    {
        foreach (var info in FileRoots())
        {
            var table = RowScope.StoredOf(info.Table);
            var content = ColumnName(info, FilesModule.ContentIdNumber);
            var named = new SpoOrPredicate(new SpoComparisonPredicate(content, SpoComparisonOperator.Equal, id),
                new SpoAndPredicate(new SpoNullCheckPredicate(content, true), new SpoComparisonPredicate(info.Table.PrimaryKey[0], SpoComparisonOperator.Equal, id)));
            TraceAs(SpoTraceOperation.Query, info);
            var query = new SpoQuery(table, TenantAllCompaniesWhere(table, named), [], null, 1, [info.Table.PrimaryKey[0]]);
            if ((async ? await connection.QueryAsync(query, ct) : connection.Query(query)).Count > 0)
                return true;
        }
        return false;
    }
}
