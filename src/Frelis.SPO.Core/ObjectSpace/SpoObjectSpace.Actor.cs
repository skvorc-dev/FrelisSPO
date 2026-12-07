using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Core.ObjectSpace;

// Card P1.F14.2 (D-88, D-177): the Guid id columns next to the "by" text columns, stamped with the text ones. A model has them only with
// built-in security, so every method is a no-op for a model without (the column index is -1).
internal sealed partial class SpoObjectSpace
{
    // The user's key of a context sealed by the security service for built-in users; null for any other context.
    private Guid? ActorKey => Context.TryGetItem<Guid>(SpoExecutionContext.UserKeyItem, out var key) ? key : null;

    private void StampActorIdsOnInsert(EntityInfo info, SPOLiteObject entity, string? suppliedCreatedBy, string? suppliedModifiedBy)
    {
        if (info.CreatedByIdColumn < 0 && info.ModifiedByIdColumn < 0)
            return;
        var key = ActorKey;
        if (info.CreatedByIdColumn >= 0 && !(info.KeepsSuppliedAuditTimes && suppliedCreatedBy is not null))
            entity.SystemCreatedById = key;
        if (info.ModifiedByIdColumn >= 0 && !(info.KeepsSuppliedAuditTimes && suppliedModifiedBy is not null))
            entity.SystemModifiedById = key;
    }

    // The same choices as the "by" text columns make on an update; returns which stamped columns moved, for the typed writer.
    private StampedColumns StampActorIdsOnUpdate(EntityInfo info, SPOLiteObject entity, string? modifiedBy, string? deletedBy, bool softDeleting, bool restoring)
    {
        if (info.ModifiedByIdColumn < 0 && info.DeletedByIdColumn < 0)
            return StampedColumns.None;
        var moved = StampedColumns.None;
        var key = ActorKey;
        if (info.ModifiedByIdColumn >= 0 && !(info.ModifiedByColumn >= 0 && KeepsSupplied(info, entity, info.ModifiedByColumn, modifiedBy is not null)))
        {
            if (entity.SystemModifiedById != key)
                moved |= StampedColumns.ModifiedById;
            entity.SystemModifiedById = key;
        }
        if (info.DeletedByIdColumn >= 0)
        {
            if (restoring && entity.SystemDeletedById is not null)
            {
                moved |= StampedColumns.DeletedById;
                entity.SystemDeletedById = null;
            }
            else if (softDeleting && !(info.KeepsSuppliedAuditTimes && deletedBy is not null))
            {
                if (entity.SystemDeletedById != key)
                    moved |= StampedColumns.DeletedById;
                entity.SystemDeletedById = key;
            }
        }
        return moved;
    }

    // MatchesAsWritten: the ids as the commit will write them, so a filter "created by me" sees the row as it will be stored.
    private void StampActorIdsForGate(EntityInfo info, SPOLiteObject entity, bool insert)
    {
        var key = ActorKey;
        if (insert && info.CreatedByIdColumn >= 0)
            entity.SystemCreatedById = key;
        if (info.ModifiedByIdColumn >= 0)
            entity.SystemModifiedById = key;
    }

    // The bulk statements stamp the same key as the text column, as the column stores a Guid (ExecuteUpdate, ExecuteDelete on soft delete).
    private BulkConstant ActorIdValue(EntityInfo info, int column) => new(info.ToStored(column, ActorKey));
}
