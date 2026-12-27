using System.Linq.Expressions;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Protection;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.ObjectSpace;

// Delayed properties (D-76, D-83, card P1.F5e.1): a [SpoDelayed] column is selected as NULL with its row and loaded here, with one keyed statement for the
// objects and the property asked for. The statement is an ordinary scoped query over the key and the column, so field access, the tenant, the companies, the
// read filter and the decryption of protected values apply to it exactly as to any read: the load has no path of its own around them.
internal sealed partial class SpoObjectSpace
{
    // The read of a delayed property that was not loaded: a sync database call, and refused where the model loads explicitly only.
    void ISpoObjectOwner.LoadDelayed(SPOLiteObject entity, int slot, string propertyName)
    {
        // Strict mode (UseExplicitLoading): nothing runs that the code did not ask for by name.
        if (ExplicitLoading)
            throw SpoNavigationNotLoadedException.ForDelayed(entity.SpoEntityName, propertyName);
        LoadDelayedCoreAsync(false, [entity], entity.GetType(), propertyName, default, byRead: true).GetAwaiter().GetResult();
    }

    public void LoadDelayed<T, TProperty>(T entity, Expression<Func<T, TProperty>> property) where T : SPOLiteObject
    {
        ArgumentNullException.ThrowIfNull(entity);
        LoadDelayedCoreAsync(false, [entity], typeof(T), DelayedName(property), default, byRead: false).GetAwaiter().GetResult();
    }

    public void LoadDelayed<T, TProperty>(IEnumerable<T> entities, Expression<Func<T, TProperty>> property) where T : SPOLiteObject
    {
        ArgumentNullException.ThrowIfNull(entities);
        LoadDelayedCoreAsync(false, [.. entities], typeof(T), DelayedName(property), default, byRead: false).GetAwaiter().GetResult();
    }

    public Task LoadDelayedAsync<T, TProperty>(T entity, Expression<Func<T, TProperty>> property, CancellationToken cancellationToken = default) where T : SPOLiteObject
    {
        ArgumentNullException.ThrowIfNull(entity);
        cancellationToken.ThrowIfCancellationRequested();
        return LoadDelayedCoreAsync(true, [entity], typeof(T), DelayedName(property), cancellationToken, byRead: false);
    }

    public Task LoadDelayedAsync<T, TProperty>(IEnumerable<T> entities, Expression<Func<T, TProperty>> property, CancellationToken cancellationToken = default) where T : SPOLiteObject
    {
        ArgumentNullException.ThrowIfNull(entities);
        cancellationToken.ThrowIfCancellationRequested();
        return LoadDelayedCoreAsync(true, [.. entities], typeof(T), DelayedName(property), cancellationToken, byRead: false);
    }

    public bool IsDelayedLoaded(SPOLiteObject obj, string propertyName)
    {
        ArgumentException.ThrowIfNullOrEmpty(propertyName);
        var nested = Enter(CallKind.Read, "IsDelayedLoaded");
        try
        {
            var tracked = TrackedOf(obj);
            var (info, entity) = (tracked.Info, tracked.Entity);
            var column = info.FindColumn(propertyName);
            if (column < 0)
                throw new ArgumentException(CoreMessages.ObjectSpaceNotAPersistentProperty(info.Metadata.ClrName, propertyName), nameof(propertyName));
            var slot = info.Slots(entity)[column];
            return slot < 0 || !entity.SpoIsDelayedUnloaded(slot);
        }
        finally
        {
            Leave(nested);
        }
    }

    // The property named by x => x.Property; anything else is outside the subset (SPO1013).
    private static string DelayedName(LambdaExpression property)
    {
        ArgumentNullException.ThrowIfNull(property);
        return property.Body is MemberExpression { Member: System.Reflection.PropertyInfo member, Expression: var owner } && owner == property.Parameters[0]
            ? member.Name
            : throw SpoQueryNotSupportedException.ForOperator("LoadDelayed");
    }

    private async Task LoadDelayedCoreAsync(bool async, IReadOnlyList<SPOLiteObject> entities, Type type, string propertyName, CancellationToken ct, bool byRead)
    {
        RefuseRemote(async ? "LoadDelayedAsync" : "LoadDelayed"); // the middle tier does not carry delayed values yet: the row travels without them
        // An object outlives its ObjectSpace; what it did not load while the ObjectSpace was open, nothing can load any more.
        if (byRead && (disposed || discarded))
            throw SpoNavigationNotLoadedException.ForDelayed(entities[0].SpoEntityName, propertyName, objectSpaceGone: true);
        var nested = Enter(CallKind.Read, "LoadDelayed");
        try
        {
            // In a browser host a sync database call would block the only thread: the typed error names the async way (P1.F5.3).
            ct = await BeginReadCallAsync(nested, ct, async, "LoadDelayedAsync").ConfigureAwait(false);
            await LoadDelayedInCallAsync(async, entities, type, propertyName, ct, byRead);
        }
        catch (Exception failure) when (LockError(failure) is { } locked)
        {
            throw locked; // D-86: the provider's lock error as the typed one, with the provider's exception inside
        }
        finally
        {
            Leave(nested);
        }
    }

    private async Task LoadDelayedInCallAsync(bool async, IReadOnlyList<SPOLiteObject> entities, Type type, string propertyName, CancellationToken ct, bool byRead)
    {
        await EnsureOpenAsync(async, ct);
        var info = InfoFor(type);
        var column = info.FindColumn(propertyName);
        if (column < 0 || Array.IndexOf(info.Delayed, column) < 0)
            throw new SpoObjectSpaceException(SpoObjectSpaceException.NotDelayed, CoreMessages.ObjectSpaceNotDelayed(info.Metadata.ClrName, propertyName));
        // Card P1.F5e.6: the delayed columns of the property's group load with it, with one statement.
        var group = info.DelayedGroupOf(column);
        // All objects are checked before anything is read, so a bad one in the list loads nothing.
        var pending = new Dictionary<SpoKeyValue, (SPOLiteObject Entity, List<int> Columns)>();
        foreach (var entity in entities)
        {
            ArgumentNullException.ThrowIfNull(entity, nameof(entities));
            if (!TryRecord(info, entity, out var tracked))
            {
                throw byRead
                    ? SpoNavigationNotLoadedException.ForDelayed(entity.SpoEntityName, propertyName)
                    : new SpoObjectSpaceException(SpoObjectSpaceException.LoadNotTracked, CoreMessages.ObjectSpaceLoadNotTracked(info.Metadata.ClrName));
            }
            var slots = info.Slots(entity);
            var slot = slots[column];
            // The stronger state: a field the context may not read is never loaded (SPO1169).
            if (slot >= 0 && entity.SpoIsNotGranted(slot))
                throw new SpoFieldNotGrantedException(info.Metadata.ClrName, propertyName);
            // Loaded, written since the load, or new: nothing to read. Another member of the group that may not be read stays unloaded.
            var wanted = group.Where(c => slots[c] is var other and >= 0 && entity.SpoIsDelayedUnloaded(other) && !entity.SpoIsNotGranted(other)).ToList();
            if (wanted.Count > 0)
                pending[tracked.Key] = (entity, wanted);
        }
        foreach (var member in group)
            PullFromAncestors(info, member, pending);
        if (pending.Count == 0)
            return;
        await ReadDelayedAsync(async, info, column, pending, byRead, ct);
    }

    // One statement per batch of keys: the key and the columns still wanted, through the row scope (tenant, companies, read filter, field access),
    // then the same opening of protected values and the same value conversion as a row of a read.
    private async Task ReadDelayedAsync(bool async, EntityInfo info, int column, Dictionary<SpoKeyValue, (SPOLiteObject Entity, List<int> Columns)> pending,
        bool byRead, CancellationToken ct)
    {
        var keyColumn = info.Table.Columns[info.KeyColumns[0]].Name;
        var read = pending.Values.SelectMany(static p => p.Columns).Distinct().Order().ToArray();
        var withCompany = NeedsRowCompanyForReadAudit(info);
        var columns = withCompany
            ? new[] { keyColumn }.Concat(read.Select(c => info.Table.Columns[c].Name)).Append(info.Table.CompanyColumn!).ToArray()
            : new[] { keyColumn }.Concat(read.Select(c => info.Table.Columns[c].Name)).ToArray();
        var keys = pending.Keys.ToList();
        var perBatch = KeysPerStatement(new SpoQuery(info.Table, null, [], null, null));
        var found = new HashSet<SpoKeyValue>();
        for (var start = 0; start < keys.Count; start += Math.Min(perBatch, keys.Count))
        {
            Checkpoint(ct); // a statement boundary (D-81)
            TraceAs(SpoTraceOperation.Load, info, new StatementCause(true, info.Metadata.ClrName + "." + info.PropertyAt(column).ClrName));
            SpoPredicate where = new SpoKeyInPredicate([keyColumn], [.. keys.Skip(start).Take(perBatch).Select(k => (IReadOnlyList<object>)[k.ValueAt(0)])]);
            var query = rowScope.Query(new SpoQuery(info.Table, where, [], null, null, columns));
            var rows = async ? await connection.QueryAsync(query, ct) : connection.Query(query);
            // The delayed projection starts with the stored key. Audit before its values are made accessible on the tracked object.
            if (AuditsReads(info) && rows.Count > 0)
            {
                if (withCompany)
                {
                    var auditRows = new (string? Key, Guid? Company)[rows.Count];
                    for (var i = 0; i < rows.Count; i++)
                        auditRows[i] = (Audit.AuditEntryBuilder.KeyTextOf([rows[i][0]], 1), rows[i][^1] as Guid?);
                    await RecordGroupedKeyReadAuditAsync(async, info, "load", null, auditRows, ct);
                }
                else
                {
                    var limit = Math.Min(rows.Count, model.AuditOptions.ReadKeyProbeLimit);
                    var readKeys = new List<string>(limit);
                    for (var i = 0; i < limit; i++)
                        if (Audit.AuditEntryBuilder.KeyTextOf([rows[i][0]], 1) is { } text)
                            readKeys.Add(text);
                    await RecordReadAuditAsync(async, info, "load", null, rows.Count, readKeys, ct);
                }
            }
            foreach (var row in rows)
            {
                // A row of the table's full width, so the opening of protected values and the value conversion are the ones of every read.
                var cells = new object?[info.Table.Columns.Count];
                cells[info.KeyColumns[0]] = row[0];
                for (var i = 0; i < read.Length; i++)
                    cells[read[i]] = row[i + 1];
                if (info.HasProtected)
                    await OpenRowAsync(async, info, cells, ct); // A delayed projection has no file-name or hierarchy columns.
                var key = info.KeyOf(cells);
                if (!pending.TryGetValue(key, out var target))
                    continue;
                found.Add(key);
                var entity = target.Entity;
                var skipped = Skipping(info, target.Columns);
                // The system path of the object: its setter only stores, and its changes stay as they are.
                entity.SpoBeginSystemWrite();
                try
                {
                    info.WriteValues(entity, cells, skipped);
                }
                finally
                {
                    entity.SpoEndSystemWrite();
                }
                foreach (var loaded in target.Columns)
                {
                    var slot = info.Slots(entity)[loaded];
                    entity.SpoClearDelayedUnloaded(slot);
                    if (cells[loaded] is ProtectedValue { Erased: true })
                        NoteErased(entity, loaded);
                    ShareWithAncestors(info, key, loaded, slot, cells);
                }
            }
        }
        // A row the context may not read, or one that is gone: reading must not return an empty value that looks like data.
        if (byRead)
            foreach (var (key, _) in pending)
                if (!found.Contains(key))
                    throw new SpoObjectSpaceException(SpoObjectSpaceException.RowMissing, CoreMessages.ObjectSpaceRowMissing(info.Metadata.ClrName), key);
    }

    // The columns a write of loaded values leaves alone: all but the ones loaded for this object.
    private static bool[] Skipping(EntityInfo info, IReadOnlyList<int> loaded)
    {
        var skipped = new bool[info.Table.Columns.Count];
        Array.Fill(skipped, true);
        foreach (var column in loaded)
            skipped[column] = false;
        return skipped;
    }

    // Card P1.F5e.5: a nested ObjectSpace takes the value an ancestor already loaded (or wrote and has not committed, as a copy of the object would have it)
    // instead of reading it again. A protected column is always read, so its opening stays on the one path.
    private void PullFromAncestors(EntityInfo info, int column, Dictionary<SpoKeyValue, (SPOLiteObject Entity, List<int> Columns)> pending)
    {
        if (parent is null || info.PropertyAt(column).IsProtected)
            return;
        var skipped = Skipping(info, [column]);
        foreach (var (key, target) in pending.ToList())
        {
            if (!target.Columns.Contains(column))
                continue;
            var entity = target.Entity;
            for (var above = parent; above is not null; above = above.parent)
            {
                if (!above.map.TryGetValue((info.Identity, key), out var record))
                    continue;
                var slot = info.Slots(entity)[column];
                if (ReferenceEquals(record.Info, info) && slot >= 0 && !record.Entity.SpoIsDelayedUnloaded(slot) && !record.Entity.SpoIsNotGranted(slot))
                {
                    var cells = new object?[info.Table.Columns.Count];
                    cells[column] = info.ToStored(column, info.ValueOf(record.Entity, column));
                    if (cells[column] is byte[] bytes)
                        cells[column] = bytes.Clone();
                    entity.SpoBeginSystemWrite();
                    try
                    {
                        info.WriteValues(entity, cells, skipped);
                    }
                    finally
                    {
                        entity.SpoEndSystemWrite();
                    }
                    entity.SpoClearDelayedUnloaded(slot);
                    target.Columns.Remove(column);
                    if (target.Columns.Count == 0)
                        pending.Remove(key);
                }
                break; // the nearest ancestor that holds the object decides
            }
        }
    }

    // Card P1.F5e.5: a nested ObjectSpace reads through its root, so the value goes to every ancestor that holds the object with the slot still not loaded
    // (and not written, not denied): one statement serves the root and every other child that copies the object later. An ancestor's own value is never replaced.
    private void ShareWithAncestors(EntityInfo info, SpoKeyValue key, int column, int slot, object?[] cells)
    {
        for (var above = parent; above is not null; above = above.parent)
        {
            if (!above.map.TryGetValue((info.Identity, key), out var record) || !ReferenceEquals(record.Info, info) || slot < 0
                || !record.Entity.SpoIsDelayedUnloaded(slot) || record.Entity.SpoIsNotGranted(slot))
                continue;
            var own = (object?[])cells.Clone();
            if (own[column] is byte[] bytes)
                own[column] = bytes.Clone(); // each object keeps an array of its own
            var skipped = new bool[info.Table.Columns.Count];
            Array.Fill(skipped, true);
            skipped[column] = false;
            record.Entity.SpoBeginSystemWrite();
            try
            {
                info.WriteValues(record.Entity, own, skipped);
            }
            finally
            {
                record.Entity.SpoEndSystemWrite();
            }
            record.Entity.SpoClearDelayedUnloaded(slot);
            if (cells[column] is ProtectedValue { Erased: true })
                above.NoteErased(record.Entity, column);
        }
    }

    // The delayed value of an object was erased (its key was destroyed): it reads as the empty value, as an erased value of a row does.
    private void NoteErased(SPOLiteObject entity, int column)
    {
        erasedColumns ??= new();
        if (erasedColumns.TryGetValue(entity, out var set))
            set.Add(column);
        else
            erasedColumns.Add(entity, [column]);
    }
}
