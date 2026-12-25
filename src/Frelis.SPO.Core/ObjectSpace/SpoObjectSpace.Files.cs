using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Files;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Files;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.ObjectSpace;

// Owned files (D-90, card P1.F5d.1b). A file reference is an aggregated reference, so delete, restore and purge are the cascade's
// (D-83); here are what a file adds to it: a replaced or cleared file goes, a file has one owner for its whole life, and a commit
// stamps that owner into the file's row.
internal sealed partial class SpoObjectSpace
{
    // What file work keeps between calls, made on first use: an ObjectSpace that touches no file pays no byte for it.
    private sealed class FileWork
    {
        public Dictionary<Tracked, (Tracked Owner, int Column)>? Released;
        public Dictionary<SpoFileBase, StagedContent>? Staged;
        public List<(Tracked File, StagedContent Content)>? DatabaseWrites;
        // The store each new file of the running commit attempt went to, put on the rows inside the transaction.
        public List<(SpoFileBase File, StagedContent Content, string Store, Guid? Locator)>? Placed;
        // Content an earlier commit attempt put into a store outside the database, by the store's name: not written a second time.
        public Dictionary<SpoFileBase, (string Store, DateTime At)>? Written;
        // Card P1.CR.13: the locator each new file's content has in a store outside the database. It is this ObjectSpace's own, made once per file
        // object, so what a failed attempt took back or left is never another request's content.
        public Dictionary<SpoFileBase, Guid>? Locators;
        // Card P1.F5d.10. On a client: the upload each new file names. On a server: the uploads the running commit claims.
        // Card P1.F5d.11: the new files of the running commit attempt whose content is encrypted in its transaction, and the encrypted copies.
        public List<(Tracked File, StagedContent Plain, FileStoreEntry Store, Tracked Owner, Protection.ProtectedFileProperty Property)>? Sealing;
        public List<StagedContent>? Sealed;
        public Dictionary<SpoFileBase, byte[]>? SealedNames;
        public Dictionary<SpoFileBase, Guid>? Uploads;
        public List<Guid>? Claims;
        // The files the running commit encrypts again because their row moved to another person, with the locators of the old and the new copy, and
        // the new locators of earlier commits, for the file objects held since before.
        public List<(FileStoreEntry Store, Guid Old, Guid New, string Class)>? Moved;
        public Dictionary<Guid, Guid>? MovedLocators;
    }

    // Kept with the other state only some ObjectSpaces need (card P1.F26.48); setting null makes nothing.
    private FileWork? fileWork
    {
        get => rare?.Files;
        set
        {
            if (value is not null || rare is not null)
                (rare ??= new()).Files = value;
        }
    }

    // The files this unit of work marked because their reference moved away, with the owner and the column: a reference that is set
    // back before the commit succeeds takes the mark back. Dropped with the cascade's record.
    private Dictionary<Tracked, (Tracked Owner, int Column)>? ReleasedFiles
    {
        get => fileWork?.Released;
        set
        {
            if (value is not null || fileWork is not null)
                (fileWork ??= new()).Released = value;
        }
    }

    private Dictionary<SpoFileBase, StagedContent>? StagedFiles
    {
        get => fileWork?.Staged;
        set
        {
            if (value is not null || fileWork is not null)
                (fileWork ??= new()).Staged = value;
        }
    }

    // The new files of the running commit attempt whose content goes into the transaction.
    private List<(Tracked File, StagedContent Content)>? DatabaseContentWrites
    {
        get => fileWork?.DatabaseWrites;
        set
        {
            if (value is not null || fileWork is not null)
                (fileWork ??= new()).DatabaseWrites = value;
        }
    }

    // A new file that replaces a stored one is inserted under a placeholder owner, because the old row still holds the owner when the
    // inserts run; this is set behind the updates and the deletes.
    private readonly record struct FileOwner(Tracked File, Guid Type, string Id, int Field);

    private static Guid RootIdOf(EntityInfo info) => (info.Metadata.Hierarchy?.RootId ?? info.Metadata.Id).Value;

    // The key the column of a reference holds now, and the one it held at load or at the last commit.
    private static object? CurrentReference(Tracked owner, int column) => owner.Info.ReadValues(owner.Entity)[column];

    private static bool ReferenceMoved(Tracked owner, int column) => !owner.IsNew && owner.Info.DiffersFromOriginal(owner.Entity, column);

    private IEnumerable<(Tracked Owner, AssociationMetadata Association, int Column)> FileReferences()
    {
        foreach (var owner in PendingSnapshot())
        {
            if (owner.Forgotten || owner.SkipsDatabase || owner.Entity is SpoFileBase)
                continue;
            foreach (var association in owner.Info.Metadata.Associations)
                if (FileOwnership.IsFileReference(association) && owner.Info.FindColumnByNumber(association.ForeignKeyFieldNumbers[0]) is var column and >= 0)
                    yield return (owner, association, column);
        }
    }

    private async Task<Tracked?> FileByKeyAsync(bool async, Tracked owner, AssociationMetadata association, object key, CancellationToken ct)
    {
        if (model.FindEntity(association.TargetClrType) is not { } target)
            return null;
        if (association.GetValue(owner.Entity) is SPOLiteObject known && TryTracked(known, out var held) && Equals(held.Key.ValueAt(0), key))
            return held;
        cascadeRead = true;
        try
        {
            foreach (var row in await ReadByKeysAsync(async, target, target.Table.Columns[target.KeyColumns[0]].Name, [key], hideDeleted: false, ct, null, owner.Info, association))
                if (row is SPOLiteObject file && TryTracked(file, out var tracked))
                    return tracked;
        }
        finally
        {
            cascadeRead = false;
        }
        return null;
    }

    // Replace and clear: the file a reference moved away from is marked for delete, soft or hard by its class.
    private async ValueTask ReleaseFilesAsync(bool async, CancellationToken ct)
    {
        if (ReleasedFiles is not null)
            foreach (var (file, (owner, column)) in ReleasedFiles.ToList())
                if (owner.Forgotten || !ReferenceMoved(owner, column))
                {
                    if (file.PendingDelete)
                    {
                        (file.PendingDelete, file.Purge) = (false, false);
                        Note(SpoObjectsChangeKind.Undeleted, file.Entity);
                    }
                    ReleasedFiles.Remove(file);
                }
        List<(Tracked Owner, AssociationMetadata Association, int Column)>? moved = null;
        foreach (var reference in FileReferences())
            if (ReferenceMoved(reference.Owner, reference.Column))
                (moved ??= []).Add(reference);
        if (moved is null)
            return;
        foreach (var (owner, association, column) in moved)
        {
            if (owner.Info.OriginalValue(owner.Entity, column) is not { } old
                || await FileByKeyAsync(async, owner, association, old, ct) is not { } file
                || file.Forgotten || file.PendingDelete || (file.Info.HasSoftDelete && file.Entity.SystemIsDeleted))
                continue;
            (ReleasedFiles ??= [])[file] = (owner, column);
            MarkDeleted(file);
        }
    }

    // Behind every hook and in front of the first statement: each file a reference now names gets that owner, or already has it; a new
    // file that nothing owns fails the commit. Returns the owners to set behind the updates and the deletes.
    private async ValueTask<List<FileOwner>?> StampFileOwnersAsync(bool async, CancellationToken ct)
    {
        if (!model.HasAggregated)
            return null;
        NameStagedStores();
        List<Tracked>? fresh = null;
        foreach (var tracked in PendingSnapshot())
            if (tracked is { IsNew: true, Forgotten: false, SkipsDatabase: false } && tracked.Entity is SpoFileBase file)
            {
                if (file.SpoOwnerStamp is not null)
                    file.SpoSetOwner(Guid.Empty, string.Empty, 0); // what a failed attempt left
                (fresh ??= []).Add(tracked);
            }
        List<FileOwner>? later = null;
        HashSet<Tracked>? owned = null;
        var references = FileReferences().ToList();
        // The references that replace a stored file: their owner columns are still taken while the inserts run.
        foreach (var (owner, association, column) in references)
        {
            if (owner.PendingDelete || !(owner.IsNew || ReferenceMoved(owner, column)) || CurrentReference(owner, column) is not { } key
                || await FileByKeyAsync(async, owner, association, key, ct) is not { } file || file.Entity is not SpoFileBase entity)
                continue;
            var (type, id, field) = (RootIdOf(owner.Info), Audit.AuditEntryBuilder.KeyTextOf(owner.Info, owner.Entity)!, association.ForeignKeyFieldNumbers[0]); // Safe: a stored class has a key
            if (!(owned ??= []).Add(file) || (!file.IsNew && !(entity.OwnerType == type && entity.OwnerId == id && entity.OwnerField == field)))
                throw FileAlreadyOwned(file);
            if (!file.IsNew)
                continue;
            if (ReferenceMoved(owner, column) && owner.Info.OriginalValue(owner.Entity, column) is not null)
            {
                entity.SpoSetOwner(RootIdOf(file.Info), Audit.AuditEntryBuilder.KeyTextOf(file.Info, entity)!, -field); // Safe: as above
                (later ??= []).Add(new FileOwner(file, type, id, field));
            }
            else
                entity.SpoSetOwner(type, id, field);
        }
        // An attachment: a file class with a reference back to the object whose aggregated collection holds it. The file's own row is
        // then the owning property, so the file's identity and the reference's number are what is unique.
        foreach (var tracked in PendingSnapshot())
        {
            if (tracked.Forgotten || tracked.SkipsDatabase || tracked.PendingDelete || tracked.Entity is not SpoFileBase file)
                continue;
            foreach (var association in tracked.Info.Metadata.Associations)
            {
                if (association.Kind != AssociationKind.Reference || !IsOwnedBack(association)
                    || tracked.Info.FindColumnByNumber(association.ForeignKeyFieldNumbers[0]) is not (var column and >= 0))
                    continue;
                if (ReferenceMoved(tracked, column))
                    throw FileAlreadyOwned(tracked);
                if (!tracked.IsNew || CurrentReference(tracked, column) is null)
                    continue;
                if (!(owned ??= []).Add(tracked))
                    throw FileAlreadyOwned(tracked);
                file.SpoSetOwner(RootIdOf(tracked.Info), Audit.AuditEntryBuilder.KeyTextOf(tracked.Info, file)!, association.ForeignKeyFieldNumbers[0]); // Safe: as above
            }
        }
        if (fresh is not null)
            foreach (var file in fresh)
                if (!file.PendingDelete && ((SpoFileBase)file.Entity).SpoContentStamp is not { Store.Length: > 0 })
                    throw new SpoObjectSpaceException(
                        SpoObjectSpaceException.FileWithoutContent, CoreMessages.ObjectSpaceFileWithoutContent(file.Info.Metadata.ClrName), file.Key);
        if (fresh is not null)
            foreach (var file in fresh)
                if (!file.PendingDelete && owned?.Contains(file) != true)
                    throw new SpoObjectSpaceException(
                        SpoObjectSpaceException.FileWithoutOwner, CoreMessages.ObjectSpaceFileWithoutOwner(file.Info.Metadata.ClrName), file.Key);
        return later;
    }

    private static SpoObjectSpaceException FileAlreadyOwned(Tracked file) =>
        new(SpoObjectSpaceException.FileAlreadyOwned, CoreMessages.ObjectSpaceFileAlreadyOwned(file.Info.Metadata.ClrName), file.Key);

    private bool IsOwnedBack(AssociationMetadata reference) =>
        model.FindEntity(reference.TargetClrType) is { } owner
        && owner.Metadata.Associations.Any(a => a.Kind == AssociationKind.Collection && a.IsAggregated && a.AssociationName == reference.AssociationName);

    // The real owners of the new files that replaced one: a system write, so no version step and no modified stamp.
    private async ValueTask SetLaterFileOwnersAsync(bool async, ISpoTransaction transaction, List<FileOwner> owners, CancellationToken ct)
    {
        foreach (var (tracked, type, id, field) in owners)
        {
            Checkpoint(ct); // a statement boundary (D-81)
            var info = tracked.Info;
            var file = (SpoFileBase)tracked.Entity;
            file.SpoSetOwner(type, id, field);
            var values = info.ReadValues(file);
            var changes = new SpoColumnValue[3];
            Abstractions.Schema.SchemaTable? table = null;
            for (var i = 0; i < 3; i++)
            {
                var column = info.FindColumnByNumber(FilesModule.OwnerTypeNumber + i);
                var (stored, name) = info.StoredColumn(column);
                (table, changes[i]) = (stored, new SpoColumnValue(name, values[column]));
            }
            int affected;
            try
            {
                TraceAs(Diagnostics.SpoTraceOperation.Update, info);
                affected = async
                    ? await rowScope.UpdateAsync(connection, transaction, table!, tracked.Key, changes, null, null, ct, operation: null) // Safe: set by the loop
                    : rowScope.Update(connection, transaction, table!, tracked.Key, changes, null, null, operation: null);
            }
            catch (Exception ex) when (MapViolation(ex, info) is { } violation)
            {
                throw violation;
            }
            if (affected == 0)
                throw new SpoObjectSpaceException(SpoObjectSpaceException.RowMissing, CoreMessages.ObjectSpaceRowMissing(info.Metadata.ClrName), tracked.Key);
        }
    }
}
