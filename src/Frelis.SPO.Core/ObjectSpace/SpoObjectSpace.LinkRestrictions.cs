using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.PersonalData;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Schema;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Core.ObjectSpace;

// A hard delete removes the link rows of the deleted rows too (D-83). A link row of a restricted person's set must not go that way either
// (D-94, SPO1482), though the deleted object is not in the set and the link rows need not be loaded. Asked only while somebody is restricted.
internal sealed partial class SpoObjectSpace
{
    // The commit's hard deletes: one EXISTS per link table whose other end can be in a restricted person's set.
    private async ValueTask<(string EntityName, SpoWriteOperation Operation, Guid SubjectRootId)?> CheckRemovedLinksRestrictionAsync(
        bool async,
        Tracked[] targets,
        HashSet<SPOLiteObject>? linked,
        IReadOnlyDictionary<Guid, IReadOnlyList<object>> restrictedByRoot,
        CancellationToken ct)
    {
        Dictionary<EntityInfo, (List<object> Keys, SpoWriteOperation Operation)>? removals = null;
        foreach (var tracked in targets)
        {
            // The same objects whose link rows WriteLinksAsync deletes.
            if (WriteOperationOf(tracked, linked) is not { } operation || !tracked.PendingDelete || (tracked.Info.HasSoftDelete && !tracked.Purge))
                continue;
            removals ??= [];
            if (!removals.TryGetValue(tracked.Info, out var entry))
                removals[tracked.Info] = entry = ([], operation);
            entry.Keys.Add(tracked.Key.ValueAt(0));
        }
        if (removals is null)
            return null;

        var byLink = new Dictionary<SchemaLink, List<(EntityInfo Info, LinkEnd End)>>(ReferenceEqualityComparer.Instance);
        foreach (var info in removals.Keys)
            foreach (var association in info.Metadata.Associations)
                if (model.FindLink(info, association) is { } end)
                {
                    if (!byLink.TryGetValue(end.Link, out var ends))
                        byLink[end.Link] = ends = [];
                    ends.Add((info, end));
                }

        // A statement carries the restricted keys once per path too, so the deleted keys take what is left of the parameters.
        var perBatch = Dialect?.KeyListsAreArrays == true
            ? int.MaxValue
            : Math.Max(1, (model.MaxParameters - 16) / 2 - restrictedByRoot.Sum(static p => p.Value.Count));
        foreach (var (link, ends) in byLink)
        {
            foreach (var (info, end) in ends)
            {
                var other = end.OwnerColumn == link.FirstColumn ? link.Second : link.First;
                if (SubjectRestriction.InRestrictedSet(model, rowScope, end.ItemColumn, other, restrictedByRoot) is not { } set)
                    continue;
                var (keys, operation) = removals[info];
                for (var start = 0; start < keys.Count; start += Math.Min(perBatch, keys.Count))
                {
                    var deleted = new SpoKeyInPredicate([end.OwnerColumn], [.. keys.Skip(start).Take(perBatch).Select(static k => (IReadOnlyList<object>)[k])]);
                    if (await AnyLinkRowAsync(async, link, new SpoAndPredicate(deleted, set.Predicate), ct))
                        return (info.Metadata.ClrName, operation, set.FirstSubjectRootId);
                }
            }
        }
        return null;
    }

    // A bulk hard delete: its own link deletes, narrowed to the rows whose end is in a restricted person's set, asked before it runs.
    private async ValueTask CheckBulkLinkRestrictionsAsync(bool async, EntityInfo info, SpoWriteOperation operation, BulkCommand command, CancellationToken ct)
    {
        if (command.Before.Count == 0 || model.SubjectStateTable is null)
            return;
        var snapshot = await model.SubjectStateCache.GetAsync(async, model, connection, KeyTenant, ct);
        if (snapshot.Restricted.Count == 0 || (IsSystem && CurrentRestrictionOverrideReason is not null))
            return;

        var restrictedByRoot = SubjectRestriction.KeysByRoot(model, snapshot.Restricted);
        foreach (var statements in command.Before.GroupBy(static b => b.Table, (table, group) => (Table: table, Rows: group.Select(static b => Unscoped(b.Where)).ToList())))
        {
            var link = model.Links.First(l => ReferenceEquals(l.Table, statements.Table));
            var first = SubjectRestriction.InRestrictedSet(model, rowScope, link.FirstColumn, link.First, restrictedByRoot);
            var second = SubjectRestriction.InRestrictedSet(model, rowScope, link.SecondColumn, link.Second, restrictedByRoot);
            if ((first ?? second) is not { } found)
                continue;
            var inSet = first is { } one && second is { } two ? new SpoOrPredicate(one.Predicate, two.Predicate) : found.Predicate;
            var deleted = statements.Rows.Aggregate(static (a, b) => new SpoOrPredicate(a, b));
            if (!await AnyLinkRowAsync(async, link, new SpoAndPredicate(deleted, inSet), ct))
                continue;
            var subjectName = model.FindEntity(found.FirstSubjectRootId)?.Metadata.ClrName ?? found.FirstSubjectRootId.ToString("D");
            throw new SpoSubjectRestrictedException(info.Metadata.ClrName, operation, subjectName);
        }
    }

    // The key selection of a bulk link delete without the scope in front of it: the scope comes first once, on the query that asks.
    private static SpoPredicate Unscoped(SpoPredicate where) =>
        where is SpoAndPredicate { Left: SpoScopePredicate or SpoCompanyScopePredicate } and ? Unscoped(and.Right) : where;

    private async ValueTask<bool> AnyLinkRowAsync(bool async, SchemaLink link, SpoPredicate where, CancellationToken ct)
    {
        var query = new SpoQuery(link.Table, rowScope.Where(link.Table, where, filtered: false), [], null, null);
        Checkpoint(ct); // a statement boundary (D-81)
        trace?.Set(SpoTraceOperation.Query, link.Table.Name);
        return async ? await connection.AnyAsync(query, ct) : connection.Any(query);
    }
}
