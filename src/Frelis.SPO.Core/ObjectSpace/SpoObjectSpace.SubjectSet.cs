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

// Reading the complete snapshot-consistent set of rows, links and references for one data subject (D-94, card P1.F17.3a).
internal sealed partial class SpoObjectSpace
{
    internal SubjectPathIndex SubjectPaths => model.SubjectPaths;

    internal Task<SubjectSet> ReadSubjectSetAsync<T>(bool async, SpoKeyValue key, int maxRows = 100_000, CancellationToken cancellationToken = default)
        where T : SPOLiteObject
    {
        var info = model.FindEntity(typeof(T))
            ?? throw new SpoObjectSpaceException(SpoObjectSpaceException.EntityNotInModel, CoreMessages.ObjectSpaceEntityNotInModel(typeof(T).FullName ?? typeof(T).Name));
        return ReadSubjectSetAsync(async, info, key, maxRows, null, cancellationToken);
    }

    /// <summary>
    /// Reads the subject's own row, every related row holding personal fields on a 1..3-hop path, many-to-many link rows, and incoming
    /// non-subject references in one snapshot transaction (<see cref="SpoIsolationLevel.RepeatableRead"/>). Touches no identity map and runs no hooks.
    /// </summary>
    internal Task<SubjectSet> ReadSubjectSetAsync(
        bool async,
        EntityInfo subjectInfo,
        SpoKeyValue key,
        int maxRows = 100_000,
        Func<SubjectSet, ISpoConnection, ISpoTransaction, FieldGrants?, CancellationToken, ValueTask>? inTransactionHook = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(subjectInfo);
        if (maxRows < 1)
            throw new ArgumentOutOfRangeException(nameof(maxRows), "The row limit must be at least 1.");
        RefuseRemote("PersonalData.ExportSubject");
        RefuseNested("PersonalData.ExportSubject");
        RequirePersonalDataSystemSpace();
        if (block is not null || opened is IApplicationTransactionConnection { InApplicationTransaction: true })
            throw new SpoObjectSpaceException(SpoObjectSpaceException.SubjectExportNeedsOwnTransaction, CoreMessages.ObjectSpaceSubjectExportNeedsOwnTransaction);
        if (!subjectInfo.Metadata.IsDataSubject && !IsDerivedFromDataSubject(subjectInfo))
            throw new ArgumentException("The class is not marked as a data subject.", nameof(subjectInfo));
        if (key.Count != 1 || key.ValueAt(0) is not { } rowKey)
            throw new ArgumentException("A data subject key has one non-null value.", nameof(key));
        if (subjectInfo.KeyColumns.Count != 1)
            throw new ArgumentException("A data subject must have a single-column key.", nameof(subjectInfo));

        // Open the snapshot transaction outside Enter so RunBlockAsync can acquire the transaction cleanly.
        var options = new SpoTransactionOptions { Isolation = SpoIsolationLevel.RepeatableRead };
        return RunBlockAsync(async, async _ =>
        {
            var nested = Enter(CallKind.Read, "PersonalData.ExportSubject");
            try
            {
                cancellationToken = await BeginReadCallAsync(nested, cancellationToken, async, async ? "PersonalData.ExportSubjectAsync" : "PersonalData.ExportSubject").ConfigureAwait(false);
                await EnsureOpenAsync(async, cancellationToken);
                var exportGrants = FieldGrants.ForExport(model, Context, this);
                var result = await ReadSubjectSetInSnapshotAsync(async, subjectInfo, key, rowKey, maxRows, exportGrants, cancellationToken);
                if (inTransactionHook is not null)
                    await inTransactionHook(result, connection, block!.Transaction, exportGrants, cancellationToken);
                return result;
            }
            finally
            {
                Leave(nested);
            }
        }, options, cancellationToken);
    }

    private bool IsDerivedFromDataSubject(EntityInfo info)
    {
        var current = info;
        while (current.Metadata.Hierarchy is { } h && model.FindEntity(h.ParentId.Value) is { } parent)
        {
            if (parent.Metadata.IsDataSubject)
                return true;
            current = parent;
        }
        return false;
    }

    private async Task<SubjectSet> ReadSubjectSetInSnapshotAsync(
        bool async,
        EntityInfo subjectInfo,
        SpoKeyValue key,
        object rowKey,
        int maxRows,
        FieldGrants? exportGrants,
        CancellationToken ct)
    {
        var subjectRootId = RootOf(subjectInfo.Metadata);
        var subjectRoot = model.FindEntity(subjectRootId.Value) ?? subjectInfo;

        // (1) Own row: if hierarchy, probe the root view for the concrete type first, then select the concrete view.
        var concreteSubject = subjectInfo;
        if (subjectInfo.Levels is not null)
        {
            var rootKeyCol = subjectRoot.Table.Columns[subjectRoot.KeyColumns[0]].Name;
            var rootTypeCol = subjectRoot.Levels![0].Table.Columns[subjectRoot.Levels[0].TypeColumn].Name;
            var probe = new SpoQuery(
                subjectRoot.Table,
                new SpoComparisonPredicate(rootKeyCol, SpoComparisonOperator.Equal, rowKey),
                [],
                null,
                1,
                [rootKeyCol, rootTypeCol]);
            TraceAs(SpoTraceOperation.Query, subjectRoot);
            var probeRows = await StreamRowsAsync(async, rowScope.Unfiltered(probe), ct);
            if (probeRows.Count == 0)
                throw new SpoObjectSpaceException(SpoObjectSpaceException.SubjectNotFound, CoreMessages.ObjectSpaceSubjectNotFound(subjectInfo.Metadata.ClrName))
                {
                    EntityName = subjectInfo.Metadata.ClrName,
                };
            if (probeRows[0][1] is not Guid storedType || model.ClassOfType(storedType) is not { } foundConcrete)
                throw new SpoObjectSpaceException(SpoObjectSpaceException.UnknownStoredType,
                    CoreMessages.ObjectSpaceUnknownStoredType(subjectRoot.Table.Name), key) { EntityName = subjectInfo.Metadata.ClrName };
            if (!model.ClassesOf(subjectInfo).Contains(foundConcrete))
                throw new SpoObjectSpaceException(SpoObjectSpaceException.SubjectNotFound, CoreMessages.ObjectSpaceSubjectNotFound(subjectInfo.Metadata.ClrName))
                {
                    EntityName = subjectInfo.Metadata.ClrName,
                };
            concreteSubject = foundConcrete;
        }

        // Select the concrete own row without confidential, ExportExclude, or denied columns (plus hidden CompanyColumn if needed for decryption).
        var ownDenied = exportGrants?.Of(concreteSubject)?.ReadDenied;
        var ownSelected = new List<(int ViewCol, PropertyMetadata Prop, ProtectedColumn? Protected, EntityInfo? RefTarget)>();
        var ownColNames = new List<string>();
        var ownProtectedByCol = concreteSubject.HasProtected
            ? concreteSubject.Protected.ToDictionary(static p => p.Column)
            : null;
        var ownRefByField = BuildReferenceTargets(concreteSubject);
        var typeColumnName = concreteSubject.Levels is { } levels
            ? levels[0].Table.Columns[levels[0].TypeColumn].Name
            : null;

        for (var col = 0; col < concreteSubject.ColumnProperties.Count; col++)
        {
            var prop = concreteSubject.ColumnProperties[col];
            var colName = concreteSubject.Table.Columns[col].Name;
            if (typeColumnName is not null && string.Equals(colName, typeColumnName, StringComparison.Ordinal))
                continue;
            if (ownDenied is not null && ownDenied[col])
                continue;
            if (prop.ExportExclude)
                continue;
            ProtectedColumn? prot = null;
            if (ownProtectedByCol is not null && ownProtectedByCol.TryGetValue(col, out prot))
            {
                if (!prot.Protection.IsPersonalData || prot.Protection.ExportExclude)
                    continue;
            }
            ownRefByField.TryGetValue(prop.Number, out var refTarget);
            ownSelected.Add((col, prop, prot, refTarget));
            ownColNames.Add(colName);
        }

        var ownStored = concreteSubject.Table.ReadAs is { } ownRead ? ownRead.StoredTable ?? ownRead : concreteSubject.Table.StoredTable ?? concreteSubject.Table;
        var ownHasCompanyCol = ownStored.CompanyColumn is not null;
        if (ownHasCompanyCol)
            ownColNames.Add(ownStored.CompanyColumn!);

        var ownKeyCol = concreteSubject.Table.Columns[concreteSubject.KeyColumns[0]].Name;
        var ownQuery = new SpoQuery(
            concreteSubject.Table,
            new SpoComparisonPredicate(ownKeyCol, SpoComparisonOperator.Equal, rowKey),
            [],
            null,
            1,
            ownColNames);
        TraceAs(SpoTraceOperation.Query, concreteSubject);
        var ownRows = await StreamRowsAsync(async, rowScope.Unfiltered(ownQuery), ct);
        if (ownRows.Count == 0)
            throw new SpoObjectSpaceException(SpoObjectSpaceException.SubjectNotFound, CoreMessages.ObjectSpaceSubjectNotFound(subjectInfo.Metadata.ClrName))
            {
                EntityName = subjectInfo.Metadata.ClrName,
            };

        var totalRows = 1;
        if (totalRows > maxRows)
            throw new SpoObjectSpaceException(SpoObjectSpaceException.SubjectExportTooLarge, CoreMessages.ObjectSpaceSubjectExportTooLarge(subjectInfo.Metadata.ClrName, maxRows))
            {
                EntityName = subjectInfo.Metadata.ClrName,
            };

        // (2) Owner keys on the snapshot connection (never from cache state).
        var keyContext = await SnapshotKeyContext.CreateAsync(async, connection, TenantKeyChain, KeyTenant, subjectRootId, rowKey, ct);

        // Materialize own row cells.
        var ownRaw = ownRows[0];
        var ownCompany = ownHasCompanyCol
            ? (ownRaw[ownSelected.Count] is Guid ownCompGuid && ownCompGuid != Guid.Empty ? ownCompGuid
                : throw new SpoObjectSpaceException(SpoObjectSpaceException.UnscopedStatement, CoreMessages.UnscopedStatement(ownStored.Name)))
            : Guid.Empty;
        var ownCells = new List<SetCell>(ownSelected.Count);
        for (var i = 0; i < ownSelected.Count; i++)
        {
            var (_, prop, prot, refTarget) = ownSelected[i];
            var rawVal = ownRaw[i];
            if (prot is not null)
            {
                var openedCell = await OpenExportCellAsync(async, keyContext, concreteSubject, prot, rowKey, ownCompany, rawVal, ct);
                if (openedCell is not null)
                    ownCells.Add(openedCell);
            }
            else if (refTarget is not null)
            {
                ownCells.Add(new SetCell(prop, SetCellKind.Reference, rawVal, false, refTarget));
            }
            else
            {
                ownCells.Add(new SetCell(prop, SetCellKind.Plain, rawVal, false));
            }
        }
        ownCells.Sort(static (a, b) => a.Property.Number.CompareTo(b.Property.Number));
        var ownRow = new SetRow(concreteSubject, subjectRoot, key, IsSubject: true, [], ownCells, ownHasCompanyCol ? ownCompany : null);

        // (3) Related rows per (holder, path) entry, merged on (holder root, key).
        var entries = model.SubjectPaths.EntriesOf(subjectRootId);
        var relatedMap = new Dictionary<(EntityId RootId, string KeyText), RelatedRowBuilder>();
        var relatedOrder = new List<(EntityId RootId, string KeyText)>();
        var entriesByHolderRoot = new Dictionary<EntityId, List<SubjectPathEntry>>();

        foreach (var entry in entries)
        {
            var holder = entry.Holder;
            var holderRootId = RootOf(holder.Metadata);
            var holderRoot = model.FindEntity(holderRootId.Value) ?? holder;
            if (!entriesByHolderRoot.TryGetValue(holderRootId, out var holderEntries))
                entriesByHolderRoot[holderRootId] = holderEntries = [];
            holderEntries.Add(entry);

            var holderDenied = exportGrants?.Of(holder)?.ReadDenied;
            var grantedCols = new List<ProtectedColumn>(entry.Columns.Count);
            foreach (var col in entry.Columns)
                if (holderDenied is null || !holderDenied[col.Column])
                    grantedCols.Add(col);
            var hasExportableFiles = entry.Files.Count > 0;
            if (grantedCols.Count == 0 && !hasExportableFiles)
                continue;

            var holderKeyCol = holder.Table.Columns[holder.KeyColumns[0]].Name;
            var holderStored = holder.Table.StoredTable ?? holder.Table;
            var selectCols = new List<string>(grantedCols.Count + 2) { holderKeyCol };
            foreach (var col in grantedCols)
                selectCols.Add(holder.Table.Columns[col.Column].Name);
            var hasCompany = holderStored.CompanyColumn is not null;
            if (hasCompany)
                selectCols.Add(holderStored.CompanyColumn!);

            var condition = SubjectCondition(holder, entry.Path, 0, rowKey, filtered: false);
            var relQuery = new SpoQuery(
                holder.Table,
                condition,
                [new SpoOrdering(holderKeyCol, false)],
                null,
                null,
                selectCols);

            TraceAs(SpoTraceOperation.Query, holder);
            foreach (var relRaw in await StreamRowsAsync(async, rowScope.Unfiltered(relQuery), ct).ConfigureAwait(false))
            {
                var relKeyVal = relRaw[0]!;
                var relCompany = hasCompany && relRaw[1 + grantedCols.Count] is Guid c ? c : Guid.Empty;
                var openedCells = new List<SetCell>(grantedCols.Count);
                var omittedAny = false;

                for (var i = 0; i < grantedCols.Count; i++)
                {
                    var prot = grantedCols[i];
                    var rawVal = relRaw[1 + i];
                    var cell = await OpenExportCellAsync(async, keyContext, holder, prot, relKeyVal, relCompany, rawVal, ct);
                    if (cell is null)
                        omittedAny = true;
                    else
                        openedCells.Add(cell);
                }

                // A related file has its own attribution check. Scalar attribution alone cannot decide whether to include it.
                if (openedCells.Count == 0 && omittedAny && !hasExportableFiles)
                    continue;

                var relKeyText = BoundData.RowKeyText(relKeyVal);
                var mapKey = (holderRootId, relKeyText);
                if (!relatedMap.TryGetValue(mapKey, out var builder))
                {
                    totalRows++;
                    if (totalRows > maxRows)
                        throw new SpoObjectSpaceException(SpoObjectSpaceException.SubjectExportTooLarge, CoreMessages.ObjectSpaceSubjectExportTooLarge(subjectInfo.Metadata.ClrName, maxRows))
                        {
                            EntityName = subjectInfo.Metadata.ClrName,
                        };
                    builder = new RelatedRowBuilder(holder, holderRoot, new SpoKeyValue(relKeyVal), hasCompany ? relCompany : null);
                    relatedMap[mapKey] = builder;
                    relatedOrder.Add(mapKey);
                }
                builder.AddPath(entry.PathText);
                foreach (var cell in openedCells)
                    builder.AddCell(cell);
            }
        }

        var relatedRows = new List<SetRow>(relatedOrder.Count);
        foreach (var mapKey in relatedOrder)
            relatedRows.Add(relatedMap[mapKey].Build());

        // (4) Many-to-many link rows whose end root is in the subject's set roots (subject root or a related holder root).
        var links = new List<SetLink>();
        var seenLinks = new HashSet<(string Association, string FirstKey, string SecondKey)>();
        var setRoots = new HashSet<EntityId> { subjectRootId };
        foreach (var (rootId, _) in relatedOrder)
            setRoots.Add(rootId);

        foreach (var link in model.Links)
        {
            var firstInfo = model.FindEntity(link.First.ClrName);
            var secondInfo = model.FindEntity(link.Second.ClrName);
            if (firstInfo is null || secondInfo is null)
                continue;
            var firstRoot = RootOf(firstInfo.Metadata);
            var secondRoot = RootOf(secondInfo.Metadata);
            var firstInSet = setRoots.Contains(firstRoot);
            var secondInSet = setRoots.Contains(secondRoot);
            if (!firstInSet && !secondInSet)
                continue;

            var predicates = new List<SpoPredicate>();
            if (firstInSet)
                AddLinkEndPredicates(predicates, link.FirstColumn, firstRoot, subjectRootId, rowKey, entriesByHolderRoot);
            if (secondInSet)
                AddLinkEndPredicates(predicates, link.SecondColumn, secondRoot, subjectRootId, rowKey, entriesByHolderRoot);

            foreach (var predicate in predicates)
            {
                var linkQuery = new SpoQuery(
                    link.Table,
                    predicate,
                    [new SpoOrdering(link.FirstColumn, false), new SpoOrdering(link.SecondColumn, false)],
                    null,
                    null,
                    [link.FirstColumn, link.SecondColumn]);
                trace?.Set(SpoTraceOperation.Query, link.Table.Name);
                foreach (var linkRow in await StreamRowsAsync(async, rowScope.Unfiltered(linkQuery), ct).ConfigureAwait(false))
                {
                    var k1 = linkRow[0]!;
                    var k2 = linkRow[1]!;
                    var dedupeKey = (link.AssociationName, BoundData.RowKeyText(k1), BoundData.RowKeyText(k2));
                    if (seenLinks.Add(dedupeKey))
                        links.Add(new SetLink(link.AssociationName, firstInfo, new SpoKeyValue(k1), secondInfo, new SpoKeyValue(k2)));
                }
            }
        }

        // (5) Incoming references outside personal-data paths: SELECT key FROM holder WHERE fk = @k, minus rows already in (b) or own row.
        var subjectKeyText = BoundData.RowKeyText(rowKey);
        var references = new List<SetReference>();
        foreach (var incoming in model.SubjectPaths.IncomingOf(subjectRootId))
        {
            var holder = incoming.Holder;
            var holderRootId = RootOf(holder.Metadata);
            var holderKeyCol = holder.Table.Columns[holder.KeyColumns[0]].Name;
            var refQuery = new SpoQuery(
                holder.Table,
                new SpoComparisonPredicate(incoming.ForeignKeyColumn, SpoComparisonOperator.Equal, rowKey),
                [new SpoOrdering(holderKeyCol, false)],
                null,
                null,
                [holderKeyCol]);
            TraceAs(SpoTraceOperation.Query, holder);
            foreach (var refRow in await StreamRowsAsync(async, rowScope.Unfiltered(refQuery), ct).ConfigureAwait(false))
            {
                var refKeyVal = refRow[0]!;
                var refKeyText = BoundData.RowKeyText(refKeyVal);
                if (holderRootId == subjectRootId && string.Equals(refKeyText, subjectKeyText, StringComparison.Ordinal))
                    continue;
                if (relatedMap.ContainsKey((holderRootId, refKeyText)))
                    continue;
                references.Add(new SetReference(holder, new SpoKeyValue(refKeyVal), incoming.Association.Name));
            }
        }

        return new SubjectSet(
            concreteSubject,
            subjectRoot,
            key,
            ownHasCompanyCol ? ownCompany : null,
            ownRow,
            relatedRows,
            links,
            references,
            keyContext.AllSubjectKeyRecords());
    }

    private void AddLinkEndPredicates(
        List<SpoPredicate> predicates,
        string linkColumn,
        EntityId endRoot,
        EntityId subjectRootId,
        object rowKey,
        Dictionary<EntityId, List<SubjectPathEntry>> entriesByHolderRoot)
    {
        if (endRoot == subjectRootId)
        {
            predicates.Add(new SpoComparisonPredicate(linkColumn, SpoComparisonOperator.Equal, rowKey));
            return;
        }
        if (!entriesByHolderRoot.TryGetValue(endRoot, out var entries))
            return;
        foreach (var entry in entries)
        {
            var holder = entry.Holder;
            var holderKeyCol = holder.Table.Columns[holder.KeyColumns[0]].Name;
            var inner = rowScope.Where(holder.Table, SubjectCondition(holder, entry.Path, 0, rowKey, filtered: false), filtered: false);
            predicates.Add(new SpoSubqueryPredicate(linkColumn, holder.Table.StoredTable ?? holder.Table, holderKeyCol, inner));
        }
    }

    private async ValueTask<SetCell?> OpenExportCellAsync(
        bool async,
        SnapshotKeyContext keys,
        EntityInfo entity,
        ProtectedColumn column,
        object rowKey,
        Guid company,
        object? rawValue,
        CancellationToken ct)
    {
        var kind = column.Protection.Retain ? SetCellKind.Retained : SetCellKind.Personal;
        if (rawValue is null)
            return new SetCell(column.Property, kind, null, false);
        if (rawValue is not byte[] stored)
            return new SetCell(column.Property, kind, rawValue, false);

        var chain = TenantKeyChain ?? throw new InvalidOperationException("A model with protected fields has a key chain.");
        var keyId = ProtectionRuntime.KeyIdOf(column, stored);

        KeyRecord? record;
        if (column.Protection.Retain)
        {
            record = await keys.ResolveForRetainedAsync(async, connection, keyId, ct);
            if (record is null)
                return null; // belongs to another person or unattributed: omit
        }
        else
        {
            record = await keys.ResolveForPersonalAsync(async, connection, keyId, ct);
            if (record is null)
                return null; // not in owner's keys (unattributed or another person's live key): omit
        }

        if (record.State == KeyState.Destroyed)
            return new SetCell(column.Property, kind, null, IsErased: true);

        using var unwrapped = await chain.UnwrapRecordAsync(async, connection, KeyTenant, record, ct);
        if (unwrapped.IsDestroyed)
            return new SetCell(column.Property, kind, null, IsErased: true);

        var bound = BoundData.Create(KeyTenant, company, entity.Metadata.Id, column.Property.Number, rowKey);
        var plain = model.Protection.Open(column, stored, unwrapped, bound);
        return new SetCell(column.Property, kind, plain, IsErased: false);
    }

    private Dictionary<int, EntityInfo> BuildReferenceTargets(EntityInfo info)
    {
        var map = new Dictionary<int, EntityInfo>();
        foreach (var assoc in info.Metadata.Associations)
        {
            if (assoc.Kind == AssociationKind.Reference && assoc.ForeignKeyFieldNumbers.Count == 1
                && model.FindEntity(assoc.TargetClrType) is { } target)
                map.TryAdd(assoc.ForeignKeyFieldNumbers[0], target);
        }
        return map;
    }

    // Reads the whole statement before the caller runs another one: PostgreSQL and SQL Server allow one open reader per connection.
    private async Task<List<IReadOnlyList<object?>>> StreamRowsAsync(bool async, SpoQuery scoped, CancellationToken ct)
    {
        var list = new List<IReadOnlyList<object?>>();
        await foreach (var row in StreamQueryRowsAsync(async, scoped, ct).ConfigureAwait(false))
            list.Add(row);
        return list;
    }

    private async IAsyncEnumerable<IReadOnlyList<object?>> StreamQueryRowsAsync(
        bool async,
        SpoQuery scoped,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        if (async)
        {
            await foreach (var row in connection.StreamAsync(scoped, ct).ConfigureAwait(false))
                yield return row;
        }
        else
        {
            foreach (var row in connection.Stream(scoped))
            {
                ct.ThrowIfCancellationRequested();
                yield return row;
            }
        }
    }

    private sealed class SnapshotKeyContext
    {
        private readonly KeyChain? chain;
        private readonly Guid tenantId;
        private readonly Dictionary<Guid, KeyRecord> ownerKeys;
        private readonly Dictionary<Guid, KeyRecord?> lookedUp = [];
        private readonly Dictionary<Guid, KeyRecord> destroyedSubjectTombstones = [];

        private SnapshotKeyContext(KeyChain? chain, Guid tenantId, Dictionary<Guid, KeyRecord> ownerKeys)
        {
            this.chain = chain;
            this.tenantId = tenantId;
            this.ownerKeys = ownerKeys;
        }

        public static async ValueTask<SnapshotKeyContext> CreateAsync(
            bool async, ISpoConnection connection, KeyChain? chain, Guid tenantId, EntityId subjectRoot, object rowKey, CancellationToken ct)
        {
            var map = new Dictionary<Guid, KeyRecord>();
            if (chain is not null)
            {
                var owner = KeyStore.Slot.Person(subjectRoot, rowKey, Guid.Empty).Owner;
                foreach (var record in await chain.ListOwnerKeysAsync(async, connection, tenantId, KeyKind.Person, owner, ct))
                    map[record.Id] = record;
            }
            return new SnapshotKeyContext(chain, tenantId, map);
        }

        public async ValueTask<KeyRecord?> ResolveForPersonalAsync(bool async, ISpoConnection connection, Guid keyId, CancellationToken ct)
        {
            if (ownerKeys.TryGetValue(keyId, out var owned))
                return owned;
            var found = await FindAsync(async, connection, keyId, ct);
            // When a person's key is destroyed, its Owner is overwritten with its KeyId (KeyStore.DestroyAsync), so ListOwnerKeysAsync
            // does not return the tombstone. A destroyed Person key on the subject's path represents an erased value.
            if (found.Kind == KeyKind.Person && found.State == KeyState.Destroyed)
            {
                destroyedSubjectTombstones.TryAdd(found.Id, found);
                return found;
            }
            // Any other key (KeyKind.Unattributed, another person's live key, etc.) is not attributed to this subject: omit.
            return null;
        }

        public async ValueTask<KeyRecord?> ResolveForRetainedAsync(bool async, ISpoConnection connection, Guid keyId, CancellationToken ct)
        {
            if (ownerKeys.TryGetValue(keyId, out var owned))
                return owned;
            var found = await FindAsync(async, connection, keyId, ct);
            if (found.Kind == KeyKind.Retention)
                return found;
            if (found.Kind == KeyKind.Person && found.State == KeyState.Destroyed)
            {
                destroyedSubjectTombstones.TryAdd(found.Id, found);
                return found;
            }
            return null;
        }

        public IReadOnlyList<KeyRecord> AllSubjectKeyRecords()
        {
            if (destroyedSubjectTombstones.Count == 0)
                return [.. ownerKeys.Values];
            var all = new List<KeyRecord>(ownerKeys.Count + destroyedSubjectTombstones.Count);
            all.AddRange(ownerKeys.Values);
            foreach (var rec in destroyedSubjectTombstones.Values)
                if (!ownerKeys.ContainsKey(rec.Id))
                    all.Add(rec);
            return all;
        }

        private async ValueTask<KeyRecord> FindAsync(bool async, ISpoConnection connection, Guid keyId, CancellationToken ct)
        {
            if (!lookedUp.TryGetValue(keyId, out var found))
            {
                found = await chain!.FindKeyRecordAsync(async, connection, tenantId, keyId, ct);
                lookedUp[keyId] = found;
            }
            return found ?? throw new SpoKeyUnknownException(keyId);
        }
    }

    private sealed class RelatedRowBuilder(EntityInfo entity, EntityInfo root, SpoKeyValue key, Guid? companyId)
    {
        private readonly SortedSet<string> paths = new(StringComparer.Ordinal);
        private readonly Dictionary<int, SetCell> cells = [];

        public void AddPath(string path) => paths.Add(path);

        public void AddCell(SetCell cell) => cells.TryAdd(cell.Property.Number, cell);

        public SetRow Build() =>
            new(entity, root, key, IsSubject: false, [.. paths], [.. cells.Values.OrderBy(static c => c.Property.Number)], companyId);
    }
}
