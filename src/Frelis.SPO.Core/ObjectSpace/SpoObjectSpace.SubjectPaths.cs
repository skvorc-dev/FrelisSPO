using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.PersonalData;
using Frelis.SPO.Core.Protection;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.ObjectSpace;

internal sealed partial class SpoObjectSpace
{
    private readonly record struct SubjectWrite(Tracked Owner, string Member, IReadOnlyList<int>? Path, ProtectedColumn? Unread, bool Seals);

    private readonly record struct SubjectMiddleRow(EntityInfo Info, SpoKeyValue Key);

    private readonly record struct SubjectPathUse(Tracked Holder, IReadOnlyList<int> Path, bool Original, int FirstHop = 0);

    private sealed class SubjectPathPlan
    {
        internal readonly HashSet<SubjectPathUse> Paths = [];
        internal readonly Dictionary<(Tracked Holder, int Column, bool Original), (bool Found, object? Value)> FirstKeys = [];
        internal readonly Dictionary<SubjectMiddleRow, (SpoLockMode Mode, HashSet<string> Columns)> Rows = [];
        internal readonly Dictionary<(SubjectMiddleRow Row, int Column), (bool Found, object? Value)> Links = [];
        internal Dictionary<SubjectMiddleRow, IReadOnlyList<object?>?>? LockedRows;
    }

    private SubjectPathPlan? SubjectPlan => rare?.SubjectPaths;

    private SpoSerializationException RetrySubjectPath(SpoSerializationException failure)
    {
        (rare ??= new()).SubjectPathRetryFailure = failure;
        return failure;
    }

    private async ValueTask LockSubjectPathsAsync(bool async, List<SubjectWrite>? candidates, IReadOnlyList<SubjectStateRow> restricted,
        HashSet<SPOLiteObject>? linked, CancellationToken ct)
    {
        if (candidates is not null)
            foreach (var (owner, member, path, _, seals) in candidates)
                if (seals && path is { Count: > 1 })
                    await PlanAsync(owner, path, member, original: false);
        if (model.AuditTable is not null && model.HasProtectedFields && model.SubjectPaths.HasDownstream)
            foreach (var (owner, column, original) in AuditedSubjectPaths())
                await PlanAsync(owner, column.SubjectPath!, column.Property.ClrName, original);
        if (model.SubjectPaths.HasDownstream && DownstreamReseals(PendingSnapshot()) is { } downstream)
            foreach (var (middle, entry) in downstream)
                if (entry.Path.Count - entry.HopIndex > 1)
                    await PlanAsync(middle, entry.Path, entry.Hops[entry.HopIndex].Association.Name, original: false, firstHop: entry.HopIndex);
        if (restricted.Count > 0 && CurrentRestrictionOverrideReason is null)
        {
            var subjectRoots = restricted.Select(static row => row.EntityId).Distinct().ToArray();
            foreach (var tracked in added)
                if (!tracked.SkipsDatabase)
                    await PlanRestrictedPathsAsync(tracked, subjectRoots);
            foreach (var tracked in WriteTargets(linked))
                if (WriteOperationOf(tracked, linked) is { } operation && ChecksProposedRestriction(tracked, operation))
                    await PlanRestrictedPathsAsync(tracked, subjectRoots);
        }
        if (SubjectPlan is not { Rows.Count: > 0 } plan)
            return;

        if (connection is not IRowLockConnection locks)
            throw new SpoCapabilityMissingException(SpoCapability.RowLocks, model.Provider.Name);
        var wait = new SpoLockWait(block?.LockWait ?? model.LockWait);
        var lockedRows = plan.LockedRows = new(plan.Rows.Count);
        // Take middle-row locks before writing any holder. Order them by stored table and key across all values and files of the save.
        foreach (var (row, (mode, columns)) in plan.Rows.OrderBy(pair => RowScope.StoredOf(pair.Key.Info.Table).Name, StringComparer.Ordinal)
            .ThenBy(pair => BoundData.RowKeyText(pair.Key.Key.ValueAt(0)), StringComparer.Ordinal))
        {
            Checkpoint(ct);
            TraceAs(SpoTraceOperation.Get, row.Info);
            try
            {
                lockedRows.Add(row, await rowScope.ReadSubjectRowLockedAsync(async, locks, row.Info.Table, row.Key, columns, mode, wait, ct));
            }
            catch (Exception failure) when ((failure as SpoSerializationException ?? OpenedDialect?.MapLockError(failure)) is SpoSerializationException serialization)
            {
                throw RetrySubjectPath(serialization);
            }
        }

        async ValueTask PlanRestrictedPathsAsync(Tracked holder, Guid[] subjectRoots)
        {
            foreach (var rootId in subjectRoots)
                foreach (var entry in ProposedRestrictionPaths(holder, rootId))
                    if (entry.Path.Count > 1)
                        await PlanAsync(holder, entry.Path, holder.Info.Metadata.ClrName, original: false, checkingRestriction: true);
        }

        async ValueTask PlanAsync(Tracked owner, IReadOnlyList<int> path, string member, bool original, int firstHop = 0,
            bool checkingRestriction = false)
        {
            var planning = (rare ??= new()).SubjectPaths ??= new();
            if (planning.Paths.Add(new(owner, path, original, firstHop)))
                await SubjectOfAsync(async, owner, path, member, ct, sealing: true, original: original, plan: planning,
                    firstHop: firstHop, checkingRestriction: checkingRestriction);
        }
    }

    // Without a version check, compare the holder's own reference in the UPDATE. This also covers a reference read from storage
    // because it was not loaded. A save that writes the reference itself uses the value it will store.
    private void CheckSubjectReferenceOnUpdate(Tracked tracked, int column, object? key)
    {
        var all = (rare ??= new()).SubjectReferenceChecks ??= [];
        if (!all.TryGetValue(tracked, out var references))
            all[tracked] = references = [];
        if (references.TryGetValue(column, out var prior) && !Equals(prior, key))
            throw new SpoConcurrencyException(tracked.Info.Metadata.ClrName, tracked.Key, tracked.Entity);
        references[column] = key;
    }

    private async ValueTask<object?> ReadSubjectReferenceForUpdateAsync(bool async, Tracked holder, int column, bool hasMiddleRows,
        CancellationToken ct)
    {
        if (rare?.SubjectReferenceChecks is { } all && all.TryGetValue(holder, out var references)
            && references.TryGetValue(column, out var prior))
            return prior;
        if (connection is not IRowLockConnection locks)
            throw new SpoCapabilityMissingException(SpoCapability.RowLocks, model.Provider.Name);

        var info = holder.Info;
        var columns = new HashSet<string>(StringComparer.Ordinal) { info.Table.Columns[column].Name };
        Checkpoint(ct);
        TraceAs(SpoTraceOperation.Get, info);
        var wait = new SpoLockWait(block?.LockWait ?? model.LockWait);
        IReadOnlyList<object?>? row;
        try
        {
            row = await rowScope.ReadSubjectRowLockedAsync(async, locks, info.Table, holder.Key, columns, SpoLockMode.Exclusive, wait, ct);
        }
        catch (Exception failure) when ((failure as SpoSerializationException ?? OpenedDialect?.MapLockError(failure)) is SpoSerializationException serialization)
        {
            throw RetrySubjectPath(serialization);
        }
        // The middle rows were already locked in order. A different first key would require another lock plan.
        if (row is null || (hasMiddleRows && (!SubjectPlan!.FirstKeys.TryGetValue((holder, column, false), out var planned)
            || !planned.Found || !Equals(row[column], planned.Value))))
            throw new SpoConcurrencyException(info.Metadata.ClrName, holder.Key, holder.Entity);
        return row[column];
    }

    private SpoPredicate? SubjectReferenceCheck(Tracked tracked)
    {
        if (rare?.SubjectReferenceChecks is not { } all || !all.TryGetValue(tracked, out var references))
            return null;
        SpoPredicate? combined = null;
        foreach (var (column, key) in references.OrderBy(static reference => reference.Key))
        {
            var name = tracked.Info.Table.Columns[column].Name;
            SpoPredicate condition = key is null ? new SpoNullCheckPredicate(name, IsNull: true)
                : new SpoComparisonPredicate(name, SpoComparisonOperator.Equal, key);
            combined = combined is null ? condition : new SpoAndPredicate(combined, condition);
        }
        return combined;
    }

    // Attribution uses only tenant- and company-scoped foreign keys. A persisted intermediate is read under a save-long lock, even if its
    // object was loaded earlier. Use the staged foreign key only when this save writes it. Nothing read here reaches a tracked object.
    private async ValueTask<(EntityId Class, object Key, bool CompanyOwned)?> SubjectOfAsync(bool async, Tracked tracked,
        IReadOnlyList<int>? subjectPath, string member, CancellationToken ct, bool sealing, bool original = false,
        SubjectPathPlan? plan = null, int firstHop = 0, bool checkFirstReference = false, bool checkingRestriction = false)
    {
        if (subjectPath is not { } path)
            return null;
        var hasMiddleRows = path.Count - firstHop > 1;
        if (sealing && hasMiddleRows && plan is null && SubjectPlan?.Paths.Contains(new(tracked, path, original, firstHop)) != true)
            throw new InvalidOperationException("The subject path was not included in this save's lock plan.");
        var info = tracked.Info;
        var rowKey = tracked.Key.ValueAt(0);
        Tracked? held = tracked;
        if (path.Count == 0)
            return (RootOf(info.Metadata), rowKey, info.Table.CompanyColumn is not null);
        HashSet<(EntityId Root, string KeyText)>? visited = hasMiddleRows
            ? [(RootOf(info.Metadata), BoundData.RowKeyText(rowKey))]
            : null;
        for (var hop = firstHop; hop < path.Count; hop++)
        {
            var number = path[hop];
            var column = info.FindColumnByNumber(number);
            var association = info.Metadata.Associations.FirstOrDefault(a => a.Kind == AssociationKind.Reference && a.ForeignKeyFieldNumbers.Count == 1
                && a.ForeignKeyFieldNumbers[0] == number);
            if (column < 0 || association is null || info.PropertyAt(column).GetValue is not { } read
                || model.FindEntity(association.TargetClrType) is not { } target)
                return null;

            var last = hop == path.Count - 1;
            var entity = held?.Entity;
            var slot = entity is null ? -1 : info.Slots(entity)[column];
            var readable = entity is not null && (slot < 0 || !IsUnread(entity, slot));
            var checkOwnReference = hop == 0 && checkFirstReference && !tracked.IsNew
                && (!info.HasVersion || IsNotVersionedUpdate(tracked)) && !info.IsChanged(tracked.Entity, column) && !RowGoes(tracked);
            object? key;
            if ((sealing || checkingRestriction) && hop > firstHop)
            {
                if (checkingRestriction && held is not null && RowGoes(held))
                    return null;
                var participates = held is { Forgotten: false, SkipsDatabase: false };
                var insertedHere = !original && participates && held!.IsNew && !IsInsertedInBlock(held.Entity);
                var staged = !original && readable && participates && !RowGoes(held!) && (insertedHere || info.IsChanged(held!.Entity, column));
                var row = new SubjectMiddleRow(info, new SpoKeyValue(rowKey));
                IReadOnlyList<object?>? storedRow = null;
                if (!insertedHere)
                {
                    if (plan is not null)
                    {
                        if (!plan.Rows.TryGetValue(row, out var request))
                        {
                            var writes = participates && (held!.Entity.SpoHasChanges || held.PendingDelete || held.PendingRestore);
                            request = (writes ? SpoLockMode.Exclusive : SpoLockMode.Shared, new(StringComparer.Ordinal));
                            plan.Rows.Add(row, request);
                        }
                        request.Columns.Add(info.Table.Columns[column].Name);
                        if (last)
                            return null; // No more rows to discover. The final key is read once, under the lock.
                    }
                    else if (sealing)
                    {
                        if (SubjectPlan?.LockedRows is not { } locked || !locked.TryGetValue(row, out storedRow))
                        {
                            // A preceding foreign key changed after discovery. Replan in a new transaction to preserve lock order.
                            throw RetrySubjectPath(new SpoSerializationException());
                        }
                        if (storedRow is null)
                        {
                            if (original || checkingRestriction)
                                return null;
                            throw MissingSubject();
                        }
                    }
                }
                if (staged)
                    key = read(entity!);
                else if (storedRow is not null)
                    key = storedRow[column];
                else
                {
                    // A three-hop path can need an unlocked look-ahead to find the following row before sorting the locks.
                    if (plan is null || !plan.Links.TryGetValue((row, column), out var stored))
                    {
                        stored = await QueryForeignKeyAsync(async, info, rowKey, info.Table.Columns[column].Name, ct, allCompanies: false);
                        plan?.Links.Add((row, column), stored);
                    }
                    if (!stored.Found)
                    {
                        if (plan is not null || checkingRestriction)
                            return null;
                        throw MissingSubject();
                    }
                    key = stored.Value;
                }
            }
            else if (readable)
                key = original ? info.OriginalValue(entity!, column) : read(entity!);
            else if (checkOwnReference)
                key = await ReadSubjectReferenceForUpdateAsync(async, tracked, column, path.Count > 1, ct);
            else
            {
                var first = (tracked, column, original);
                (bool Found, object? Value) stored;
                if (plan is not null)
                {
                    if (!plan.FirstKeys.TryGetValue(first, out stored))
                    {
                        stored = await QueryForeignKeyAsync(async, info, rowKey, info.Table.Columns[column].Name, ct, allCompanies: false);
                        plan.FirstKeys.Add(first, stored);
                    }
                }
                else if (sealing && hasMiddleRows)
                {
                    if (!SubjectPlan!.FirstKeys.TryGetValue(first, out stored))
                        throw new InvalidOperationException("The holder's stored reference was not included in this save's lock plan.");
                }
                else
                    stored = await QueryForeignKeyAsync(async, info, rowKey, info.Table.Columns[column].Name, ct, allCompanies: false);
                if (!stored.Found && plan is null && !original && !checkingRestriction)
                    throw MissingSubject();
                key = stored.Value;
            }

            if (checkOwnReference)
                CheckSubjectReferenceOnUpdate(tracked, column, key);
            if (key is null)
                return null;
            if (last)
                return (RootOf(target.Metadata), key, target.Table.CompanyColumn is not null);
            if (visited is not null && !visited.Add((RootOf(target.Metadata), BoundData.RowKeyText(key))))
                return null;
            map.TryGetValue((target.Identity, new SpoKeyValue(key)), out held);
            (info, rowKey) = (target, key);
        }
        return null;

        SpoObjectSpaceException MissingSubject() => new(SpoObjectSpaceException.SubjectMissing,
            CoreMessages.ObjectSpaceSubjectMissing(tracked.Info.Metadata.ClrName, member), tracked.Key);
    }
}
