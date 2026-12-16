using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.ObjectSpace;

// D-118 (1), D-135, card P1.F20.2a: new objects whose key the database generates. Such an object is "key pending": its Id is 0, and the
// identity map holds it under a placeholder key that no other record and no application key equals, so new objects never collide. Which
// placeholder belongs to which object is the by-reference set below; every lookup of an object's own record goes through TryRecord.
internal sealed partial class SpoObjectSpace
{
    // Equal only to itself, so two pending records are two keys. It never leaves the map: errors and results carry the Id.
    private sealed class PendingKey
    {
        public override string ToString() => "0";
    }

    private static bool IsKeyPending(Tracked tracked) =>
        tracked.Info.Metadata.KeyGeneratedByDatabase && tracked.IsNew && tracked.Key.ValueAt(0) is PendingKey;

    private bool IsKeyPending(SPOLiteObject entity) => pendingKeys?.ContainsKey(entity) == true;

    private static object IdOf(EntityInfo info, SPOLiteObject entity) =>
        info.PropertyAt(info.KeyColumns[0]).GetValue!(entity)!; // Safe: a usable entity has the getter, and a generated key is an int or a long

    private static bool IsUnsetKey(object? id) => id is 0 or 0L;

    private static SpoKeyValue ResultKeyOf(Tracked tracked) =>
        IsKeyPending(tracked) ? new SpoKeyValue(IdOf(tracked.Info, tracked.Entity)) : tracked.Key;

    // The key of the new record of an object: its placeholder, remembered by the object.
    private SpoKeyValue NewPendingKey(SPOLiteObject entity)
    {
        var key = new SpoKeyValue((object)new PendingKey());
        (pendingKeys ??= new(ReferenceEqualityComparer.Instance))[entity] = key;
        return key;
    }

    // The record this ObjectSpace holds for exactly this instance: by its placeholder while its key is pending, else by its Id.
    private bool TryRecord(EntityInfo info, SPOLiteObject entity, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Tracked? tracked)
    {
        tracked = null;
        if ((rare?.PendingKeys is not { } pending || !pending.TryGetValue(entity, out var key))
            && (rare?.DeferredCloneKeys is not { } deferred || !deferred.TryGetValue(entity, out key))
            && !info.TryKeyOf(entity, out key))
            return false;
        return map.TryGetValue((info.Identity, key), out tracked) && ReferenceEquals(tracked.Entity, entity);
    }

    // The object the reference holds, when it holds one; never a load.
    private static SPOLiteObject? HeldTarget(AssociationMetadata association, SPOLiteObject entity) => association.GetValue(entity) as SPOLiteObject;

    private static SPOLiteObject? HeldTarget(EntityInfo info, SPOLiteObject entity, int column)
    {
        var property = info.PropertyAt(column);
        if (property.ReferencedType is null)
            return null;
        foreach (var association in info.Metadata.Associations)
            if (association.Kind == AssociationKind.Reference && association.ForeignKeyFieldNumbers.Contains(property.Number))
                return HeldTarget(association, entity);
        return null;
    }

    // What a commit cannot write with a key that does not exist yet, found before the transaction exists and again behind the server
    // hooks. A reference holds its target, and the row writer reads the target's Id when the referrer's statement runs, so what is left
    // to refuse is a target this commit does not insert in time: one it does not save at all, one in a cycle of references that cannot
    // be null, and one whose key a protected value needs in front of the inserts. (A reference is never a field of a number series.)
    private void CheckKeyPending()
    {
        if (!model.HasGeneratedKeys)
            return;
        var referring = false;
        foreach (var tracked in PendingSnapshot())
        {
            if (tracked.SkipsDatabase || tracked.Forgotten || RowGoes(tracked))
                continue;
            var (info, entity) = (tracked.Info, tracked.Entity);
            foreach (var association in info.Metadata.Associations)
            {
                if (association.Kind != AssociationKind.Reference || model.FindEntity(association.TargetClrType) is not { Metadata.KeyGeneratedByDatabase: true }
                    || HeldTarget(association, entity) is not { } target)
                    continue;
                if (!IsKeyPending(target))
                {
                    // Never saved and no pending record here: a new object that was deleted or rolled back, or one of another ObjectSpace.
                    if (IsNeverSaved(target))
                        throw KeyPendingNotSaved(entity, target);
                    continue;
                }
                if (!IsInsertedByThisCommit(target))
                    throw KeyPendingNotSaved(entity, target);
                referring |= tracked.IsNew;
            }
            if (info.HasProtected && PendingWithin(entity, SubjectPathLength) is { } subject)
                throw KeyPendingNotSaved(entity, subject);
        }
        if (linkChanges is { Count: > 0 })
            foreach (var change in linkChanges.All())
            {
                CheckLinkEnd(change.First, change.Second);
                CheckLinkEnd(change.Second, change.First);
            }
        if (referring)
            CheckKeyPendingOrder();
    }

    // A personal-data value reaches its data subject through at most three references, and is bound to that subject's key (D-93).
    private const int SubjectPathLength = 3;

    private bool IsNeverSaved(SPOLiteObject target) => !target.SpoIsCommitted && IsUnsetKey(target.SpoKeyObject);

    private void CheckLinkEnd(SPOLiteObject end, SPOLiteObject other)
    {
        if (!InfoFor(end.GetType()).Metadata.KeyGeneratedByDatabase)
            return;
        if (IsKeyPending(end) ? !IsInsertedByThisCommit(end) : IsNeverSaved(end))
            throw KeyPendingNotSaved(other, end);
    }

    // A remote commit's new object whose row the caller may not read leaves this ObjectSpace without ever receiving its Id (0), while the stored foreign
    // key of a visible row that refers to it is not. That reference now reads as it does after a load, where a row the caller cannot read is null: it is
    // cleared through the system path (no change bit, no hook, as the server's own values are applied), and the referrer stays unmodified unless it was.
    private void ForgetHiddenReferences(List<SPOLiteObject> gone)
    {
        foreach (var tracked in map.Values)
        {
            var (info, entity) = (tracked.Info, tracked.Entity);
            if (tracked.Forgotten)
                continue;
            foreach (var association in info.Metadata.Associations)
            {
                if (association.Kind != AssociationKind.Reference || association.ForeignKeyFieldNumbers.Count != 1
                    || HeldTarget(association, entity) is not { } held || !gone.Exists(g => ReferenceEquals(g, held)))
                    continue;
                var column = info.FindColumnByNumber(association.ForeignKeyFieldNumbers[0]);
                if (column < 0)
                    continue;
                var clean = !entity.SpoHasChanges;
                entity.SpoBeginLoading();
                try
                {
                    if (info.Slots(entity)[column] is var slot and >= 0)
                        entity.SpoNoteWrite(slot);
                    SetStored(info, entity, column, null);
                }
                finally
                {
                    entity.SpoAbortLoading();
                }
                // The system clear is accepted first, so an edit a handler makes in the notification stays pending; the notification itself
                // waits for the phase behind the commit, where a throwing handler cannot turn a stored commit into a failed one.
                if (clean)
                    entity.SpoAcceptChanges();
                (afterCommitNotes ??= []).Add((entity, info.PropertyAt(column).ClrName));
            }
        }
    }

    private bool IsInsertedByThisCommit(SPOLiteObject target) =>
        TryRecord(InfoFor(target.GetType()), target, out var record) && record.IsNew && !record.SkipsDatabase && !record.Forgotten;

    private SPOLiteObject? PendingWithin(SPOLiteObject entity, int steps)
    {
        foreach (var association in InfoFor(entity.GetType()).Metadata.Associations)
        {
            if (association.Kind != AssociationKind.Reference || HeldTarget(association, entity) is not { } target)
                continue;
            if (IsKeyPending(target))
                return target;
            if (steps > 1 && PendingWithin(target, steps - 1) is { } found)
                return found;
        }
        return null;
    }

    // The new rows in the order the commit will insert them: every pending target is in front of its referrers, or the reference can be
    // left empty by the insert and set afterwards (the two steps of D-83).
    private void CheckKeyPendingOrder()
    {
        var ordered = OrderedInserts(added.FindAll(static t => !t.SkipsDatabase), out var firstInCycle);
        var place = new Dictionary<SPOLiteObject, int>(ordered.Count, ReferenceEqualityComparer.Instance);
        for (var i = 0; i < ordered.Count; i++)
            place[ordered[i].Entity] = i;
        for (var i = 0; i < ordered.Count; i++)
        {
            var (info, entity) = (ordered[i].Info, ordered[i].Entity);
            foreach (var association in info.Metadata.Associations)
            {
                if (association.Kind != AssociationKind.Reference || HeldTarget(association, entity) is not { } target || !IsKeyPending(target))
                    continue;
                var at = place[target]; // Safe: CheckKeyPending saw that this commit inserts it
                if (at < i || (CanBeLeftEmpty(info, association) && (at == i || at >= firstInCycle)))
                    continue;
                throw new SpoObjectSpaceException(SpoObjectSpaceException.KeyPendingCycle,
                    CoreMessages.ObjectSpaceKeyPendingCycle(info.Metadata.ClrName, InfoFor(target.GetType()).Metadata.ClrName));
            }
        }
    }

    private static bool CanBeLeftEmpty(EntityInfo info, AssociationMetadata association) =>
        association.ForeignKeyFieldNumbers.Count == 1
        && info.Metadata.Properties.FirstOrDefault(p => p.Number == association.ForeignKeyFieldNumbers[0]) is { IsNullable: true };

    private SpoObjectSpaceException KeyPendingNotSaved(SPOLiteObject referrer, SPOLiteObject target) => new(
        SpoObjectSpaceException.KeyPendingTargetNotSaved,
        CoreMessages.ObjectSpaceKeyPendingTargetNotSaved(InfoFor(referrer.GetType()).Metadata.ClrName, InfoFor(target.GetType()).Metadata.ClrName));

    // The insert returned the key: a system write (no change bit; PropertyChanged waits for the commit), and the record moves from its
    // placeholder to the key. Returns the key value.
    private object AcceptGeneratedKey(EntityInfo info, SPOLiteObject entity, IReadOnlyList<object?> generated)
    {
        if (generated.Count != 1 || generated[0] is not { } value || !TryRecord(info, entity, out var tracked) || !IsKeyPending(tracked))
            throw new InvalidOperationException($"The insert of '{info.Metadata.ClrName}' did not return one generated key.");
        var key = new SpoKeyValue(value);
        // A database without AUTOINCREMENT may hand out the number of a row that is gone while an object of it is still tracked here.
        if (map.ContainsKey((info.Identity, key)))
            throw new SpoObjectSpaceException(
                SpoObjectSpaceException.GeneratedKeyAlreadyTracked, CoreMessages.ObjectSpaceGeneratedKeyAlreadyTracked(info.Metadata.ClrName), key);
        var (pending, zero) = (tracked.Key, IdOf(info, entity));
        map.Remove((info.Identity, pending));
        entity.SystemAssignId(value);
        tracked.Key = key;
        MapW[(info.Identity, key)] = tracked;
        pendingKeys!.Remove(entity); // Safe: the record was found pending
        (generatedKeys ??= []).Add((tracked, pending, zero));
        return value;
    }

    // The commit failed or rolled back: every object is key-pending again with Id 0, and the next commit inserts it again. A reference
    // holds its target object, so what refers to it reads 0 again and the key of the failed attempt is kept nowhere.
    private void RestoreGeneratedKeys()
    {
        if (generatedKeys is null)
            return;
        for (var i = generatedKeys.Count - 1; i >= 0; i--)
            RestoreKey(generatedKeys[i].Tracked, generatedKeys[i].Pending, generatedKeys[i].Zero);
        generatedKeys = null;
    }

    private void RestoreKey(Tracked tracked, SpoKeyValue pending, object zero)
    {
        map.Remove((tracked.Info.Identity, tracked.Key));
        tracked.Entity.SystemAssignId(zero);
        tracked.Key = pending;
        MapW[(tracked.Info.Identity, pending)] = tracked;
        (pendingKeys ??= new(ReferenceEqualityComparer.Instance))[tracked.Entity] = pending;
    }

    // Behind a commit that stands and has applied the server's values, so that what a handler changes stays pending: PropertyChanged for each
    // generated Id, once, before the hooks behind the commit. A handler that
    // throws joins the other after-commit failures (D-124).
    private void AnnounceGeneratedKeys(ref List<Exception>? failures)
    {
        if (generatedKeys is not { } assigned)
            return;
        generatedKeys = null;
        foreach (var (tracked, _, _) in assigned)
            RaiseAfterCommitNote(tracked.Entity, nameof(SPOLiteObject<int>.Id), ref failures);
    }

    // The values the server set and the references cleared because their target is hidden from the caller are announced after the apply has
    // accepted every object (an edit a handler makes stays pending) and before the hooks; a handler that throws joins the failures.
    private void AnnounceAfterCommitNotes(ref List<Exception>? failures)
    {
        if (afterCommitNotes is not { } notes)
            return;
        afterCommitNotes = null;
        foreach (var (entity, property) in notes)
            RaiseAfterCommitNote(entity, property, ref failures);
    }

    private void RaiseAfterCommitNote(SPOLiteObject entity, string property, ref List<Exception>? failures)
    {
        var outer = BeginUserCode(UserCode.AfterCommit, "PropertyChanged");
        try
        {
            // Each subscriber is called on its own: one that throws does not keep the later ones from the note (D-124).
            var thrown = new List<Exception>();
            entity.SpoRaisePropertyChanged(property, thrown);
            if (thrown.Count > 0)
                (failures ??= []).AddRange(thrown);
        }
        finally
        {
            EndUserCode(outer);
        }
    }

    // A moved child that holds a pending object reads that object's Id, 0, as its key: it is no child of another owner with that value.
    private bool RefersToPending(EntityInfo child, AssociationMetadata collection, SPOLiteObject moved, IReadOnlyList<object> owners)
    {
        if (pendingKeys is not { Count: > 0 })
            return false;
        foreach (var association in child.Metadata.Associations)
            if (association.Kind == AssociationKind.Reference && association.AssociationName == collection.AssociationName
                && HeldTarget(association, moved) is { } held && IsKeyPending(held))
                return !owners.Any(owner => ReferenceEquals(owner, held));
        return false;
    }
}
