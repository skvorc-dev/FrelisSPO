using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.PersonalData;
using Frelis.SPO.Core.Protection;
using Frelis.SPO.Core.Query;

namespace Frelis.SPO.Core.ObjectSpace;

// The write gate (D-88, card P1.F10.8): behind the sequential numbers and OnSavingServer, inside the transaction and before the first
// statement (D-78, D-123), every change of the commit is checked by the built-in write rules and by the registered gates. A denial is
// SpoAccessDeniedException; the caller rolls the transaction back and the objects keep their state, as after any failed commit.
internal sealed partial class SpoObjectSpace
{
    // Per class and operation: the evaluators of the query filters, for the checks in memory; built once per ObjectSpace.
    private Dictionary<(EntityInfo Info, SpoOperation Operation, SpoWriteOperation? ExactWrite), FilterEvaluator[]>? gateEvaluators;

    private SpoChangeEntry? changeEntry;

    /// <summary>
    /// The built-in write rules and the registered write gates for every object the commit inserts, updates, deletes, restores or purges.
    /// Without a gate, a query filter or company mode nothing runs and nothing is allocated.
    /// </summary>
    /// <remarks>
    /// The built-in rules come first, so a gate sees only changes the rules allow: an update or delete must match the query filter of its
    /// operation on the values the object was loaded with, and an update on its new values too (in memory); in company mode a new
    /// top-level row needs an active company and an owned row its owner's company; a reference the commit sets must point to a row the
    /// context can read through the registered query filters: a target this commit creates is evaluated in memory, existing targets are counted with one statement per target
    /// class. A system ObjectSpace skips public permission gates and the rules of the query filters, never company rules or internal gates that validate system-write invariants.
    /// </remarks>
    private async ValueTask CheckWritesAsync(bool async, ISpoTransaction transaction, CancellationToken ct)
    {
        // Card P1.F14.5: first of all, inside the transaction: the security package's knowledge of the context is checked against the stored version.
        if (GuardedContext is { } guard)
            await RecheckContextAsync(guard, async, ct);
        HashSet<SPOLiteObject>? linked = null;
        // Cards P1.F17.4a & P1.F17.4b: erased and restricted built-in rules run for every ObjectSpace including system ObjectSpaces, before any statement.
        if (model.SubjectStateTable is not null)
        {
            if (model.HasProtectedFields || model.HasProtectedContent)
                await CheckErasedSubjectsAsync(async, ct);
            linked = LinkedEnds();
            await CheckRestrictedSubjectsAsync(async, transaction, linked, ct);
        }
        var gates = IsSystem ? model.SystemWriteGates : model.WriteGates;
        var seam = IsSystem ? null : rowScope.Seam;
        if (gates.Count == 0 && seam is null && !model.CompanyMode && rowScope.Grants is null)
            return;

        // Existing reference targets, per target class: the distinct keys and the first change that refers to each.
        Dictionary<EntityInfo, Dictionary<SpoKeyValue, (Tracked Referrer, SpoWriteOperation Operation)>>? targets = null;
        linked ??= LinkedEnds();
        // Card P1.F14.7: space-aware write gates (the security package's gate) run ahead of RowFilter/FieldNotGranted so every security
        // denial carries its structured explanation, with each row's company resolved beforehand.
        var hasSpaceGate = false;
        for (var g = 0; g < gates.Count; g++)
            if (gates[g] is ISpoSpaceWriteGate)
            {
                hasSpaceGate = true;
                break;
            }
        if (hasSpaceGate)
        {
            var spaceEntry = changeEntry ??= new SpoChangeEntry(new SpoSavingContext(this, Context, ct));
            for (var i = 0; i < added.Count; i++)
                if (!added[i].SkipsDatabase)
                    await AskSpaceGatesAsync(async, gates, spaceEntry, added[i], SpoWriteOperation.Insert, ct);
            foreach (var tracked in WriteTargets(linked))
                if (WriteOperationOf(tracked, linked) is { } operation)
                {
                    await AskSpaceGatesAsync(async, gates, spaceEntry, tracked, operation, ct);
                    if (WritesOtherFields(tracked, operation, linked))
                        await AskSpaceGatesAsync(async, gates, spaceEntry, tracked, SpoWriteOperation.Update, ct);
                }
            spaceEntry.Clear();
        }
        for (var i = 0; i < added.Count; i++)
        {
            var tracked = added[i];
            if (!tracked.SkipsDatabase)
                targets = await CheckRulesAsync(async, tracked, SpoWriteOperation.Insert, linked, seam, targets, ct);
        }
        foreach (var tracked in WriteTargets(linked))
        {
            if (WriteOperationOf(tracked, linked) is { } operation)
                targets = await CheckRulesAsync(async, tracked, operation, linked, seam, targets, ct);
        }
        if (seam is not null && linkChanges is { Count: > 0 })
            targets = await CheckLinkRulesAsync(async, seam, targets, ct);
        if (targets is not null)
            foreach (var (target, keys) in targets)
                await CheckTargetsReadableAsync(async, target, keys, ct);

        if (gates.Count == 0)
            return;
        Checkpoint(ct);
        var entry = changeEntry ??= new SpoChangeEntry(new SpoSavingContext(this, Context, ct));
        try
        {
            for (var i = 0; i < added.Count; i++)
                if (!added[i].SkipsDatabase)
                    await AskGatesAsync(async, gates, entry, added[i], SpoWriteOperation.Insert, ct);
            foreach (var tracked in WriteTargets(linked))
                if (WriteOperationOf(tracked, linked) is { } operation)
                {
                    await AskGatesAsync(async, gates, entry, tracked, operation, ct);
                    if (operation == SpoWriteOperation.Delete && WritesOtherFields(tracked, operation, linked))
                        await AskGatesAsync(async, gates, entry, tracked, SpoWriteOperation.Update, ct);
                }
        }
        finally
        {
            entry.Clear();
        }
    }

    private async ValueTask RecheckContextAsync(ISpoContextAdmission guard, bool async, CancellationToken ct)
    {
        // A server hook's permissions (D-123): the guard reads and locks through this ObjectSpace, inside the commit's transaction.
        var outer = BeginUserCode(UserCode.Server, "security re-check");
        try
        {
            var rowLocks = connection is IRowLockConnection && model.Provider.Capabilities.Contains(SpoCapability.RowLocks);
            await guard.RecheckAsync(this, model, rowLocks, async, ct);
        }
        finally
        {
            EndUserCode(outer);
        }
    }

    // What the commit does to a saved object, or null when it writes nothing for it.
    // The objects a commit writes behind the new ones: those with something pending, and the ends of a many-to-many link, which set no
    // change bit (card P1.F6.A13).
    private Tracked[] WriteTargets(HashSet<SPOLiteObject>? linked)
    {
        var pending = PendingSnapshot();
        if (linked is null)
            return pending;
        var all = new List<Tracked>(pending);
        var seen = new HashSet<Tracked>(pending);
        foreach (var end in linked)
            if (TryTracked(end, out var tracked) && seen.Add(tracked))
                all.Add(tracked);
        all.Sort(static (a, b) => a.Order.CompareTo(b.Order));
        return [.. all];
    }

    private static SpoWriteOperation? WriteOperationOf(Tracked tracked, HashSet<SPOLiteObject>? linked)
    {
        if (tracked.IsNew || tracked.SkipsDatabase)
            return null;
        if (tracked.PendingDelete)
            return tracked.Purge && tracked.Info.HasSoftDelete ? SpoWriteOperation.Purge : SpoWriteOperation.Delete;
        if (tracked.PendingRestore)
            return SpoWriteOperation.Restore;
        return tracked.Entity.SpoHasChanges || linked?.Contains(tracked.Entity) == true ? SpoWriteOperation.Update : null;
    }

    // Card P1.F26.25: an added or removed many-to-many link changes both of its ends, though it sets no change bit and writes no row of
    // either; so a saved end is checked as an update. Only the links this commit writes count: an excluded end keeps its change.
    private HashSet<SPOLiteObject>? LinkedEnds()
    {
        if (linkChanges is not { Count: > 0 })
            return null;
        HashSet<SPOLiteObject>? ends = null;
        foreach (var change in linkChanges.All())
        {
            if (!TryTracked(change.First, out var first) || !TryTracked(change.Second, out var second) || first.SkipsDatabase || second.SkipsDatabase)
                continue;
            ends ??= new(ReferenceEqualityComparer.Instance);
            ends.Add(change.First);
            ends.Add(change.Second);
        }
        return ends;
    }

    // The company of the row as the commit writes it, and before: the same two values for the space-aware gate and for the public change entry.
    private async ValueTask<(Guid? Company, Guid? Original)> ResolveCompaniesAsync(bool async, Tracked tracked, SpoWriteOperation operation, CancellationToken ct)
    {
        var (entity, info) = (tracked.Entity, tracked.Info);
        Guid? companyId = null;
        Guid? originalCompanyId = null;
        if (!IsSystem && model.CompanyMode && info.Table.CompanyColumn is not null)
        {
            var resolved = await CompanyOfAsync(async, info, entity, 0, ct);
            if (operation == SpoWriteOperation.Insert)
                companyId = resolved;
            else
            {
                originalCompanyId = resolved;
                companyId = resolved;
                if (OwnerOf(info, entity) is { } owner && OwnerChanged(info, entity))
                {
                    var (ownerInfo, ownerEntity, ownerKey) = owner;
                    var ownersCompany = ownerEntity is not null
                        ? await CompanyOfAsync(async, ownerInfo, ownerEntity, 0, ct)
                        : await ReadCompanyAsync(async, ownerInfo, new SpoKeyValue(ownerKey!), null, ct); // Safe: OwnerOf gives the entity or its key
                    if (ownersCompany is { } moved)
                        companyId = moved;
                }
            }
        }
        return (companyId, originalCompanyId);
    }

    private async ValueTask AskSpaceGatesAsync(bool async, IReadOnlyList<ISpoWriteGate> gates, SpoChangeEntry entry, Tracked tracked,
        SpoWriteOperation operation, CancellationToken ct)
    {
        var (entity, info) = (tracked.Entity, tracked.Info);
        var (companyId, originalCompanyId) = await ResolveCompaniesAsync(async, tracked, operation, ct);
        entry.Reset(entity, info.Metadata, operation, info.ColumnProperties, info.Slots(entity),
            operation == SpoWriteOperation.Insert ? null : ChangedBeforeBlock(entity));
        entry.SetCompanies(companyId, originalCompanyId);
        var outer = BeginUserCode(UserCode.Server, "ISpoWriteGate.Check");
        try
        {
            for (var g = 0; g < gates.Count; g++)
            {
                if (gates[g] is not ISpoSpaceWriteGate spaceGate)
                    continue;
                var result = async
                    ? await spaceGate.CheckAsync(entry, Context, this, companyId, originalCompanyId, ct).ConfigureAwait(false)
                    : spaceGate.Check(entry, Context, this, companyId, originalCompanyId);
                if (!result.IsAllowed)
                    throw DeniedOnRow(tracked, operation, result.ReasonCode!, originalCompanyId ?? companyId, result.Explanation); // Safe: a denial always has a reason code
            }
        }
        finally
        {
            EndUserCode(outer);
        }
    }

    private async ValueTask AskGatesAsync(bool async, IReadOnlyList<ISpoWriteGate> gates, SpoChangeEntry entry, Tracked tracked, SpoWriteOperation operation,
        CancellationToken ct)
    {
        var (entity, info) = (tracked.Entity, tracked.Info);
        // Resolved before user code starts: it may read the database, and it must give the public gate what the space-aware gate gets.
        var (companyId, originalCompanyId) = await ResolveCompaniesAsync(async, tracked, operation, ct);
        entry.Reset(entity, info.Metadata, operation, info.ColumnProperties, info.Slots(entity),
            operation == SpoWriteOperation.Insert ? null : ChangedBeforeBlock(entity));
        entry.SetCompanies(companyId, originalCompanyId);
        var outer = BeginUserCode(UserCode.Server, "ISpoWriteGate.Check");
        try
        {
            for (var g = 0; g < gates.Count; g++)
            {
                if (gates[g] is ISpoSpaceWriteGate)
                    continue;
                var result = gates[g].Check(entry, Context);
                if (!result.IsAllowed)
                    throw DeniedOnRow(tracked, operation, result.ReasonCode!, originalCompanyId ?? companyId, result.Explanation); // Safe: a denial always has a reason code
            }
        }
        finally
        {
            EndUserCode(outer);
        }
    }

    private SpoAccessDeniedException DeniedOnRow(Tracked tracked, SpoWriteOperation operation, string reason,
        Guid? company = null, SpoDenialExplanation? explanation = null) =>
        new(tracked.Info.Metadata.ClrName, operation, reason, explanation)
        {
            RowCompany = company ?? (TryGetCompany(tracked.Entity, out var stored) ? (Guid)stored : null),
        };

    // A row denial may precede the save's normal company lookup. Resolve it only on an audited refusal.
    private async ValueTask<SpoAccessDeniedException> DeniedOnRowAsync(bool async, Tracked tracked, SpoWriteOperation operation,
        string reason, CancellationToken ct, Guid? company = null) =>
        DeniedOnRow(tracked, operation, reason, company ?? await CompanyOfRefusedRowAsync(async, tracked, ct));

    // If the lookup cannot establish the company, the denial stays visible only to the system audit.
    private async ValueTask<Guid?> CompanyOfRefusedRowAsync(bool async, Tracked tracked, CancellationToken ct)
    {
        if (tracked.Info.Table.CompanyColumn is null || model.AuditTable is null
            || model.ResolveAuditLevel(tracked.Info.Metadata) < SpoAuditLevel.Security)
            return null;
        try
        {
            return await CompanyOfAsync(async, tracked.Info, tracked.Entity, 0, ct);
        }
        catch (Exception failure)
        {
            model.Trace?.Error(SpoTraceEvent.CommandFailed, null, failure.GetType());
            return null;
        }
    }

    internal bool RestoreWritesOtherFields(SPOLiteObject entity) =>
        TryTracked(entity, out var tracked) && WritesOtherFields(tracked, SpoWriteOperation.Restore, LinkedEnds());

    // A soft delete or restore can write other changes in the same statement. Those changes also need update permission.
    private bool WritesOtherFields(Tracked tracked, SpoWriteOperation operation, HashSet<SPOLiteObject>? linked) =>
        (operation == SpoWriteOperation.Restore || (operation == SpoWriteOperation.Delete && tracked.Info.HasSoftDelete))
        && (tracked.Entity.SpoHasChanges || ChangedBeforeBlock(tracked.Entity) is not null || linked?.Contains(tracked.Entity) == true);

    private async ValueTask<Dictionary<EntityInfo, Dictionary<SpoKeyValue, (Tracked Referrer, SpoWriteOperation Operation)>>?> CheckRulesAsync(bool async,
        Tracked tracked, SpoWriteOperation operation, HashSet<SPOLiteObject>? linked, QueryFilterSeam? seam,
        Dictionary<EntityInfo, Dictionary<SpoKeyValue, (Tracked Referrer, SpoWriteOperation Operation)>>? targets, CancellationToken ct)
    {
        var (entity, info) = (tracked.Entity, tracked.Info);
        var writesOtherFields = WritesOtherFields(tracked, operation, linked);

        // The query filter of the operation, on the old values; an update (or a soft delete that changes fields, card P1.F14.17)
        // also on the new ones (a row may not move out of reach).
        if (seam is not null && operation != SpoWriteOperation.Insert)
        {
            var filtered = operation is SpoWriteOperation.Delete or SpoWriteOperation.Purge ? SpoOperation.Delete : SpoOperation.Update;
            var exactWrite = operation is SpoWriteOperation.Restore or SpoWriteOperation.Purge ? operation : (SpoWriteOperation?)null;
            var evaluators = Evaluators(seam, info, filtered, exactWrite);
            // Card P1.F14.6: a filter by company groups reads the row's company; a saved row's is read here once, so the checks below find it known.
            if (info.Table.CompanyColumn is not null && Array.Exists(evaluators, static e => e.ReadsCompany))
                await CompanyOfAsync(async, info, entity, 0, ct);
            foreach (var evaluator in evaluators)
                if (!evaluator.Matches(entity, Context, original: true, GateCompany(evaluator, tracked))
                    || (filtered == SpoOperation.Update && !MatchesAsWritten(evaluator, tracked, insert: false)))
                    throw await DeniedOnRowAsync(async, tracked, operation, SpoAccessDeniedException.RowFilter, ct);
            if (writesOtherFields)
            {
                var updateEvaluators = Evaluators(seam, info, SpoOperation.Update);
                if (info.Table.CompanyColumn is not null && Array.Exists(updateEvaluators, static e => e.ReadsCompany))
                    await CompanyOfAsync(async, info, entity, 0, ct);
                foreach (var evaluator in updateEvaluators)
                    if (!evaluator.Matches(entity, Context, original: true, GateCompany(evaluator, tracked))
                        || !MatchesAsWritten(evaluator, tracked, insert: false))
                        throw await DeniedOnRowAsync(async, tracked, operation, SpoAccessDeniedException.RowFilter, ct);
            }
        }

        // Field access (card P1.F10.9): a field the context may not write is not written, whether the code set it on a new object or
        // changed it on a saved one; setting a field loaded without its value counts as a write too. A soft delete updates the row and may
        // carry the changed fields (card P1.F26.28), so it is checked like an update; a purge or a hard delete writes no field (card P1.F26.30).
        if ((operation != SpoWriteOperation.Purge && (operation != SpoWriteOperation.Delete || info.HasSoftDelete)) && rowScope.Grants?.Of(info) is { } answer)
        {
            var slots = info.Slots(entity);
            var earlier = operation == SpoWriteOperation.Insert ? null : ChangedBeforeBlock(entity);
            for (var column = 0; column < answer.WriteDenied.Length; column++)
                if (answer.WriteDenied[column] && slots[column] is var slot and >= 0 && (entity.SpoIsChanged(slot) || earlier?.IsChanged(slot) == true))
                    throw await DeniedOnRowAsync(async, tracked, operation, SpoAccessDeniedException.FieldNotGranted, ct);
        }

        if (operation == SpoWriteOperation.Purge || (operation == SpoWriteOperation.Delete && !writesOtherFields))
            return targets;

        if (model.CompanyMode && info.Table.CompanyColumn is not null)
            await CheckCompanyAsync(async, tracked, operation, ct);

        if (seam is null)
            return targets;

        // The references this change sets or reactivates: every non-null one of an insert or restore (card P1.F14.17), the changed ones of an update or soft delete.
        object?[]? values = null;
        foreach (var association in info.Metadata.Associations)
        {
            // A reference to a class of a hierarchy reaches the rows of the classes below it, whose read filters count too.
            if (association.Kind != AssociationKind.Reference || model.FindEntity(association.TargetClrType) is not { } target
                || model.ClassesOf(target).All(c => seam.Filters(c, SpoOperation.Read).Count == 0))
                continue;
            var columns = association.ForeignKeyFieldNumbers;
            var changed = operation is SpoWriteOperation.Insert or SpoWriteOperation.Restore;
            var key = new object[columns.Count];
            var complete = true;
            for (var c = 0; c < columns.Count; c++)
            {
                var column = info.FindColumnByNumber(columns[c]);
                if (column < 0 || (values ??= info.ReadValues(entity))[column] is not { } value)
                {
                    complete = false;
                    break;
                }
                key[c] = value;
                changed |= info.IsChanged(entity, column);
            }
            if (!complete || !changed)
                continue;
            var targetKey = new SpoKeyValue(key);
            // A generated-key target created in this commit has no Id yet, so the reference's key (0) finds no record: its held object does.
            Tracked? known = null;
            if (model.FindEntity(association.TargetClrType) is { Metadata.KeyGeneratedByDatabase: true } && HeldTarget(association, entity) is { } held
                && IsKeyPending(held))
                TryRecord(InfoFor(held.GetType()), held, out known);
            if ((known is { IsNew: true }) || (map.TryGetValue((target.Identity, targetKey), out known) && known.IsNew))
            {
                // Created in this commit: no row yet, so the read filter is evaluated in memory, those of the object's own class (with
                // the classes above it), as a saved row of that class is read through them.
                foreach (var evaluator in Evaluators(seam, known.Info, SpoOperation.Read))
                    if (!MatchesAsWritten(evaluator, known, insert: true))
                        throw await DeniedOnRowAsync(async, tracked, operation, SpoAccessDeniedException.ReferenceNotReadable, ct);
                continue;
            }
            targets ??= [];
            if (!targets.TryGetValue(target, out var keys))
                targets[target] = keys = [];
            keys.TryAdd(targetKey, (tracked, operation));
        }
        return targets;
    }

    // Card P1.F10.11b: a link row of a many-to-many association refers to both of its ends, so an added link is a reference the commit
    // sets, and both ends must be readable through the query filters like any other reference. A removed link sets no reference.
    private async ValueTask<Dictionary<EntityInfo, Dictionary<SpoKeyValue, (Tracked Referrer, SpoWriteOperation Operation)>>?> CheckLinkRulesAsync(
        bool async, QueryFilterSeam seam, Dictionary<EntityInfo, Dictionary<SpoKeyValue, (Tracked Referrer, SpoWriteOperation Operation)>>? targets,
        CancellationToken ct)
    {
        foreach (var change in linkChanges!.All())
        {
            if (!change.Added || !TryTracked(change.First, out var first) || !TryTracked(change.Second, out var second) || first.SkipsDatabase || second.SkipsDatabase)
                continue;
            foreach (var (end, other) in new[] { (first, second), (second, first) })
            {
                var target = end.Info;
                if (seam.Filters(target, SpoOperation.Read).Count == 0)
                    continue;
                if (end.IsNew)
                {
                    foreach (var evaluator in Evaluators(seam, target, SpoOperation.Read))
                        if (!MatchesAsWritten(evaluator, end, insert: true))
                            throw await DeniedOnRowAsync(async, other, SpoWriteOperation.Update, SpoAccessDeniedException.ReferenceNotReadable, ct);
                    continue;
                }
                targets ??= [];
                if (!targets.TryGetValue(target, out var keys))
                    targets[target] = keys = [];
                keys.TryAdd(end.Key, (other, SpoWriteOperation.Update));
            }
        }
        return targets;
    }

    // Company mode (card P1.F10.5): a new top-level row goes into an active company; an owned row has its owner's company.
    private async ValueTask CheckCompanyAsync(bool async, Tracked tracked, SpoWriteOperation operation, CancellationToken ct)
    {
        var (entity, info) = (tracked.Entity, tracked.Info);
        var owner = OwnerOf(info, entity);
        if (owner is null)
        {
            // A system ObjectSpace has no active companies; its rules are card P1.F10.10.
            if (operation == SpoWriteOperation.Insert && !IsSystem && await CompanyOfAsync(async, info, entity, 0, ct) is { } company && !rowScope.IsActive(company))
                throw DeniedOnRow(tracked, operation, SpoAccessDeniedException.Company, company);
            return;
        }
        // A new owned row takes its owner's company; a saved one keeps its own, so a changed owner must be of the same company.
        if (operation == SpoWriteOperation.Insert || !OwnerChanged(info, entity))
            return;
        var (ownerInfo, ownerEntity, ownerKey) = owner.Value;
        var own = await CompanyOfAsync(async, info, entity, 0, ct);
        var owners = ownerEntity is not null
            ? await CompanyOfAsync(async, ownerInfo, ownerEntity, 0, ct)
            : await ReadCompanyAsync(async, ownerInfo, new SpoKeyValue(ownerKey!), null, ct); // Safe: OwnerOf gives the entity or its key
        if (own is { } a && owners is { } b && a != b)
            throw DeniedOnRow(tracked, operation, SpoAccessDeniedException.Company, own);
    }

    // Whether the foreign key of an aggregated owner reference changed since load or the last commit.
    private bool OwnerChanged(EntityInfo info, SPOLiteObject entity)
    {
        foreach (var association in info.Metadata.Associations)
        {
            if (association.Kind != AssociationKind.Reference || association.ForeignKeyFieldNumbers.Count != 1)
                continue;
            var column = info.FindColumnByNumber(association.ForeignKeyFieldNumbers[0]);
            if (column >= 0 && info.IsChanged(entity, column))
                return true;
        }
        return false;
    }

    /// <summary>
    /// One statement per target class: the existing rows the commit's references point to are counted through the read pipeline (tenant,
    /// companies, query filters), without the target's global filters, which do not restrict writes (D-128). Fewer than the distinct keys means a target the context cannot read; only then a second
    /// statement finds which one, to name the change that refers to it.
    /// </summary>
    private async ValueTask CheckTargetsReadableAsync(bool async, EntityInfo target, Dictionary<SpoKeyValue, (Tracked Referrer, SpoWriteOperation Operation)> keys,
        CancellationToken ct)
    {
        var columns = new string[target.KeyColumns.Count];
        for (var c = 0; c < columns.Length; c++)
            columns[c] = target.Table.Columns[target.KeyColumns[c]].Name;
        var list = new List<IReadOnlyList<object>>(keys.Count);
        foreach (var key in keys.Keys)
            list.Add(key.Values);
        var query = new SpoQuery(target.Table, new SpoKeyInPredicate(columns, list), [], null, null);
        var scope = target.GlobalFilters.Count == 0 ? rowScope : rowScope.Ignoring(target, target.GlobalFilters.Select(static g => g.Name));
        Checkpoint(ct); // a statement boundary (D-81)
        TraceAs(SpoTraceOperation.Query, target);
        var visible = async ? await connection.CountAsync(scope.Query(query), ct) : connection.Count(scope.Query(query));
        if (visible >= keys.Count)
            return;

        // The error path only: which target is not readable.
        TraceAs(SpoTraceOperation.Query, target);
        var rows = async
            ? await connection.QueryAsync(scope.Query(query with { Columns = columns }), ct)
            : connection.Query(scope.Query(query with { Columns = columns }));
        var found = new HashSet<SpoKeyValue>(rows.Select(static r => new SpoKeyValue([.. r.Select(static v => v!)])));
        foreach (var (key, referrer) in keys)
            if (!found.Contains(key))
                throw await DeniedOnRowAsync(async, referrer.Referrer, referrer.Operation, SpoAccessDeniedException.ReferenceNotReadable, ct);
        // Counted fewer but found all: a key matched twice in type only; refuse rather than pass.
        var first = keys.Values.First();
        throw await DeniedOnRowAsync(async, first.Referrer, first.Operation, SpoAccessDeniedException.ReferenceNotReadable, ct);
    }

    /// <summary>
    /// Whether the current values of <paramref name="tracked"/> match, with <c>CreatedBy</c> and <c>ModifiedBy</c> as the commit will write
    /// them: it stamps them at the statement, behind the gate, so a filter "created by the current user" sees the row as it will be stored.
    /// The values are put back behind the evaluation; they are system writes, which set no change bit (D-106).
    /// </summary>
    private bool MatchesAsWritten(FilterEvaluator evaluator, Tracked tracked, bool insert)
    {
        var (entity, info) = (tracked.Entity, tracked.Info);
        var company = GateCompany(evaluator, tracked);
        if (!entity.SpoHasSystemFields || (info.CreatedByColumn < 0 && info.ModifiedByColumn < 0))
            return evaluator.Matches(entity, Context, company: company);
        var (createdBy, modifiedBy) = (entity.SystemCreatedBy, entity.SystemModifiedBy);
        var (createdById, modifiedById) = (entity.SystemCreatedById, entity.SystemModifiedById);
        var counting = entity.SpoPauseVersions(); // the values are taken back below: no write for a child ObjectSpace (card P1.F5b.2a)
        try
        {
            StampActorIdsForGate(info, entity, insert);
            // The same choices as the insert and the update make.
            if (insert && info.CreatedByColumn >= 0 && !(info.KeepsSuppliedAuditTimes && createdBy is not null))
                entity.SystemCreatedBy = Context.UserId;
            if (info.ModifiedByColumn >= 0 && (insert
                    ? !(info.KeepsSuppliedAuditTimes && modifiedBy is not null)
                    : !KeepsSupplied(info, entity, info.ModifiedByColumn, modifiedBy is not null)))
                entity.SystemModifiedBy = Context.UserId;
            return evaluator.Matches(entity, Context, company: company);
        }
        finally
        {
            (entity.SystemCreatedBy, entity.SystemModifiedBy) = (createdBy, modifiedBy);
            (entity.SystemCreatedById, entity.SystemModifiedById) = (createdById, modifiedById);
            entity.SpoResumeVersions(counting);
        }
    }

    // Card P1.F14.6: the company of the object for a filter that names it, as this ObjectSpace knows it (a new row: its owner's or the current one).
    // A saved row's company was read before (CheckRulesAsync), so this completes without a statement; it is null when the row is not visible.
    private Guid? GateCompany(FilterEvaluator evaluator, Tracked tracked) =>
        evaluator.ReadsCompany && tracked.Info.Table.CompanyColumn is not null
            ? CompanyOfAsync(false, tracked.Info, tracked.Entity, 0, default).GetAwaiter().GetResult()
            : null;

    private FilterEvaluator[] Evaluators(QueryFilterSeam seam, EntityInfo info, SpoOperation operation, SpoWriteOperation? exactWrite = null)
    {
        gateEvaluators ??= [];
        if (!gateEvaluators.TryGetValue((info, operation, exactWrite), out var evaluators))
        {
            var filters = seam.Filters(info, operation, exactWrite);
            evaluators = new FilterEvaluator[filters.Count];
            for (var i = 0; i < evaluators.Length; i++)
            {
                // Card P1.F18.11: the gate judges one object in memory; the children of a collection are not known to it, so a write filter
                // with a condition over children is refused (SPO1013), never decided on whatever happens to be loaded.
                if (FilterEvaluator.CollectionOf(filters[i]) is { } collection)
                    throw SpoQueryNotSupportedException.ForOperator(collection);
                evaluators[i] = FilterEvaluator.Create(filters[i], info, model.FindEntity);
            }
            gateEvaluators[(info, operation, exactWrite)] = evaluators;
        }
        return evaluators;
    }

    /// <summary>Evaluates <paramref name="filter"/> on <paramref name="entity"/> as the commit will write it (with audit "by" columns stamped temporarily), for <see cref="ISpoSpaceWriteGate"/> (card P1.F14.7).</summary>
    internal bool EvaluateFilterAsWritten(SpoFilter filter, SPOLiteObject entity, bool insert, Guid? company)
    {
        if (FilterEvaluator.CollectionOf(filter) is { } collection)
            throw SpoQueryNotSupportedException.ForOperator(collection);
        var tracked = TrackedOf(entity);
        var evaluator = FilterEvaluator.Create(filter, tracked.Info, model.FindEntity);
        if (!entity.SpoHasSystemFields || (tracked.Info.CreatedByColumn < 0 && tracked.Info.ModifiedByColumn < 0))
            return evaluator.Matches(entity, Context, original: false, company: company);
        var (createdBy, modifiedBy) = (entity.SystemCreatedBy, entity.SystemModifiedBy);
        var (createdById, modifiedById) = (entity.SystemCreatedById, entity.SystemModifiedById);
        var counting = entity.SpoPauseVersions();
        try
        {
            StampActorIdsForGate(tracked.Info, entity, insert);
            if (insert && tracked.Info.CreatedByColumn >= 0 && !(tracked.Info.KeepsSuppliedAuditTimes && createdBy is not null))
                entity.SystemCreatedBy = Context.UserId;
            if (tracked.Info.ModifiedByColumn >= 0 && (insert
                    ? !(tracked.Info.KeepsSuppliedAuditTimes && modifiedBy is not null)
                    : !KeepsSupplied(tracked.Info, entity, tracked.Info.ModifiedByColumn, modifiedBy is not null)))
                entity.SystemModifiedBy = Context.UserId;
            return evaluator.Matches(entity, Context, original: false, company: company);
        }
        finally
        {
            (entity.SystemCreatedBy, entity.SystemModifiedBy) = (createdBy, modifiedBy);
            (entity.SystemCreatedById, entity.SystemModifiedById) = (createdById, modifiedById);
            entity.SpoResumeVersions(counting);
        }
    }

    // Card P1.F17.4a: erased is final — a commit that writes a personal, non-retained field of a row in an erased person's set
    // fails with SpoSubjectErasedException (SPO1481) before SealProtectedAsync and before any write statement.
    private async ValueTask CheckErasedSubjectsAsync(bool async, CancellationToken ct)
    {
        List<SubjectWrite>? candidates = null;
        foreach (var tracked in ProtectedWrites())
        {
            var (info, entity) = (tracked.Info, tracked.Entity);
            var slots = info.Slots(entity);
            var earlier = tracked.IsNew ? null : ChangedBeforeBlock(entity);
            foreach (var column in info.Protected)
            {
                if (!column.Protection.IsPersonalData || column.Protection.Retain)
                    continue;
                var slot = slots[column.Column];
                if (slot < 0)
                    continue;
                var unread = !tracked.IsNew && !entity.SpoIsChanged(slot) && IsUnread(entity, slot);
                var writesPersonal = tracked.IsNew
                    ? column.Property.GetValue!(entity) is not null
                    : entity.SpoIsChanged(slot)
                      || earlier?.IsChanged(slot) == true
                      || (SubjectMoved(tracked, column) && !IsErasedColumn(entity, column.Column) && (unread || column.Property.GetValue!(entity) is not null));
                if (writesPersonal)
                {
                    var seals = entity.SpoIsChanged(slot) || tracked.IsNew || SubjectMoved(tracked, column) && !IsErasedColumn(entity, column.Column);
                    seals &= unread || column.Property.GetValue!(entity) is not null;
                    (candidates ??= []).Add(new(tracked, column.Property.ClrName, column.SubjectPath,
                        unread && earlier?.IsChanged(slot) != true ? column : null, seals));
                }
            }
        }
        if (SealingFiles is { } files)
            foreach (var (_, _, _, owner, property) in files)
                if (property.Protection.IsPersonalData && !property.Protection.Retain)
                    (candidates ??= []).Add(new(owner, property.Association.Name, property.SubjectPath, null, Seals: true));
        // A file follows its row to the new person, whatever else is written.
        if (model.HasProtectedContent)
            foreach (var tracked in PendingSnapshot())
                if (tracked is { Excluded: false, Forgotten: false, SkipsDatabase: false } && !(tracked.PendingDelete && (!tracked.Info.HasSoftDelete || tracked.Purge))
                    && MovedFilesOf(tracked) is { } moved)
                    foreach (var file in moved)
                        if (tracked.Info.FindColumnByNumber(file.Association.ForeignKeyFieldNumbers[0]) is var column and >= 0
                            && (IsUnread(tracked.Entity, tracked.Info.Slots(tracked.Entity)[column]) || CurrentReference(tracked, column) is not null))
                            (candidates ??= []).Add(new(tracked, file.Association.Name, file.SubjectPath, null, Seals: true));
        await LockSubjectPathsAsync(async, candidates, ct);
        if (candidates is null)
            return;

        var snapshot = await model.SubjectStateCache.GetAsync(async, model, connection, KeyTenant, ct);
        if (snapshot.Erased.Count == 0)
            return;

        var erasedSet = new HashSet<(Guid EntityId, string SubjectKey)>(snapshot.Erased.Count);
        foreach (var row in snapshot.Erased)
            erasedSet.Add((row.EntityId, row.SubjectKey));

        foreach (var (owner, member, path, unread, seals) in candidates)
        {
            var planned = path is { Count: > 1 } && SubjectPlan?.Paths.Contains(new(owner, path, Original: false)) == true;
            var subject = await SubjectOfAsync(async, owner, path, member, ct, sealing: seals || planned);
            if (subject is null)
                continue;
            var rootId = subject.Value.Class.Value;
            var keyText = BoundData.RowKeyText(subject.Value.Key);
            if (erasedSet.Contains((rootId, keyText)))
            {
                // A value the object does not hold is moved with the row only when there is one.
                if (unread is not null && (await ReadStoredValuesAsync(async, owner, [unread], ct))[0] is null)
                    continue;
                var subjectName = model.FindEntity(rootId)?.Metadata.ClrName ?? rootId.ToString("D");
                throw new SpoSubjectErasedException(owner.Info.Metadata.ClrName, member, subjectName);
            }
        }
    }

    // Card P1.F17.4b: processing restriction built-in rule — inside the commit transaction, before any write statement.
    // Zero extra statements when the tenant's state_version cache shows no restricted subjects; otherwise one EXISTS per changed type
    // plus in-memory checks for new rows and moved references. Applies to system ObjectSpaces too unless OverrideRestriction is active.
    private async ValueTask CheckRestrictedSubjectsAsync(bool async, ISpoTransaction transaction, HashSet<SPOLiteObject>? linked, CancellationToken ct)
    {
        var snapshot = await model.SubjectStateCache.GetAsync(async, model, connection, KeyTenant, ct);
        if (snapshot.Restricted.Count == 0)
            return;

        // Group restricted keys by subject root entity (both parsed values for SQL IN parameters and canonical text for in-memory checks).
        var restrictedKeysByRoot = new Dictionary<Guid, IReadOnlyList<object>>();
        var restrictedTextByRoot = new Dictionary<Guid, HashSet<string>>();
        var tempLists = new Dictionary<Guid, List<object>>();
        foreach (var row in snapshot.Restricted)
        {
            if (!restrictedTextByRoot.TryGetValue(row.EntityId, out var textSet))
                restrictedTextByRoot[row.EntityId] = textSet = new HashSet<string>(StringComparer.Ordinal);
            textSet.Add(row.SubjectKey);

            if (model.FindEntity(row.EntityId) is { } subjectInfo
                && SubjectRestriction.ParseSubjectKey(subjectInfo, row.SubjectKey) is { } parsedKey)
            {
                if (!tempLists.TryGetValue(row.EntityId, out var list))
                    tempLists[row.EntityId] = list = [];
                list.Add(parsedKey);
            }
        }
        foreach (var (rootId, list) in tempLists)
            restrictedKeysByRoot[rootId] = list;

        (string EntityName, SpoWriteOperation Operation, Guid SubjectRootId)? hit = null;

        // 1. In-memory check for new rows (not in DB yet) and updates that move a reference into a restricted subject's set.
        for (var i = 0; i < added.Count && hit is null; i++)
        {
            var tracked = added[i];
            if (!tracked.SkipsDatabase)
                hit = await CheckTrackedRestrictionInMemoryAsync(async, tracked, SpoWriteOperation.Insert, restrictedTextByRoot, ct);
        }

        // 2. Group existing changed rows (updates, deletes, restores, link ends) by EntityInfo for one EXISTS per changed type.
        Dictionary<EntityInfo, (List<object> Keys, SpoWriteOperation FirstOperation)>? existingByType = null;
        var targets = WriteTargets(linked);
        foreach (var tracked in targets)
        {
            if (WriteOperationOf(tracked, linked) is not { } operation)
                continue;
            if (hit is null && (operation is SpoWriteOperation.Update or SpoWriteOperation.Restore || tracked.Entity is Frelis.SPO.Abstractions.Files.SpoFileBase))
                hit = await CheckTrackedRestrictionInMemoryAsync(async, tracked, operation, restrictedTextByRoot, ct);
            if (hit is not null)
                break;
            if (tracked.Info.KeyColumns.Count == 1 && tracked.Key.ValueAt(0) is { } rowKey)
            {
                existingByType ??= [];
                if (!existingByType.TryGetValue(tracked.Info, out var entry))
                    existingByType[tracked.Info] = entry = ([], operation);
                entry.Keys.Add(rowKey);
            }
            if (tracked.Entity is Frelis.SPO.Abstractions.Files.SpoFileBase ownedFile
                && ownedFile.OwnerType != Guid.Empty && !string.IsNullOrEmpty(ownedFile.OwnerId)
                && !Files.FileOwnership.IsFile(new EntityId(ownedFile.OwnerType))
                && model.FindEntity(ownedFile.OwnerType) is { } ownerInfo
                && SubjectRestriction.ParseSubjectKey(ownerInfo, ownedFile.OwnerId) is { } ownerKey)
            {
                existingByType ??= [];
                if (!existingByType.TryGetValue(ownerInfo, out var ownerEntry))
                    existingByType[ownerInfo] = ownerEntry = ([], operation);
                ownerEntry.Keys.Add(ownerKey);
            }
        }

        // 3. One EXISTS statement per changed type against stored rows.
        if (hit is null && existingByType is not null)
        {
            foreach (var (holder, (keys, firstOp)) in existingByType)
            {
                var built = SubjectRestriction.BuildExistsQuery(model, rowScope, holder, keys, restrictedKeysByRoot);
                if (built is null)
                    continue;
                Checkpoint(ct);
                TraceAs(SpoTraceOperation.Query, holder);
                var exists = async
                    ? await connection.AnyAsync(built.Value.Query, ct)
                    : connection.Any(built.Value.Query);
                if (exists)
                {
                    var root = await MatchingSubjectRootAsync(async, restrictedKeysByRoot, built.Value.FirstSubjectRootId,
                        one => SubjectRestriction.BuildExistsQuery(model, rowScope, holder, keys, one)?.Query, ct);
                    hit = (holder.Metadata.ClrName, firstOp, root);
                    break;
                }
            }
        }

        // 4. The link rows a hard delete takes with it: their other end may be in a restricted subject's set (SpoObjectSpace.LinkRestrictions.cs).
        if (hit is null && model.Links.Count > 0)
            hit = await CheckRemovedLinksRestrictionAsync(async, targets, linked, restrictedKeysByRoot, ct);

        if (hit is null)
            return;

        var subjectName = model.FindEntity(hit.Value.SubjectRootId)?.Metadata.ClrName ?? hit.Value.SubjectRootId.ToString("D");
        if (IsSystem && CurrentRestrictionOverrideReason is { } overrideReason)
        {
            await Core.Audit.AuditWriter.WriteAdminEntryAsync(
                async,
                model,
                connection,
                transaction,
                Context,
                SystemReason,
                SpoAuditKind.PrivacyRestrict,
                hit.Value.SubjectRootId,
                subjectName,
                null, // A restriction override can cover several subjects; no single subject key was identified.
                $"override: {overrideReason}",
                ct);
            return;
        }

        throw new SpoSubjectRestrictedException(hit.Value.EntityName, hit.Value.Operation, subjectName);
    }

    private async ValueTask<(string EntityName, SpoWriteOperation Operation, Guid SubjectRootId)?> CheckTrackedRestrictionInMemoryAsync(
        bool async,
        Tracked tracked,
        SpoWriteOperation operation,
        Dictionary<Guid, HashSet<string>> restrictedTextByRoot,
        CancellationToken ct)
    {
        var (info, entity) = (tracked.Info, tracked.Entity);
        var holderRootId = RootOf(info.Metadata).Value;

        if (restrictedTextByRoot.TryGetValue(holderRootId, out var directKeys)
            && info.KeyColumns.Count == 1
            && tracked.Key.ValueAt(0) is { } ownKey
            && directKeys.Contains(BoundData.RowKeyText(ownKey)))
            return (info.Metadata.ClrName, operation, holderRootId);

        if (entity is Frelis.SPO.Abstractions.Files.SpoFileBase ownedFile
            && ownedFile.OwnerType != Guid.Empty && !string.IsNullOrEmpty(ownedFile.OwnerId)
            && restrictedTextByRoot.TryGetValue(ownedFile.OwnerType, out var ownerKeys)
            && ownerKeys.Contains(ownedFile.OwnerId))
            return (info.Metadata.ClrName, operation, ownedFile.OwnerType);

        foreach (var (subjectRootId, keys) in restrictedTextByRoot)
        {
            foreach (var entry in model.SubjectPaths.MembershipOf(new EntityId(subjectRootId)))
            {
                var entryRootId = RootOf(entry.Holder.Metadata).Value;
                if (entryRootId != holderRootId)
                    continue;
                var resolved = await ResolvePathSubjectKeyAsync(async, info, entity, entry.Path, ct);
                if (resolved is not null && keys.Contains(BoundData.RowKeyText(resolved)))
                    return (info.Metadata.ClrName, operation, subjectRootId);
            }
        }
        return null;
    }

    private async ValueTask<object?> ResolvePathSubjectKeyAsync(
        bool async,
        EntityInfo startInfo,
        SPOLiteObject startEntity,
        IReadOnlyList<int> path,
        CancellationToken ct)
    {
        var info = startInfo;
        var entity = startEntity;
        for (var hop = 0; hop < path.Count; hop++)
        {
            var number = path[hop];
            var association = info.Metadata.Associations.FirstOrDefault(a => a.Kind == AssociationKind.Reference
                && a.ForeignKeyFieldNumbers.Count == 1
                && a.ForeignKeyFieldNumbers[0] == number);
            var property = info.Metadata.Properties.FirstOrDefault(p => p.Number == number);
            if (association is null || property?.GetValue is not { } read || model.FindEntity(association.TargetClrType) is not { } target)
                return null;
            if (read(entity) is not { } key)
                return null;
            if (hop == path.Count - 1)
                return key;
            var next = map.TryGetValue((target.Identity, new SpoKeyValue(key)), out var held)
                ? held.Entity
                : await ReadByKeyAsync(async, target, new SpoKeyValue(key), ct);
            if (next is null)
                return null;
            (info, entity) = (target, next);
        }
        return null;
    }
}
