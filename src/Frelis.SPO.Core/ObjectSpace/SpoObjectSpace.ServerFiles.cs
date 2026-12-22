using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Files;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Core.Files;

namespace Frelis.SPO.Core.ObjectSpace;

// File content for a remote client (D-90, card P1.F5d.10). A file is given only through its owner: the row says who that is, and the owner is
// read as the caller reads it (tenant, row filters, read grants, soft delete). So a rule on an owner holds for its files, and a file the caller
// may not read answers as one that is not there.
internal sealed partial class SpoObjectSpace
{
    /// <summary>
    /// The content of a stored file the context may read through its owner, or null. <paramref name="exposed"/> says whether a class is open
    /// for reading to the caller: the file's own class and its owner's must be. The stream is the caller's to dispose.
    /// </summary>
    internal async Task<(Stream Content, long Size)?> ServerOpenFileAsync(Guid entity, Guid id, Func<Guid, bool> exposed, CancellationToken ct)
    {
        var info = ServerEntity(entity);
        if (!FileOwnership.IsFile(new EntityId(RootIdOf(info))))
            throw Invalid();
        SpoFileBase? file = null;
        var nested = Enter(CallKind.Read, "ServerOpenFile");
        try
        {
            var token = await BeginReadCallAsync(nested, ct, true, "ServerOpenFileAsync").ConfigureAwait(false);
            await EnsureOpenAsync(true, token);
            if (await StoredFileAsync(info, id, token) is { } found && exposed(InfoFor(found.GetType()).Metadata.Id.Value)
                && await HasReadableOwnerAsync(found, exposed, token))
                file = found;
        }
        catch (Exception failure) when (LockError(failure) is { } locked)
        {
            throw locked;
        }
        finally
        {
            Leave(nested);
        }
        return file is null ? null : (await ((ISpoFileSpace)this).OpenFileContentAsync(true, file, ct), file.Size);
    }

    private async Task<SpoFileBase?> StoredFileAsync(EntityInfo info, Guid id, CancellationToken ct)
    {
        var rows = await ReadByKeysAsync(true, info, info.Table.Columns[info.KeyColumns[0]].Name, [id], hideDeleted: true, ct, null,
            traceAs: Diagnostics.SpoTraceOperation.Get);
        return rows.OfType<SpoFileBase>().FirstOrDefault();
    }

    // The owner the row names, read as the context reads it, with its reference still on this file.
    private async Task<bool> HasReadableOwnerAsync(SpoFileBase file, Func<Guid, bool> exposed, CancellationToken ct)
    {
        var mine = InfoFor(file.GetType());
        // An attachment: the file's own reference names the object that holds it, and the row is stamped with the file itself.
        if (file.OwnerType == RootIdOf(mine))
            return await HasReadableHolderAsync(file, mine, exposed, ct);
        foreach (var known in model.Entities)
        {
            if (model.FindEntity(known.Id.Value) is not { IsReadable: true } owner || RootIdOf(owner) != file.OwnerType)
                continue;
            foreach (var association in owner.Metadata.Associations)
            {
                if (!FileOwnership.IsFileReference(association) || association.ForeignKeyFieldNumbers[0] != file.OwnerField
                    || owner.FindColumnByNumber(file.OwnerField) is not (var column and >= 0))
                    continue;
                var rows = await ReadByKeysAsync(true, owner, owner.Table.Columns[column].Name, [file.Id], hideDeleted: true, ct, null);
                foreach (var row in rows.OfType<SPOLiteObject>())
                    if (InfoFor(row.GetType()) is var actual && exposed(actual.Metadata.Id.Value)
                        && Audit.AuditEntryBuilder.KeyTextOf(actual, row) == file.OwnerId)
                        return true;
            }
        }
        return false;
    }

    private async Task<bool> HasReadableHolderAsync(SpoFileBase file, EntityInfo mine, Func<Guid, bool> exposed, CancellationToken ct)
    {
        foreach (var association in mine.Metadata.Associations)
        {
            if (association.Kind != AssociationKind.Reference || association.ForeignKeyFieldNumbers[0] != file.OwnerField || !IsOwnedBack(association)
                || mine.FindColumnByNumber(file.OwnerField) is not (var column and >= 0) || mine.ReadValues(file)[column] is not { } key
                || model.FindEntity(association.TargetClrType) is not { } holder)
                continue;
            var rows = await ReadByKeysAsync(true, holder, holder.Table.Columns[holder.KeyColumns[0]].Name, [key], hideDeleted: true, ct, null);
            return rows.OfType<SPOLiteObject>().Any(row => exposed(InfoFor(row.GetType()).Metadata.Id.Value));
        }
        return false;
    }
}
