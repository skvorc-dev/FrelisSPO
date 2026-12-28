using System.Runtime.CompilerServices;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.PersonalData;
using Frelis.SPO.Core.Protection;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Resources;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Core.ObjectSpace;

// Protected values on the read and write path (D-93, card P1.F16.4). A class with a protected column is read and written on the boxed way: the commit
// encrypts the values it is about to write in one step in front of the first statement (SealProtectedAsync), and a read opens the bytes of the rows it
// got in one step behind the statement (OpenRowsAsync), before the objects take their values. Both steps may need a key, which may need the database or
// the key provider, so they are the async-capable steps; the row-to-object step in between stays synchronous.
internal sealed partial class SpoObjectSpace : ISearchHasher
{
    // What the running commit sealed: per object, per column, the stored bytes (null for a null value). Consulted by the statements that follow.
    private Dictionary<SPOLiteObject, Dictionary<int, byte[]?>>? sealedValues;

    // The keyed hashes of searchable columns (card P1.F16.5) are kept in the same table under the key -1 - column (a field of its own would grow every ObjectSpace).
    private static int HashKey(int column) => -1 - column;

    // The keys a commit that has its own transaction made, until it commits; a commit inside a block uses the block's.
    private KeyScope? commitKeys;

    // The columns of an object whose key is destroyed (they read as the empty value). Created on the first erased value read.
    private ConditionalWeakTable<SPOLiteObject, HashSet<int>>? erasedColumns;

    private Guid KeyTenant => Context.TenantId ?? Guid.Empty;

    /// <summary>The keys the running transaction makes: the block's, or the commit's own.</summary>
    private KeyScope RunningKeys() => block is { } running ? running.Keys ??= new KeyScope(KeyTenant) : commitKeys ??= new KeyScope(KeyTenant);

    // After the commit's own transaction committed: what it made becomes usable for other transactions. Called in no other case.
    private void PublishCommitKeys()
    {
        if (commitKeys is { } keys && TenantKeyChain is { } chain)
            keys.Publish(chain);
    }

    // At the end of a commit with its own transaction, committed or not.
    private void EndCommitKeys()
    {
        commitKeys?.Dispose();
        commitKeys = null;
        sealedValues = null;
    }

    /// <summary>Whether the object is not new and has this column, whose bytes the running commit sealed.</summary>
    private bool IsSealed(SPOLiteObject entity, int column) =>
        sealedValues is { } all && all.TryGetValue(entity, out var columns) && columns.ContainsKey(column);

    /// <summary>
    /// Encrypts every protected value the commit is about to write, in front of the first statement: the changed ones, and the ones whose bound data or
    /// key changed with the subject. Nothing is written to the data tables here; the keys it needs are made in the commit's transaction.
    /// </summary>
    private ValueTask SealProtectedAsync(bool async, ISpoTransaction transaction, CancellationToken ct) =>
        remote is null && model.HasProtectedFields ? SealCoreAsync(async, transaction, ct) : ValueTask.CompletedTask;

    private async ValueTask SealCoreAsync(bool async, ISpoTransaction transaction, CancellationToken ct)
    {
        sealedValues = null;
        var chain = TenantKeyChain ?? throw new InvalidOperationException("A model with protected fields has a key chain.");
        var wanted = new List<(Tracked Tracked, ProtectedColumn Column, object? Value, KeyStore.Slot Slot, Guid Company, bool Changed)>();
        List<(Tracked Tracked, List<ProtectedColumn> Columns)>? unread = null;
        foreach (var tracked in ProtectedWrites())
        {
            var (info, entity) = (tracked.Info, tracked.Entity);
            Guid? company = null;
            List<ProtectedColumn>? unreadHere = null;
            foreach (var column in info.Protected)
            {
                var slot = info.Slots(entity)[column.Column];
                if (slot < 0)
                    continue;
                var changed = tracked.IsNew || entity.SpoIsChanged(slot);
                if (!changed && (!SubjectMoved(tracked, column) || IsErasedColumn(entity, column.Column)))
                    continue;
                if (!changed && IsUnread(entity, slot))
                {
                    if (unreadHere is null)
                        (unread ??= []).Add((tracked, unreadHere = []));
                    unreadHere.Add(column);
                    continue;
                }
                var value = column.Property.GetValue!(entity);
                if (changed)
                    ForgetErased(entity, column.Column);
                if (value is null)
                {
                    SealedOf(entity)[column.Column] = null;
                    if (column.HashColumn is not null && changed)
                        SealedOf(entity)[HashKey(column.Column)] = null;
                    continue;
                }
                company ??= info.Table.CompanyColumn is null ? Guid.Empty : await CompanyOfAsync(async, info, entity, 0, ct) ?? Guid.Empty;
                wanted.Add((tracked, column, value, await SlotOfAsync(async, tracked, column, company.Value, ct), company.Value, changed));
            }
        }
        if (unread is not null)
            foreach (var (tracked, columns) in unread)
                await ResealUnreadAsync(async, transaction, chain, tracked, columns, ct);
        if (wanted.Count == 0)
            return;

        var scope = RunningKeys();
        UnwrappedKey? searchKey = null;
        try
        {
            foreach (var (tracked, column, value, slot, company, changed) in wanted)
            {
                var (info, entity) = (tracked.Info, tracked.Entity);
                using var key = await chain.GetActiveKeyAsync(async, connection, transaction, () => new SpoSavepoint(RunSavepointDepth, ++runSavepoints), scope, KeyTenant,
                    slot, ct);
                var bound = BoundData.Create(KeyTenant, company, info.Metadata.Id, column.Property.Number, tracked.Key.ValueAt(0));
                var stored = model.Protection.Seal(column, value!, key, bound);
                SealedOf(entity)[column.Column] = stored;
                if (column.HashColumn is not null && changed)
                {
                    // The hash is keyed with the tenant's search key, made on first need in this transaction like any other key.
                    searchKey ??= await chain.GetActiveKeyAsync(async, connection, transaction, () => new SpoSavepoint(RunSavepointDepth, ++runSavepoints), scope,
                        KeyTenant, KeyStore.Slot.Purpose(KeyKind.Search, Guid.Empty), ct);
                    SealedOf(entity)[HashKey(column.Column)] = SearchHash.Compute(searchKey.Key, column.Property, value!, column.Field.Table, column.Field.Column);
                }
            }
        }
        finally
        {
            searchKey?.Dispose();
        }
    }

    // A value the object does not hold: withheld from the context, or delayed and not loaded.
    private static bool IsUnread(SPOLiteObject entity, int slot) => entity.SpoIsNotGranted(slot) || entity.SpoIsDelayedUnloaded(slot);

    /// <summary>
    /// The values of a moved row that its object does not hold go under the new person's key too: the stored bytes are read past the context's
    /// grants, opened and sealed again here, and never reach the object. The row stays locked until its update, so no other write is lost.
    /// </summary>
    private async ValueTask ResealUnreadAsync(bool async, ISpoTransaction transaction, KeyChain chain, Tracked tracked, List<ProtectedColumn> columns, CancellationToken ct)
    {
        var info = tracked.Info;
        if (connection is IRowLockConnection locks)
        {
            Checkpoint(ct);
            TraceAs(SpoTraceOperation.Get, info);
            await rowScope.LockLevelRowAsync(async, locks, info.Table, tracked.Key, SpoLockMode.Exclusive, new SpoLockWait(block?.LockWait ?? model.LockWait), ct);
        }
        var stored = await ReadStoredValuesAsync(async, tracked, columns, ct);
        if (!Array.Exists(stored, static value => value is not null))
            return;
        var company = info.Table.CompanyColumn is null ? Guid.Empty : await CompanyOfAsync(async, info, tracked.Entity, 0, ct) ?? Guid.Empty;
        for (var i = 0; i < columns.Count; i++)
        {
            if (stored[i] is not { } bytes)
                continue;
            using var oldKey = await chain.GetKeyAsync(async, connection, KeyTenant, ProtectionRuntime.KeyIdOf(columns[i], bytes), ct);
            if (oldKey.IsDestroyed)
                continue;
            using var key = await ActiveKeyAsync(async, transaction, await SlotOfAsync(async, tracked, columns[i], company, ct), ct);
            if (Reseal(info, columns[i], bytes, tracked.Key.ValueAt(0), company, oldKey, key) is { } resealed)
                SealedOf(tracked.Entity)[columns[i].Column] = resealed;
        }
    }

    // The stored bytes of protected columns of a row, whatever the context may read; nothing is opened here.
    private async ValueTask<byte[]?[]> ReadStoredValuesAsync(bool async, Tracked tracked, IReadOnlyList<ProtectedColumn> columns, CancellationToken ct)
    {
        var info = tracked.Info;
        var table = RowScope.StoredOf(info.Table);
        var where = TenantAllCompaniesWhere(table,
            new SpoComparisonPredicate(info.Table.Columns[info.KeyColumns[0]].Name, SpoComparisonOperator.Equal, tracked.Key.ValueAt(0)));
        var query = new SpoQuery(table, where, [], null, 1, [.. columns.Select(c => info.Table.Columns[c.Column].Name)]);
        Checkpoint(ct);
        TraceAs(SpoTraceOperation.Query, info);
        var rows = async ? await connection.QueryAsync(query, ct) : connection.Query(query);
        var values = new byte[]?[columns.Count];
        for (var i = 0; rows.Count > 0 && i < values.Length; i++)
            values[i] = rows[0][i] as byte[];
        return values;
    }

    // Stored bytes under another key, or null when they are under it already. The caller skips destroyed source keys.
    private byte[]? Reseal(EntityInfo info, ProtectedColumn column, byte[] stored, object rowKey, Guid company,
        UnwrappedKey oldKey, UnwrappedKey target)
    {
        if (oldKey.Id == target.Id)
            return null;
        var bound = BoundData.Create(KeyTenant, company, info.Metadata.Id, column.Property.Number, rowKey);
        return model.Protection.Seal(column, model.Protection.Open(column, stored, oldKey, bound), target, bound);
    }

    private Dictionary<int, byte[]?> SealedOf(SPOLiteObject entity)
    {
        sealedValues ??= new(ReferenceEqualityComparer.Instance);
        if (!sealedValues.TryGetValue(entity, out var columns))
            sealedValues[entity] = columns = [];
        return columns;
    }

    // The tracked objects of classes with protected columns that this commit writes: new ones, and changed ones that are not removed.
    private IEnumerable<Tracked> ProtectedWrites()
    {
        foreach (var tracked in added)
            if (tracked is { Excluded: false, PendingDelete: false, Info.HasProtected: true })
                yield return tracked;
        foreach (var tracked in PendingSnapshot())
            if (tracked is { IsNew: false, Excluded: false, Info.HasProtected: true } && !(tracked.PendingDelete && (!tracked.Info.HasSoftDelete || tracked.Purge))
                && (tracked.PendingDelete || tracked.PendingRestore || tracked.Entity.SpoHasChanges))
                yield return tracked;
    }

    // Whether the reference that leads to the data subject changed: the bound key of the person is then another, so the value is written again.
    private static bool SubjectMoved(Tracked tracked, ProtectedColumn column)
    {
        if (!column.Protection.IsPersonalData || column.Protection.Retain || column.SubjectPath is not { Count: > 0 } path)
            return false;
        var first = tracked.Info.FindColumnByNumber(path[0]);
        return first >= 0 && tracked.Info.IsChanged(tracked.Entity, first);
    }

    // The key a value is written under: the privacy key for a confidential value, the retention key for a retained one, else the key of its person; with
    // no person, the unattributed key when the model allows it, else the typed error before any statement.
    private ValueTask<KeyStore.Slot> SlotOfAsync(bool async, Tracked tracked, ProtectedColumn column, Guid company, CancellationToken ct) =>
        SlotOfAsync(async, tracked, column.Protection, column.SubjectPath, column.Property.ClrName, company, ct);

    // The same rule for a value or for the content of a file (card P1.F5d.11), whose owner is the tracked object and whose property names the declaration.
    private async ValueTask<KeyStore.Slot> SlotOfAsync(bool async, Tracked tracked, ProtectionMetadata protection, IReadOnlyList<int>? subjectPath, string property,
        Guid company, CancellationToken ct)
    {
        if (!protection.IsPersonalData)
            return KeyStore.Slot.Purpose(KeyKind.Privacy, company);
        if (protection.Retain)
            return KeyStore.Slot.Purpose(KeyKind.Retention, company);
        if (await SubjectOfAsync(async, tracked, subjectPath, property, ct, sealing: true) is { } subject)
            return KeyStore.Slot.Person(subject.Class, subject.Key, subject.CompanyOwned ? company : Guid.Empty);
        if (model.SubjectRequired)
            throw new SpoObjectSpaceException(SpoObjectSpaceException.SubjectMissing,
                CoreMessages.ObjectSpaceSubjectMissing(tracked.Info.Metadata.ClrName, property), tracked.Key);
        return KeyStore.Slot.Purpose(KeyKind.Unattributed, company);
    }

    // ---- multi-hop re-seal on middle-reference change (card P1.F16.8) ----

    private const int ResealBatchSize = 200;
    private const int ResealKeyChunkSize = 100;

    /// <summary>
    /// Re-seals downstream non-retained personal-data values whose 2- or 3-hop subject path passes through a reference changed by this commit,
    /// inside the same transaction and in batches (card P1.F16.8).
    /// </summary>
    private ValueTask ResealDownstreamAsync(bool async, ISpoTransaction transaction, List<Tracked> writes, CancellationToken ct)
    {
        if (remote is not null || !(model.HasProtectedFields || model.HasProtectedContent) || !model.SubjectPaths.HasDownstream || writes.Count == 0)
            return ValueTask.CompletedTask;

        List<(Tracked Middle, DownstreamResealEntry Entry)>? triggers = null;
        foreach (var tracked in writes)
        {
            if (!tracked.Entity.SpoHasChanges)
                continue;
            var fields = model.SubjectPaths.DownstreamOf(RootOf(tracked.Info.Metadata));
            if (fields.Count == 0)
                continue;
            foreach (var field in fields)
            {
                var col = tracked.Info.FindColumnByNumber(field.FieldNumber);
                if (col < 0 || !tracked.Info.IsChanged(tracked.Entity, col))
                    continue;
                foreach (var entry in field.Entries)
                    if (tracked.Info.Metadata.Associations.Contains(entry.Hops[entry.HopIndex].Association))
                        (triggers ??= []).Add((tracked, entry));
            }
        }
        return triggers is null ? ValueTask.CompletedTask : ResealDownstreamCoreAsync(async, transaction, triggers, ct);
    }

    private async ValueTask ResealDownstreamCoreAsync(
        bool async,
        ISpoTransaction transaction,
        List<(Tracked Middle, DownstreamResealEntry Entry)> triggers,
        CancellationToken ct)
    {
        var chain = TenantKeyChain ?? throw new InvalidOperationException("A model with protected fields has a key chain.");
        if (connection is not IBulkConnection bulk)
            throw new SpoObjectSpaceException(SpoObjectSpaceException.BulkRefused, CoreMessages.ObjectSpaceBulkRefused(triggers[0].Entry.Holder.Metadata.ClrName, "provider"));

        var targetKeys = new Dictionary<KeyStore.Slot, UnwrappedKey>();
        var seen = new HashSet<(EntityId HolderRoot, int PropertyNumber, string RowKeyText)>();
        try
        {
            foreach (var (middle, entry) in triggers)
            {
                var middleKey = middle.Key.ValueAt(0);
                var newSubject = await ResolveForwardSubjectAsync(async, middle.Info, middleKey, middle.Entity, entry.Path, entry.Hops, entry.HopIndex, ct);
                if (entry.HopIndex == 1)
                {
                    var match = new SpoComparisonPredicate(entry.Hops[0].ForeignKeyColumn, SpoComparisonOperator.Equal, middleKey);
                    await ResealHolderRowsAsync(async, transaction, bulk, chain, targetKeys, seen, entry, match, newSubject, ct);
                }
                else
                {
                    await ResealThroughTwoReverseHopsAsync(async, transaction, bulk, chain, targetKeys, seen, entry, middleKey, newSubject, ct);
                }
            }
        }
        finally
        {
            foreach (var key in targetKeys.Values)
                key.Dispose();
        }
    }

    // Whether the commit changes a reference that other rows' paths to their person go through.
    private bool MovesMiddleReference(List<(Tracked Tracked, long? NewVersion, SpoChangeOperation Operation)> pending)
    {
        if (!model.HasProtectedFields || !model.SubjectPaths.HasDownstream)
            return false;
        return pending.Any(item => MovesMiddleReference(item.Tracked));
    }

    private bool MovesMiddleReference(Tracked tracked)
    {
        if (tracked.IsNew)
            return false;
        foreach (var field in model.SubjectPaths.DownstreamOf(RootOf(tracked.Info.Metadata)))
            if (tracked.Info.FindColumnByNumber(field.FieldNumber) is var column and >= 0
                && tracked.Info.IsChanged(tracked.Entity, column)
                && field.Entries.Any(entry => tracked.Info.Metadata.Associations.Contains(entry.Hops[entry.HopIndex].Association)))
                return true;
        return false;
    }

    // The key slot of a personal value before this commit: its path to the person over the original references of the objects this ObjectSpace holds and
    // the stored ones of the rows it does not hold, which this commit did not change.
    private async ValueTask<KeyStore.Slot> OriginalSlotOfAsync(bool async, Tracked tracked, ProtectedColumn column, Guid company, CancellationToken ct)
    {
        var path = column.SubjectPath ?? [];
        if (path.Count > 1)
        {
            var subject = await SubjectOfAsync(async, tracked, path, column.Property.ClrName, ct, sealing: true, original: true);
            return subject is { } stored
                ? KeyStore.Slot.Person(stored.Class, stored.Key, stored.CompanyOwned ? company : Guid.Empty)
                : KeyStore.Slot.Purpose(KeyKind.Unattributed, company);
        }
        var (info, key) = (tracked.Info, tracked.Key.ValueAt(0));
        SPOLiteObject? entity = tracked.Entity;
        var visited = new HashSet<(EntityId Root, string KeyText)> { (RootOf(info.Metadata), BoundData.RowKeyText(key)) };
        for (var hop = 0; hop < path.Count; hop++)
        {
            var number = path[hop];
            var at = info.FindColumnByNumber(number);
            var association = info.Metadata.Associations.FirstOrDefault(a => a.Kind == AssociationKind.Reference && a.ForeignKeyFieldNumbers.Count == 1
                && a.ForeignKeyFieldNumbers[0] == number);
            if (at < 0 || association is null || model.FindEntity(association.TargetClrType) is not { } target)
                break;
            var next = entity is not null ? info.OriginalValue(entity, at) : (await QueryForeignKeyAsync(async, info, key, info.Table.Columns[at].Name, ct)).Value;
            if (next is null)
                break;
            if (hop == path.Count - 1)
                return KeyStore.Slot.Person(RootOf(target.Metadata), next, target.Table.CompanyColumn is not null ? company : Guid.Empty);
            if (!visited.Add((RootOf(target.Metadata), BoundData.RowKeyText(next))))
                break;
            entity = map.TryGetValue((target.Identity, new SpoKeyValue(next)), out var held) ? held.Entity : null;
            (info, key) = (target, next);
        }
        return KeyStore.Slot.Purpose(KeyKind.Unattributed, company);
    }

    // Walks forward from a changed middle row along hops[startHop..^1] to find the new data subject, with a cycle guard.
    private async ValueTask<(EntityId Class, object Key, bool CompanyOwned)?> ResolveForwardSubjectAsync(
        bool async,
        EntityInfo currentInfo,
        object currentKey,
        SPOLiteObject? currentEntity,
        IReadOnlyList<int> path,
        IReadOnlyList<SubjectPathHop> hops,
        int startHop,
        CancellationToken ct)
    {
        var visited = new HashSet<(EntityId Root, string KeyText)> { (RootOf(currentInfo.Metadata), BoundData.RowKeyText(currentKey)) };
        for (var hop = startHop; hop < hops.Count; hop++)
        {
            object? nextKey;
            if (currentEntity is not null)
            {
                var prop = currentInfo.Metadata.Properties.FirstOrDefault(p => p.Number == path[hop]);
                if (prop?.GetValue is not { } read)
                    return null;
                nextKey = read(currentEntity);
            }
            else
            {
                nextKey = (await QueryForeignKeyAsync(async, currentInfo, currentKey, hops[hop].ForeignKeyColumn, ct)).Value;
            }
            if (nextKey is null)
                return null;

            var target = hops[hop].Target;
            if (hop == hops.Count - 1)
                return (RootOf(target.Metadata), nextKey, target.Table.CompanyColumn is not null);

            if (!visited.Add((RootOf(target.Metadata), BoundData.RowKeyText(nextKey))))
                return null;

            currentEntity = map.TryGetValue((target.Identity, new SpoKeyValue(nextKey)), out var held) ? held.Entity : null;
            currentInfo = target;
            currentKey = nextKey;
        }
        return null;
    }

    private async ValueTask<(bool Found, object? Value)> QueryForeignKeyAsync(bool async, EntityInfo info, object rowKey, string fkColumn,
        CancellationToken ct, bool allCompanies = true)
    {
        var stored = RowScope.StoredOf(info.Table);
        var keyCol = info.Table.Columns[info.KeyColumns[0]].Name;
        SpoPredicate where = new SpoComparisonPredicate(keyCol, SpoComparisonOperator.Equal, rowKey);
        if (info.Table.TypeFilter is { } typeFilter)
            where = new SpoAndPredicate(typeFilter, where);
        var scoped = allCompanies ? TenantAllCompaniesWhere(stored, where) : rowScope.Where(info.Table, where, filtered: false);
        var query = new SpoQuery(stored, scoped, [], null, 1, [fkColumn]);
        Checkpoint(ct);
        TraceAs(SpoTraceOperation.Query, info);
        var rows = async ? await connection.QueryAsync(query, ct) : connection.Query(query);
        return rows.Count == 0 ? (false, null) : (true, rows[0][0]);
    }

    // Walks two reverse hops (M2 -> M1 -> Holder) in keyset batches, guarding against self-referencing cycles on M1.
    private async ValueTask ResealThroughTwoReverseHopsAsync(
        bool async,
        ISpoTransaction transaction,
        IBulkConnection bulk,
        KeyChain chain,
        Dictionary<KeyStore.Slot, UnwrappedKey> targetKeys,
        HashSet<(EntityId HolderRoot, int PropertyNumber, string RowKeyText)> seen,
        DownstreamResealEntry entry,
        object middleKey,
        (EntityId Class, object Key, bool CompanyOwned)? newSubject,
        CancellationToken ct)
    {
        var m1Hop = entry.Hops[1];
        var m1Info = m1Hop.From;
        var m1Stored = RowScope.StoredOf(m1Info.Table);
        var m1KeyCol = m1Info.Table.Columns[m1Info.KeyColumns[0]].Name;
        var m1Visited = new HashSet<string>(StringComparer.Ordinal);
        object? lastM1Key = null;

        while (true)
        {
            Checkpoint(ct);
            SpoPredicate m1Where = new SpoComparisonPredicate(m1Hop.ForeignKeyColumn, SpoComparisonOperator.Equal, middleKey);
            if (m1Info.Table.TypeFilter is { } typeFilter)
                m1Where = new SpoAndPredicate(typeFilter, m1Where);
            if (lastM1Key is not null)
                m1Where = new SpoAndPredicate(m1Where, new SpoComparisonPredicate(m1KeyCol, SpoComparisonOperator.GreaterThan, lastM1Key));
            m1Where = TenantAllCompaniesWhere(m1Stored, m1Where);
            var m1Query = new SpoQuery(m1Stored, m1Where, [new SpoOrdering(m1KeyCol, false)], null, ResealKeyChunkSize, [m1KeyCol]);
            TraceAs(SpoTraceOperation.Query, m1Info);
            var m1Rows = async ? await connection.QueryAsync(m1Query, ct) : connection.Query(m1Query);
            if (m1Rows.Count == 0)
                break;

            var chunk = new List<IReadOnlyList<object>>(m1Rows.Count);
            for (var i = 0; i < m1Rows.Count; i++)
            {
                var k = m1Rows[i][0]!;
                if (m1Visited.Add(BoundData.RowKeyText(k)))
                    chunk.Add([k]);
            }
            if (chunk.Count > 0)
            {
                var holderMatch = new SpoKeyInPredicate([entry.Hops[0].ForeignKeyColumn], chunk);
                await ResealHolderRowsAsync(async, transaction, bulk, chain, targetKeys, seen, entry, holderMatch, newSubject, ct);
            }
            lastM1Key = m1Rows[^1][0];
            if (m1Rows.Count < ResealKeyChunkSize)
                break;
        }
    }

    private async ValueTask ResealHolderRowsAsync(
        bool async,
        ISpoTransaction transaction,
        IBulkConnection bulk,
        KeyChain chain,
        Dictionary<KeyStore.Slot, UnwrappedKey> targetKeys,
        HashSet<(EntityId HolderRoot, int PropertyNumber, string RowKeyText)> seen,
        DownstreamResealEntry entry,
        SpoPredicate match,
        (EntityId Class, object Key, bool CompanyOwned)? newSubject,
        CancellationToken ct)
    {
        var holder = entry.Holder;
        var holderRoot = RootOf(holder.Metadata);
        var holderStored = RowScope.StoredOf(holder.Table);
        var keyCol = holder.Table.Columns[holder.KeyColumns[0]].Name;
        var hasCompany = holderStored.CompanyColumn is not null;

        var selectCols = new List<string>(entry.Columns.Count + 2) { keyCol };
        if (hasCompany)
            selectCols.Add(holderStored.CompanyColumn!);
        foreach (var col in entry.Columns)
            selectCols.Add(holder.Table.Columns[col.Column].Name);
        foreach (var file in entry.Files)
            selectCols.Add(holder.Table.Columns[holder.FindColumnByNumber(file.Association.ForeignKeyFieldNumbers[0])].Name);

        if (holder.Table.TypeFilter is { } typeFilter)
            match = new SpoAndPredicate(typeFilter, match);

        object? lastKey = null;
        while (true)
        {
            Checkpoint(ct);
            var where = match;
            if (lastKey is not null)
                where = new SpoAndPredicate(where, new SpoComparisonPredicate(keyCol, SpoComparisonOperator.GreaterThan, lastKey));
            where = TenantAllCompaniesWhere(holderStored, where);

            var query = new SpoQuery(holderStored, where, [new SpoOrdering(keyCol, false)], null, ResealBatchSize, selectCols);
            TraceAs(SpoTraceOperation.Query, holder);
            var rows = async ? await connection.QueryAsync(query, ct) : connection.Query(query);
            if (rows.Count == 0)
                break;

            var colOffset = hasCompany ? 2 : 1;
            for (var r = 0; r < rows.Count; r++)
            {
                var row = rows[r];
                var rowKey = row[0]!;
                var rowCompany = hasCompany && row[1] is Guid g ? g : Guid.Empty;
                var rowKeyText = BoundData.RowKeyText(rowKey);
                List<BulkAssignment>? sets = null;
                var expected = match;

                for (var c = 0; c < entry.Columns.Count; c++)
                {
                    var col = entry.Columns[c];
                    if (row[colOffset + c] is not byte[] stored)
                        continue;
                    if (!seen.Add((holderRoot, col.Property.Number, rowKeyText)))
                        continue;

                    using var oldKey = await chain.GetKeyAsync(async, connection, KeyTenant, ProtectionRuntime.KeyIdOf(col, stored), ct);
                    if (oldKey.IsDestroyed)
                        continue;
                    var targetKey = await TargetKeyAsync(rowKey, rowCompany, col.Property.ClrName);
                    if (Reseal(holder, col, stored, rowKey, rowCompany, oldKey, targetKey) is not { } resealed)
                        continue;
                    var column = holder.Table.Columns[col.Column].Name;
                    (sets ??= []).Add(new BulkAssignment(column, new BulkConstant(resealed)));
                    // A concurrent edit or reseal can change these bytes without changing the relationship.
                    expected = new SpoAndPredicate(expected, new SpoComparisonPredicate(column, SpoComparisonOperator.Equal, stored));
                }

                if (sets is not null)
                {
                    Checkpoint(ct);
                    expected = new SpoAndPredicate(new SpoComparisonPredicate(keyCol, SpoComparisonOperator.Equal, rowKey), expected);
                    if (holderStored.CompanyColumn is { } companyColumn)
                        expected = new SpoAndPredicate(expected, new SpoComparisonPredicate(companyColumn, SpoComparisonOperator.Equal, rowCompany));
                    var command = new BulkCommand(holderStored, TenantAllCompaniesWhere(holderStored, expected), sets, []);
                    TraceAs(SpoTraceOperation.Update, holder);
                    var affected = async ? await bulk.ExecuteBulkAsync(transaction, command, ct) : bulk.ExecuteBulk(transaction, command);
                    if (affected != 1)
                        throw new SpoConcurrencyException(holder.Metadata.ClrName, new SpoKeyValue(rowKey));
                }

                for (var f = 0; f < entry.Files.Count; f++)
                {
                    var property = entry.Files[f].Association;
                    if (row[colOffset + entry.Columns.Count + f] is Guid fileId && seen.Add((holderRoot, property.ForeignKeyFieldNumbers[0], rowKeyText)))
                        await MoveFileAsync(async, transaction, property, fileId, () => TargetKeyAsync(rowKey, rowCompany, property.Name),
                            disposeTarget: false, ct);
                }
            }

            lastKey = rows[^1][0];
            if (rows.Count < ResealBatchSize)
                break;
        }

        // The key every value and file of a row goes under; disposed with the others at the end of the step.
        async ValueTask<UnwrappedKey> TargetKeyAsync(object rowKey, Guid rowCompany, string property)
        {
            KeyStore.Slot slot;
            if (newSubject is { } subject)
                slot = KeyStore.Slot.Person(subject.Class, subject.Key, subject.CompanyOwned ? rowCompany : Guid.Empty);
            else if (model.SubjectRequired)
                throw new SpoObjectSpaceException(SpoObjectSpaceException.SubjectMissing,
                    CoreMessages.ObjectSpaceSubjectMissing(holder.Metadata.ClrName, property), new SpoKeyValue(rowKey));
            else
                slot = KeyStore.Slot.Purpose(KeyKind.Unattributed, rowCompany);
            if (targetKeys.TryGetValue(slot, out var key))
                return key;

            // Downstream holders are not necessarily tracked by the commit's erased-subject gate.
            if (newSubject is { } destination && await SubjectStateStore.FindStateBySubjectAsync(async, model, connection, KeyTenant,
                    destination.Class.Value, BoundData.RowKeyText(destination.Key), ct) is { State: SubjectStateKind.Erased })
            {
                var subjectName = model.FindEntity(destination.Class.Value)?.Metadata.ClrName ?? destination.Class.Value.ToString("D");
                throw new SpoSubjectErasedException(holder.Metadata.ClrName, property, subjectName);
            }

            targetKeys[slot] = key = await ActiveKeyAsync(async, transaction, slot, ct);
            return key;
        }
    }

    private SpoPredicate TenantAllCompaniesWhere(SchemaTable stored, SpoPredicate where)
    {
        if (stored.CompanyColumn is { } companyCol)
            where = new SpoAndPredicate(new SpoCompanyScopePredicate(companyCol, []) { AllCompanies = true }, where);
        if (stored.TenantColumn is { } tenantCol)
            where = new SpoAndPredicate(new SpoScopePredicate(tenantCol, KeyTenant), where);
        return where;
    }

    private static EntityId RootOf(EntityMetadata metadata) => metadata.Hierarchy?.RootId ?? metadata.Id;

    /// <summary>Puts the stored bytes the commit sealed into the values of a row about to be inserted.</summary>
    private object?[] ApplySealed(EntityInfo info, SPOLiteObject entity, object?[] values)
    {
        if (!info.HasProtected)
            return values;
        var columns = sealedValues is { } all && all.TryGetValue(entity, out var found) ? found : null;
        foreach (var column in info.Protected)
        {
            if (columns is null || !columns.TryGetValue(column.Column, out var stored))
            {
                // Fail closed: a protected value is never written as it is, whatever went wrong before.
                if (info.Slots(entity)[column.Column] >= 0 && values[column.Column] is not null)
                    throw new InvalidOperationException("A protected value was about to be written without being encrypted.");
                continue;
            }
            values[column.Column] = stored;
        }
        return WithHashes(info, entity, values);
    }

    // The values of an insert followed by the hash of each searchable column, in column order: RowScope.Stamp puts them at the hidden hash columns.
    private object?[] WithHashes(EntityInfo info, SPOLiteObject entity, object?[] values)
    {
        var count = 0;
        foreach (var column in info.Protected)
            if (column.HashColumn is not null)
                count++;
        if (count == 0)
            return values;
        var all = new object?[values.Length + count];
        values.CopyTo(all, 0);
        var at = values.Length;
        var hashes = sealedValues is { } known && known.TryGetValue(entity, out var found) ? found : null;
        foreach (var column in info.Protected)
            if (column.HashColumn is not null)
            {
                byte[]? hash = null;
                // Fail closed: a value that is written without its hash could never be found again.
                if ((hashes is null || !hashes.TryGetValue(HashKey(column.Column), out hash)) && values[column.Column] is not null)
                    throw new InvalidOperationException("A searchable value was about to be written without its hash.");
                all[at++] = hash;
            }
        return all;
    }

    /// <summary>The hash changes of an update: the hidden hash column of each searchable column whose value this commit sealed.</summary>
    private void AddHashChanges(EntityInfo info, SPOLiteObject entity, List<SpoColumnValue> changes)
    {
        if (sealedValues is not { } known || !known.TryGetValue(entity, out var hashes))
            return;
        foreach (var column in info.Protected)
            if (column.HashColumn is { } name && hashes.TryGetValue(HashKey(column.Column), out var hash))
                changes.Add(new SpoColumnValue(name, hash));
    }

    /// <summary>The stored bytes of an update's column when it is protected; the value as it is otherwise.</summary>
    private object? SealedOr(EntityInfo info, SPOLiteObject entity, int column, object? plain)
    {
        if (!info.HasProtected)
            return plain;
        foreach (var protectedColumn in info.Protected)
        {
            if (protectedColumn.Column != column)
                continue;
            if (sealedValues is { } all && all.TryGetValue(entity, out var columns) && columns.TryGetValue(column, out var stored))
                return stored;
            return plain is null ? null : throw new InvalidOperationException("A protected value was about to be written without being encrypted.");
        }
        return plain;
    }

    // ---- searching ----

    /// <inheritdoc />
    /// <remarks>
    /// Runs inside a translation, which is synchronous: the key chain takes its synchronous path, which reads the key table and asks the provider without
    /// blocking on a task. The key is cached for a short time, so a query pays this once per interval.
    /// </remarks>
    byte[]? ISearchHasher.Hash(EntityInfo info, string propertyName, object value)
    {
        var column = info.Protected.FirstOrDefault(c => c.HashColumn is not null && c.Property.ClrName == propertyName);
        // A remote ObjectSpace holds no keys: the middle tier would have to hash, and no wire form of that exists.
        if (column is null || remote is not null || TenantKeyChain is not { } chain)
            throw SpoQueryNotSupportedException.ForProtected(propertyName);
        var scope = block is { } running ? running.Keys : commitKeys;
        using var key = chain.FindActiveKeyAsync(false, connection, scope, KeyTenant, KeyStore.Slot.Purpose(KeyKind.Search, Guid.Empty), default)
            .AsTask().GetAwaiter().GetResult();
        return key is null ? null : SearchHash.Compute(key.Key, column.Property, value, column.Field.Table, column.Field.Column);
    }

    // ---- reading ----

    /// <summary>
    /// Opens the protected values of the rows a statement returned, in place: the stored bytes of each granted protected column become a
    /// <see cref="ProtectedValue"/>. A column the context may not read is never opened. Run behind the statement, before the rows become objects.
    /// </summary>
    private ValueTask OpenRowsAsync(bool async, EntityInfo info, IReadOnlyList<IReadOnlyList<object?>> rows, CancellationToken ct) =>
        (info.HasProtected || info.ProtectedFileNameColumn >= 0) && remote is null ? OpenRowsCoreAsync(async, info, rows, ct) : ValueTask.CompletedTask;

    private async ValueTask OpenRowsCoreAsync(bool async, EntityInfo info, IReadOnlyList<IReadOnlyList<object?>> rows, CancellationToken ct)
    {
        for (var i = 0; i < rows.Count; i++)
            await OpenRowCoreAsync(async, info, rows[i], ct);
    }

    /// <summary>Opens the protected values of one row.</summary>
    private ValueTask OpenRowAsync(bool async, EntityInfo info, IReadOnlyList<object?>? row, CancellationToken ct) =>
        row is not null && (info.HasProtected || info.ProtectedFileNameColumn >= 0) && remote is null ? OpenRowCoreAsync(async, info, row, ct) : ValueTask.CompletedTask;

    private async ValueTask OpenRowCoreAsync(bool async, EntityInfo info, IReadOnlyList<object?> row, CancellationToken ct)
    {
        if (row is not object?[] cells)
            throw new InvalidOperationException("A row with protected values must be a mutable row.");
        var chain = TenantKeyChain ?? throw new InvalidOperationException("A model with protected fields has a key chain.");
        var denied = rowScope.Grants?.Of(info) is { WithholdsReads: true } answer ? answer.ReadDenied : null;
        if (info.ProtectedFileNameColumn >= 0)
            await OpenFileNameAsync(async, info, cells, ct);
        object? rowKey = null;
        Guid? company = null;
        foreach (var column in info.Protected)
        {
            // A not-granted column was not selected: it is NULL, and never decrypted (card P1.F10.9).
            if (cells[column.Column] is not byte[] stored || (denied is not null && denied[column.Column]))
                continue;
            rowKey ??= info.KeyOf(cells).ValueAt(0);
            company ??= info.Table.CompanyColumn is null ? Guid.Empty
                : await ReadCompanyAsync(async, info, new SpoKeyValue(rowKey), null, ct) ?? throw new SpoCiphertextInvalidException(column.Field.Entity, column.Field.Property.ClrName);
            var keyId = ProtectionRuntime.KeyIdOf(column, stored);
            using var key = await chain.GetKeyAsync(async, connection, KeyTenant, keyId, ct);
            if (key.IsDestroyed)
            {
                cells[column.Column] = new ProtectedValue(column.ErasedValue, true);
                continue;
            }
            var bound = BoundData.Create(KeyTenant, company.Value, info.Metadata.Id, column.Property.Number, rowKey);
            cells[column.Column] = new ProtectedValue(model.Protection.Open(column, stored, key, bound), false);
        }
    }

    // Behind a row's values: remembers which columns are erased, and refuses a protected value that was not opened (a read path without its step).
    private void NoteProtectedRow(EntityInfo info, SPOLiteObject entity, IReadOnlyList<object?> row)
    {
        HashSet<int>? erased = null;
        if (info.ProtectedFileNameColumn is var name and >= 0 && row[name] is ProtectedValue { Erased: true })
            (erased ??= []).Add(name);
        foreach (var column in info.Protected)
        {
            if (row[column.Column] is ProtectedValue { Erased: true })
                (erased ??= []).Add(column.Column);
        }
        if (erased is null)
            erasedColumns?.Remove(entity);
        else
            (erasedColumns ??= new()).AddOrUpdate(entity, erased);
    }

    // Before a row is applied: a protected column that still holds its stored bytes was read by a path that did not open it.
    private static void RequireOpened(EntityInfo info, IReadOnlyList<object?> row, bool[]? denied)
    {
        foreach (var column in info.Protected)
            if (row[column.Column] is byte[] && (denied is null || !denied[column.Column]))
                throw new InvalidOperationException("A protected value was read without being opened.");
    }

    private bool IsErasedColumn(SPOLiteObject entity, int column) =>
        erasedColumns is { } table && table.TryGetValue(entity, out var set) && set.Contains(column);

    // A copy of an ancestor's instance (card P1.F5b.7): a value that is erased there and not changed since is erased here too, so it reads as the
    // empty value and is never part of a merge. One the ancestor changed is a real value, and its copy holds it as its baseline.
    private void CopyErased(Tracked source, SPOLiteObject copy)
    {
        if (source.Entity.SpoOwner is not SpoObjectSpace { erasedColumns: { } table } || !table.TryGetValue(source.Entity, out var set))
        {
            erasedColumns?.Remove(copy);
            return;
        }
        HashSet<int>? erased = null;
        foreach (var column in set)
            if (!source.Info.IsChanged(source.Entity, column))
                (erased ??= []).Add(column);
        if (erased is null)
            erasedColumns?.Remove(copy);
        else
            (erasedColumns ??= new()).AddOrUpdate(copy, erased);
    }

    private void ForgetErased(SPOLiteObject entity, int column)
    {
        if (erasedColumns is { } table && table.TryGetValue(entity, out var set))
            set.Remove(column);
    }

    /// <inheritdoc />
    public bool IsErased(SPOLiteObject obj)
    {
        var nested = Enter(CallKind.Read, "IsErased");
        try
        {
            var tracked = TrackedOf(obj);
            if (tracked.Info.ProtectedFileNameColumn is var name and >= 0 && IsErasedColumn(tracked.Entity, name)
                && !tracked.Info.IsChanged(tracked.Entity, name))
                return true;
            foreach (var column in tracked.Info.Protected)
                if (IsErasedColumn(tracked.Entity, column.Column) && !tracked.Info.IsChanged(tracked.Entity, column.Column))
                    return true;
            return false;
        }
        finally
        {
            Leave(nested);
        }
    }

    /// <inheritdoc />
    public bool IsErased(SPOLiteObject obj, string propertyName)
    {
        ArgumentException.ThrowIfNullOrEmpty(propertyName);
        var nested = Enter(CallKind.Read, "IsErased");
        try
        {
            var tracked = TrackedOf(obj);
            var column = tracked.Info.FindColumn(propertyName);
            if (column < 0)
                throw new ArgumentException(CoreMessages.ObjectSpaceNotAPersistentProperty(tracked.Info.Metadata.ClrName, propertyName), nameof(propertyName));
            return IsErasedColumn(tracked.Entity, column) && !tracked.Info.IsChanged(tracked.Entity, column);
        }
        finally
        {
            Leave(nested);
        }
    }
}
