using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;

namespace Frelis.SPO.Core.ObjectSpace;

// The guard in front of a real delete (D-83, card P1.F5c.7): a row that goes for good (a class without soft delete, or a purge)
// must not be referred to any more. First the tracked objects are asked, before anything is written; then, in front of the row's
// DELETE, the database is asked with one statement over every association that refers to the class. A hit is a readable error
// that names the referring classes and some keys; the foreign key stays the protection against a concurrent insert.
// The query filters of the data layer (card P1.F10.7) do not narrow the check, which needs every referrer, but the keys it names are
// only of referrers the context can read; the rest are counted.
internal sealed partial class SpoObjectSpace
{
    private const int ReferrerKeysShown = 5;

    private static bool RowGoes(Tracked tracked) =>
        !tracked.IsNew && !tracked.SkipsDatabase && !tracked.Forgotten && tracked.PendingDelete && (!tracked.Info.HasSoftDelete || tracked.Purge);

    /// <summary>
    /// In memory, before the transaction: a tracked object that keeps its row and refers to an object whose row goes. A referrer
    /// whose own row goes in this commit does not count: its statement comes first.
    /// </summary>
    private void GuardReferencedInMemory()
    {
        GuardDeletedNewTargets();
        Dictionary<(string Entity, SpoKeyValue Key), Tracked>? guarded = null;
        foreach (var tracked in PendingSnapshot())
            if (RowGoes(tracked) && model.ReferrersOf(tracked.Info).Count > 0)
                (guarded ??= [])[(tracked.Info.Identity, tracked.Key)] = tracked; // the identity ReferencesOf names: a hierarchy's root (D-84)
        if (guarded is null)
            return;

        Tracked? first = null;
        Dictionary<string, List<SpoKeyValue>>? found = null;
        foreach (var tracked in map.Values)
        {
            if (tracked.SkipsDatabase || tracked.Forgotten || RowGoes(tracked) || !HasReferences(tracked))
                continue;
            foreach (var (entity, key) in ReferencesOf(tracked))
            {
                if (!guarded.TryGetValue((entity, key), out var target) || ReferenceEquals(target, tracked)
                    || !model.ReferrersOf(target.Info).Any(r => Carries(tracked.Info, r.Reference) && Equals(r.Property.GetValue!(tracked.Entity), key.ValueAt(0))))
                    continue;
                // One error names one object: the first that is hit, with every class that refers to it.
                first ??= target;
                if (!ReferenceEquals(first, target))
                    continue;
                found ??= new(StringComparer.Ordinal);
                if (!found.TryGetValue(tracked.Info.Metadata.ClrName, out var keys))
                    found[tracked.Info.Metadata.ClrName] = keys = [];
                if (keys.Count < ReferrerKeysShown && !keys.Contains(tracked.Key))
                    keys.Add(tracked.Key);
            }
        }
        if (first is not null)
            throw new SpoReferencedObjectException(first.Info.Metadata.ClrName, first.Key, first.Entity,
                [.. found!.Select(static pair => new SpoReferringClass(pair.Key, pair.Value))]); // Safe: found is set with first.
    }

    // A new object that was deleted again has no row and will never get one, so a reference that still holds it would store a key of
    // nothing: a foreign-key failure, or a dangling key where the database declares no constraint. It is refused like a delete of a
    // referred row. Database-generated keys have their own refusal for this (CheckKeyPending, D-135).
    private void GuardDeletedNewTargets()
    {
        if (!forgotNew)
            return;
        SPOLiteObject? first = null;
        EntityInfo? firstInfo = null;
        Dictionary<string, List<SpoKeyValue>>? found = null;
        foreach (var tracked in PendingSnapshot())
        {
            if (tracked.SkipsDatabase || tracked.Forgotten || RowGoes(tracked))
                continue;
            foreach (var association in tracked.Info.Metadata.Associations)
            {
                if (association.Kind != AssociationKind.Reference || HeldTarget(association, tracked.Entity) is not { SpoOwner: null, SpoIsCommitted: false } target)
                    continue;
                var info = InfoFor(target.GetType());
                // The same key may have been given to a new object since: that one is saved.
                if (info.IsNonPersistent || info.Metadata.KeyGeneratedByDatabase || map.ContainsKey((info.Identity, info.KeyOf(target))))
                    continue;
                if (first is null)
                    (first, firstInfo) = (target, info);
                if (!ReferenceEquals(first, target))
                    continue;
                found ??= new(StringComparer.Ordinal);
                if (!found.TryGetValue(tracked.Info.Metadata.ClrName, out var keys))
                    found[tracked.Info.Metadata.ClrName] = keys = [];
                if (keys.Count < ReferrerKeysShown && !keys.Contains(tracked.Key))
                    keys.Add(tracked.Key);
            }
        }
        if (first is not null)
            throw SpoReferencedObjectException.ForDeletedNewObject(firstInfo!.Metadata.ClrName, firstInfo.KeyOf(first), first, // Safe: set with first
                [.. found!.Select(static pair => new SpoReferringClass(pair.Key, pair.Value))]); // Safe: found is set with first.
    }

    // Whether objects of the class have the reference: the class declares it or has it from a parent (D-84).
    private static bool Carries(EntityInfo info, Abstractions.Metadata.AssociationMetadata reference)
    {
        foreach (var association in info.Metadata.Associations)
            if (ReferenceEquals(association, reference))
                return true;
        return false;
    }

    /// <summary>
    /// In front of the DELETE of <paramref name="tracked"/>'s row, inside the transaction: one statement tells which associations
    /// still hold a row that refers to it. What this commit already wrote counts as written: a referrer it moved away or deleted
    /// does not block, a referrer it soft-deleted does.
    /// </summary>
    private async ValueTask GuardReferencedRowAsync(bool async, Tracked tracked, IReadOnlyList<SpoModel.Referrer> referrers, CancellationToken ct)
    {
        var key = tracked.Key.ValueAt(0);
        var probes = new List<(SchemaTable Table, SpoPredicate Where)>(referrers.Count);
        foreach (var referrer in referrers)
        {
            SpoPredicate where = new SpoComparisonPredicate(referrer.Column, SpoComparisonOperator.Equal, key);
            // A row that refers to itself goes with itself.
            if (referrer.Info.Identity == tracked.Info.Identity) // one key space per hierarchy (D-84)
                where = new SpoAndPredicate(where, new SpoComparisonPredicate(referrer.Info.Table.PrimaryKey[0], SpoComparisonOperator.NotEqual, key));
            probes.Add((referrer.Info.Table, where));
        }

        List<int>? hits = null;
        for (var start = 0; start < probes.Count; start += IReferrerProbeConnection.MaxProbes)
        {
            Checkpoint(ct); // a statement boundary (D-81)
            TraceAs(SpoTraceOperation.Query, tracked.Info);
            var chunk = probes.GetRange(start, Math.Min(IReferrerProbeConnection.MaxProbes, probes.Count - start));
            var mask = 0;
            if (connection is IReferrerProbeConnection probe)
            {
                mask = await probe.ProbeAsync(async, rowScope.Probes(chunk), ct);
            }
            else
            {
                // A connection without the one-statement form is asked per association.
                for (var i = 0; i < chunk.Count; i++)
                {
                    var query = new SpoQuery(chunk[i].Table, chunk[i].Where, [], null, null);
                    if (async ? await connection.AnyAsync(rowScope.Unfiltered(query), ct) : connection.Any(rowScope.Unfiltered(query)))
                        mask |= 1 << i;
                }
            }
            for (var i = 0; i < chunk.Count; i++)
                if ((mask & (1 << i)) != 0)
                    (hits ??= []).Add(start + i);
        }
        if (hits is null)
            return;

        // The error path only: up to five keys per referring class, in key order, of the referrers the context can read.
        var classes = new List<SpoReferringClass>();
        foreach (var sameClass in hits.GroupBy(i => referrers[i].Info))
        {
            var info = sameClass.Key;
            var keyColumn = info.Table.PrimaryKey[0];
            var keys = new SortedSet<SpoKeyValue>(Comparer<SpoKeyValue>.Create(static (a, b) =>
                a.ValueAt(0) is string left && b.ValueAt(0) is string right
                    ? StringComparer.Ordinal.Compare(left, right)
                    : Comparer<object>.Default.Compare(a.ValueAt(0), b.ValueAt(0))));
            var hidden = 0L;
            foreach (var i in sameClass)
            {
                if (rowScope.FiltersReads(info))
                {
                    // What the filter hides is counted, never named.
                    var all = new SpoQuery(info.Table, probes[i].Where, [], null, null);
                    var total = async ? await connection.CountAsync(rowScope.Unfiltered(all), ct) : connection.Count(rowScope.Unfiltered(all));
                    var readable = async ? await connection.CountAsync(rowScope.Query(all), ct) : connection.Count(rowScope.Query(all));
                    hidden += total - readable;
                }
                Checkpoint(ct);
                TraceAs(SpoTraceOperation.Query, info);
                var query = new SpoQuery(info.Table, probes[i].Where, [new SpoOrdering(keyColumn, false)], null, ReferrerKeysShown, [keyColumn]);
                foreach (var row in async ? await connection.QueryAsync(rowScope.Query(query), ct) : connection.Query(rowScope.Query(query)))
                    if (row[0] is { } value)
                        keys.Add(new SpoKeyValue(value));
            }
            classes.Add(new SpoReferringClass(info.Metadata.ClrName, [.. keys.Take(ReferrerKeysShown)], (int)Math.Min(hidden, int.MaxValue)));
        }
        throw new SpoReferencedObjectException(tracked.Info.Metadata.ClrName, tracked.Key, tracked.Entity, classes);
    }
}
