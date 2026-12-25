using System.Collections;
using System.Linq.Expressions;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Remote;
using Frelis.SPO.Core.Resources;
using Frelis.SPO.Core.Schema;

namespace Frelis.SPO.Core.ObjectSpace;

// Remote reads (card P1.F26.4, D-164): every read entry of a remote ObjectSpace sends one operation through the seam and feeds the answer into the
// code the local path runs after its rows are read, so the identity map, the load groups, the events and the lazy loads behave the same. The one
// new piece is the decoder: a wire row becomes a boxed row in column order, checked completely before any object is touched.
internal sealed partial class SpoObjectSpace
{
    /// <summary>A wire row as the boxed row of the local path: stored values in column order, the class the row is of, the columns the server withheld, and the company.</summary>
    private sealed class RemoteBoxedRow(EntityInfo info, object?[] values, bool[]? denied, Guid? company) : IReadOnlyList<object?>
    {
        public EntityInfo Info { get; } = info;
        public object?[] Values { get; } = values;
        public bool[]? Denied { get; } = denied;
        public Guid? Company { get; } = company;
        public int Count => Values.Length;
        public object? this[int index] => Values[index];
        public IEnumerator<object?> GetEnumerator() => ((IEnumerable<object?>)Values).GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => Values.GetEnumerator();
    }

    // The included rows the answer holds for the include node that loads now; the keyed-load seam takes them instead of sending a request.
    private SpoRemoteIncluded? prefetched;

    private static SpoWireException Invalid() => SpoWireException.MessageInvalid();

    // ---- Decoding ----

    /// <summary>
    /// Decodes a wire row. Fails closed (SPO1200) on anything a correct server never sends: a field the model does not know, a field twice, the key
    /// or the version among the fields, a row of another class or of an abstract class, an empty Guid key or entity id, a company that does not fit the
    /// class or is not one of the active companies, a withheld field that is also sent or cannot be withheld, a missing field that a field access
    /// cannot withhold (key, version, system fields, and every property that cannot throw on a withheld read, references included).
    /// </summary>
    private RemoteBoxedRow BoxRow(EntityInfo asked, SpoRemoteRow row, bool rejectDeleted = false, bool exactClass = false)
    {
        var info = asked;
        if (row.Entity is { } id && id != asked.Metadata.Id.Value)
        {
            if (exactClass || asked.Levels is null || model.FindEntity(id) is not { } concrete || concrete.Identity != asked.Identity || !model.ClassesOf(asked).Contains(concrete))
                throw Invalid();
            info = concrete;
        }
        // A row is of a class that can have objects: an abstract class of a hierarchy never has a row of its own (card P1.F26.21).
        if (!info.IsUsable)
            throw Invalid();
        var properties = info.ColumnProperties;
        var values = new object?[properties.Count];
        var present = new bool[properties.Count];
        var keyColumn = info.KeyColumns[0];
        foreach (var field in row.Fields)
        {
            var column = info.FindColumnByNumber(field.Number);
            if (column < 0 || present[column] || column == keyColumn || (info.HasVersion && column == info.VersionColumn))
                throw Invalid();
            present[column] = true;
            values[column] = info.ToStored(column, field.Value.ToClr(properties[column]));
        }
        values[keyColumn] = RowKey(info, row);
        present[keyColumn] = true;
        if (info.HasVersion)
        {
            values[info.VersionColumn] = row.Version ?? throw Invalid();
            present[info.VersionColumn] = true;
        }
        CheckRowCompany(info, row, required: true);
        WithheldColumns(info, row, present);
        bool[]? denied = null;
        for (var column = 0; column < present.Length; column++)
        {
            if (present[column])
                continue;
            // The same rule as a field access of a local ObjectSpace (SPO1170): only a property whose getter guards a withheld read may be absent.
            if (!Withholdable(info, properties[column]))
                throw Invalid();
            (denied ??= new bool[present.Length])[column] = true;
        }
        if (rejectDeleted && info.HasSoftDelete && values[info.IsDeletedColumn] is true)
            throw Invalid(); // the server filters deleted rows; one that arrives would load as a live object
        return new RemoteBoxedRow(info, values, denied, row.Company);
    }

    // A field a field access can deny the read of: an application field whose getter throws on it (a value type member: the getter of its value).
    private bool Withholdable(EntityInfo info, PropertyMetadata property) => !BaseFieldNumbers.IsSystem(property.Number) && model.GuardsReads(info, property);

    // The key of an answer row: of the key's type, never null nor the empty Guid. An empty text key is a row the database holds (written by other
    // code), which a local ObjectSpace loads and keeps saving; so does a remote one (card P1.F26.24). Only a new object needs a non-empty key (KEY-01).
    private static object RowKey(EntityInfo info, SpoRemoteRow row)
    {
        var key = row.Key.ToClr(info.ColumnProperties[info.KeyColumns[0]]);
        return key is null || (key is Guid guid && guid == Guid.Empty) ? throw Invalid() : key;
    }

    // The company of an answer row: present exactly for a company-owned class where the row must carry it, never empty, and one of the active companies.
    private void CheckRowCompany(EntityInfo info, SpoRemoteRow row, bool required)
    {
        var owned = info.Table.CompanyColumn is not null;
        if (row.Company is { } company)
        {
            if (!owned || company == Guid.Empty || !rowScope.IsActive(company))
                throw Invalid();
        }
        else if (owned && required)
        {
            throw Invalid();
        }
    }

    // The columns a row lists as withheld (card P1.F26.21): each a field of the class, once, not also sent, and one a field access can withhold.
    // In a read row a withheld field is absent anyway; the list matters where absence means unchanged (a saved entry of a commit answer).
    private List<int>? WithheldColumns(EntityInfo info, SpoRemoteRow row, bool[]? present)
    {
        if (row.Withheld is not { } numbers)
            return null;
        var columns = new List<int>(numbers.Count);
        foreach (var number in numbers)
        {
            var column = info.FindColumnByNumber(number);
            if (column < 0 || columns.Contains(column) || (present is not null && present[column]) || !Withholdable(info, info.ColumnProperties[column]))
                throw Invalid();
            columns.Add(column);
        }
        return columns;
    }

    private List<IReadOnlyList<object?>> BoxRows(EntityInfo asked, IReadOnlyList<SpoRemoteRow> rows, bool rejectDeleted = false)
    {
        var boxed = new List<IReadOnlyList<object?>>(rows.Count);
        foreach (var row in rows)
            boxed.Add(BoxRow(asked, row, rejectDeleted));
        return boxed;
    }

    // Applies a decoded row while loading: the values the server sent, the mark of the slots it withheld (built for this row: a shared array would
    // be changed under other objects), and the company of the row.
    private void WriteRemoteRow(EntityInfo info, SPOLiteObject entity, RemoteBoxedRow row)
    {
        info.WriteValues(entity, row.Values, row.Denied);
        entity.SpoSetNotGranted(row.Denied is null ? null : NotGrantedBits(info, entity, row.Denied));
        if (row.Company is { } company)
            CompaniesW.AddOrUpdate(entity, company);
    }

    private static ulong[] NotGrantedBits(EntityInfo info, SPOLiteObject entity, bool[] denied)
    {
        var slots = info.Slots(entity);
        var bits = new ulong[(slots.Max() >> 6) + 1];
        for (var column = 0; column < denied.Length; column++)
            if (denied[column] && slots[column] is var slot and >= 0)
                bits[slot >> 6] |= 1UL << (slot & 63);
        return bits;
    }

    // Shapes decoded rows as the local path shapes boxed rows: through the identity map, or as read-only objects.
    private List<T> ShapeRemote<T>(EntityInfo info, List<IReadOnlyList<object?>> rows, LoadGroup? group) =>
        readOnlyRows is { } scope ? ShapeReadOnly<T>(info, rows, scope) : Shape<T>(info, rows, null, group);

    private async ValueTask<SpoRemoteRows> SendReadAsync(bool async, SpoRemoteRead read, CancellationToken ct)
    {
        Checkpoint(ct);
        return await remote!.ReadAsync(async, read, RemoteSendToken(ct)).ConfigureAwait(false);
    }

    // ---- Lists, pages, first and single ----

    private async Task<List<T>> RemoteListAsync<T>(bool async, RemoteQueryPlan plan, CancellationToken ct)
    {
        var info = InfoFor(plan.EntityType);
        var query = plan.Query;
        var answer = await SendReadAsync(async, new SpoRemoteQueryRead { Query = query }, ct);
        if (plan.Projection is { } projection)
            return Projected(projection, answer).ConvertAll(static v => (T)v!);
        if (query.ReadOnly)
            readOnlyRows = [];
        var group = GroupFor(info, query.Take is { } take ? Math.Clamp(take, 1, DefaultLoadCapacity) : DefaultLoadCapacity);
        var shaped = ShapeRemote<T>(info, BoxRows(info, answer.Rows, rejectDeleted: !query.IncludeDeleted && !query.OnlyDeleted), group);
        group?.Close();
        if (query.Include is { Count: > 0 } include)
            await LoadRemoteIncludesAsync(async, shaped.ConvertAll(static e => (object)e!), RemoteIncludeTree(info, include), answer.Included, query.IncludeDeleted, ct, []);
        return shaped;
    }

    private static List<object?> Projected(RemoteProjection projection, SpoRemoteRows answer)
    {
        if (answer.Values is null)
            throw Invalid();
        var results = new List<object?>(answer.Values.Count);
        foreach (var row in answer.Values)
        {
            if (row.Count != projection.Columns.Count)
                throw Invalid();
            var values = new object?[row.Count];
            for (var i = 0; i < values.Length; i++)
            {
                var column = projection.Columns[i];
                // A path through a reference reads as null when the reference is missing.
                values[i] = column.ComputedType is { } computed ? row[i].ToClr(computed)
                    : column.Path.Count > 1 ? row[i].ToClr(SpoWireType.Of(column.Property!) with { IsNullable = true })
                    : row[i].ToClr(column.Property!);
            }
            results.Add(projection.Build(values));
        }
        return results;
    }

    private async Task<TResult> RemoteScalarAsync<TResult>(bool async, RemoteQueryPlan plan, CancellationToken ct, bool all = false, bool elementAt = false)
    {
        var info = InfoFor(plan.EntityType);
        var query = plan.Query;
        var terminal = Enum.Parse<QueryTerminal>(query.Terminal.ToString());
        switch (terminal)
        {
            case QueryTerminal.Count or QueryTerminal.LongCount or QueryTerminal.Any or QueryTerminal.Sum or QueryTerminal.Min or QueryTerminal.Max or QueryTerminal.Average:
                Checkpoint(ct);
                var raw = await remote!.ScalarAsync(async, query, RemoteSendToken(ct)).ConfigureAwait(false);
                var scalar = DecodeScalar(info, query, terminal, raw);
                return (TResult)(all ? !(bool)scalar! : scalar)!;
            case QueryTerminal.List:
                throw SpoQueryNotSupportedException.ForOperator(nameof(Queryable));
        }

        var single = terminal is QueryTerminal.Single or QueryTerminal.SingleOrDefault;
        var projection = plan.Projection;
        if (query.ReadOnly && projection is null)
            readOnlyRows = [];
        // Entities pending delete are dropped after the read, so one row more is read for each of them, as locally.
        var limit = (single ? 2 : 1) + (projection is null && readOnlyRows is null ? PendingDeletesOf(info) : 0);
        var answer = await SendReadAsync(async, new SpoRemoteQueryRead { Query = query with { Terminal = SpoRemoteTerminal.List, Take = Math.Min(query.Take ?? limit, limit) } }, ct);
        object? result;
        if (projection is not null)
        {
            var projected = Projected(projection, answer);
            if (projected.Count == 0)
                return terminal is QueryTerminal.First or QueryTerminal.Single ? throw EmptyTerminal(elementAt) : default!;
            if (single && projected.Count > 1)
                throw new InvalidOperationException(CoreMessages.QuerySequenceMoreThanOne);
            return (TResult)projected[0]!;
        }
        var found = ShapeRemote<object?>(info, BoxRows(info, answer.Rows, rejectDeleted: !query.IncludeDeleted && !query.OnlyDeleted), GroupFor(info, limit));
        if (found.Count == 0)
            result = terminal is QueryTerminal.First or QueryTerminal.Single ? throw EmptyTerminal(elementAt) : null;
        else if (single && found.Count > 1)
            throw new InvalidOperationException(CoreMessages.QuerySequenceMoreThanOne);
        else
            result = found[0];
        // One object, returned on its own: it batches with no list any more (D-83).
        if (grouped && readOnlyRows is null && result is SPOLiteObject alone)
            Ungroup(TrackedOf(alone));
        if (query.Include is { Count: > 0 } include && found.Count > 0)
            await LoadRemoteIncludesAsync(async, [found[0]!], RemoteIncludeTree(info, include), answer.Included, query.IncludeDeleted, ct, []);
        return (TResult)result!;
    }

    // The wire type of a scalar answer, from the terminal and the field it reads: Sum over integers travels as long, Average as double (decimal for decimal).
    private object? DecodeScalar(EntityInfo info, SpoRemoteQuery query, QueryTerminal terminal, object? raw)
    {
        var value = raw is SpoWireValue wire ? wire : SpoWireValue.From(raw);
        switch (terminal)
        {
            case QueryTerminal.Count:
                return value.ToClr(SpoWireType.Of(typeof(int)));
            case QueryTerminal.LongCount:
                return value.ToClr(SpoWireType.Of(typeof(long)));
            case QueryTerminal.Any:
                return value.ToClr(SpoWireType.Of(typeof(bool)));
        }
        if (query.TerminalPath is not [var number])
            throw Invalid();
        var column = info.FindColumnByNumber(number);
        if (column < 0)
            throw Invalid();
        var property = info.PropertyAt(column);
        var kind = SpoWireType.Of(property).Kind;
        var type = terminal switch
        {
            QueryTerminal.Sum => new SpoWireType(kind is SpoWireKind.Int32 or SpoWireKind.Int64 ? SpoWireKind.Int64 : kind, null, true),
            QueryTerminal.Average => new SpoWireType(kind == SpoWireKind.Decimal ? SpoWireKind.Decimal : SpoWireKind.Double, null, true),
            _ => new SpoWireType(kind, null, true),
        };
        return Aggregated(property, terminal, value.ToClr(type));
    }

    private async Task<SpoCursorPage<T>> RemotePageAfterAsync<T>(bool async, RemoteQueryPlan plan, int size, bool count, CancellationToken ct)
    {
        var info = InfoFor(plan.EntityType);
        var query = plan.Query;
        var answer = await SendReadAsync(async, new SpoRemoteQueryRead { Query = query }, ct);
        if (answer.Rows.Count > size)
            throw Invalid();
        var rows = BoxRows(info, answer.Rows, rejectDeleted: !query.IncludeDeleted && !query.OnlyDeleted);
        List<T> items;
        if (query.ReadOnly)
        {
            readOnlyRows = [];
            items = ShapeReadOnly<T>(info, rows, readOnlyRows);
        }
        else
        {
            var group = GroupFor(info, Math.Clamp(size, 1, DefaultLoadCapacity));
            items = Shape<T>(info, rows, null, group);
            group?.Close();
        }
        if (query.Include is { Count: > 0 } include)
            await LoadRemoteIncludesAsync(async, items.ConvertAll(static e => (object)e!), RemoteIncludeTree(info, include), answer.Included, query.IncludeDeleted, ct, []);
        long? total = null;
        if (count)
        {
            ct.ThrowIfCancellationRequested();
            var counted = query with { After = null, Take = null, Skip = null, Sort = null, Include = null, Keyset = false, Terminal = SpoRemoteTerminal.LongCount };
            total = (long)DecodeScalar(info, counted, QueryTerminal.LongCount, await remote!.ScalarAsync(async, counted, RemoteSendToken(ct)).ConfigureAwait(false))!;
        }
        return new SpoCursorPage<T>(items, size, answer.Continuation, total);
    }

    // FindObject: the identity map first for a plain key, then the first match by key order. Card P1.F26.24b: the key is sent as the sort, because
    // the server orders a Take alone by nothing (D-170) and FindObject's first match is the one with the smallest key, as locally.
    private async Task<T?> FindRemoteAsync<T>(bool async, EntityInfo info, Expression<Func<T, bool>>? predicate, SpoFilter? filter, CancellationToken ct) where T : class
    {
        object? keyValue = null;
        if (filter is not null)
        {
            if (filter.Root is SpoFilterComparison { Field: "Id", Operator: SpoComparisonOperator.Equal, Value: SpoFilterLiteral { Value: var literal } })
                keyValue = literal;
        }
        else if (FindShape.TryScan(predicate!, info, out var shape))
        {
            keyValue = shape.KeyValue;
        }
        if (keyValue is not null && TrackedByKey<T>(info, keyValue, out var hit))
            return hit;
        IQueryable<T> source = new SpoQueryable<T>(this, typeof(T));
        source = filter is not null ? source.Where(filter) : source.Where(predicate!);
        var query = RemoteQueryEncoder.Encode(source.Expression, model.FindEntity).Query;
        var byKey = new SpoRemoteSort { Path = [info.PropertyAt(info.KeyColumns[0]).Number] };
        var answer = await SendReadAsync(async, new SpoRemoteQueryRead { Query = query with { Sort = [byKey], Take = 1 + PendingDeletesOf(info) } }, ct);
        var found = ShapeRemote<T>(info, BoxRows(info, answer.Rows, rejectDeleted: true), null);
        if (found.Count == 0)
            return null;
        if (grouped && found[0] is SPOLiteObject alone)
            Ungroup(TrackedOf(alone));
        return found[0];
    }

    // ---- Includes ----

    private List<IncludeNode> RemoteIncludeTree(EntityInfo root, IReadOnlyList<IReadOnlyList<string>> paths)
    {
        var nodes = new List<IncludeNode>();
        foreach (var path in paths)
        {
            var level = nodes;
            var owner = root;
            foreach (var name in path)
            {
                var node = level.Find(n => n.Association.Name == name);
                if (node is null)
                {
                    var association = owner.Metadata.Associations.FirstOrDefault(a => a.Name == name) ?? throw Invalid();
                    level.Add(node = new IncludeNode(association, owner, InfoFor(association.TargetClrType)));
                }
                level = node.Children;
                owner = node.TargetInfo;
            }
        }
        return nodes;
    }

    // Every node of the include tree is loaded from the rows the answer holds for its path, through the same fix-up code as a keyed load.
    private async Task LoadRemoteIncludesAsync(bool async, IReadOnlyList<object> roots, List<IncludeNode> nodes, IReadOnlyList<SpoRemoteIncluded>? included,
        bool includeDeleted, CancellationToken ct, string[] prefix)
    {
        if (roots.Count == 0)
            return;
        foreach (var node in nodes)
        {
            string[] path = [.. prefix, node.Association.Name];
            prefetched = included?.FirstOrDefault(i => i.Path.SequenceEqual(path, StringComparer.Ordinal)) ?? throw Invalid();
            List<object> loaded;
            try
            {
                loaded = await LoadAssociationAsync(async, node.OwnerInfo, node.Association, node.TargetInfo, roots, includeDeleted, ct);
            }
            finally
            {
                prefetched = null;
            }
            await LoadRemoteIncludesAsync(async, loaded, node.Children, included, includeDeleted, ct, path);
        }
    }

    // ---- Keyed loads, links, get, refresh ----

    // The keyed-load read: a reference's targets by their keys (refresh), a collection's children by their owners' keys (load).
    private async Task<List<object?>> ReadByKeysRemoteAsync(
        bool async, EntityInfo target, IReadOnlyList<object> keys, bool hideDeleted, CancellationToken ct, LoadGroup? group, EntityInfo? ownerInfo, AssociationMetadata? association)
    {
        var rows = new List<object?>();
        if (prefetched is { } included)
        {
            prefetched = null;
            var boxed = BoxRows(target, included.Rows, hideDeleted && target.HasSoftDelete);
            rows.AddRange(ShapeRemote<object?>(target, boxed, group));
            if (association is not null)
                return rows;
            // A reference's targets are named by the keys the owners hold in memory: a tracked owner whose reference changed and is not saved names a
            // target the server's include did not read, so that key is read as a keyed load reads it, as locally (card P1.F26.23).
            var read = boxed.Select(static row => ((RemoteBoxedRow)row).Info.KeyOf(row).ValueAt(0)).ToHashSet();
            keys = [.. keys.Where(key => !read.Contains(key))];
            if (keys.Count == 0)
                return rows;
        }
        var perBatch = Math.Max(1, RemoteSession!.Limits.MaxInItems);
        for (var start = 0; start < keys.Count; start += perBatch)
        {
            var chunk = keys.Skip(start).Take(perBatch).Select(k => KeyValue(association is null || ownerInfo is null ? target : ownerInfo, k)).ToList();
            SpoRemoteRead read = association is null || ownerInfo is null
                ? new SpoRemoteRefresh { Entity = target.Metadata.Id.Value, Keys = chunk }
                : new SpoRemoteLoad { Entity = ownerInfo.Metadata.Id.Value, Association = association.Name, OwnerKeys = chunk, IncludeDeleted = !hideDeleted };
            var answer = await SendReadAsync(async, read, ct);
            // A load's answer holds no deleted row when they are hidden. A refresh answers with the current rows, deleted ones included, so a
            // get of many keys (card P1.F6.4) drops those here.
            var received = BoxRows(target, answer.Rows, hideDeleted && target.HasSoftDelete && read is SpoRemoteLoad);
            if (hideDeleted && read is SpoRemoteRefresh)
                received.RemoveAll(static row => ((RemoteBoxedRow)row) is { Info: { HasSoftDelete: true } info } boxed && boxed[info.IsDeletedColumn] is true);
            rows.AddRange(ShapeRemote<object?>(target, received, group));
        }
        return rows;
    }

    // One chunk of a many-to-many load: the items with the key of the owner each is linked to, in the order of the rows (by target key).
    private async Task<List<(object Item, object OwnerKey)>> ReadLinkedRemoteAsync(
        bool async, EntityInfo ownerInfo, AssociationMetadata association, EntityInfo target, List<object> ownerKeys, bool hideDeleted, LoadGroup? group, CancellationToken ct)
    {
        SpoRemoteRows answer;
        if (prefetched is { } included)
        {
            prefetched = null;
            answer = new SpoRemoteRows { Rows = included.Rows, Links = included.Links };
        }
        else
        {
            answer = await SendReadAsync(async, new SpoRemoteLoad
            {
                Entity = ownerInfo.Metadata.Id.Value,
                Association = association.Name,
                OwnerKeys = [.. ownerKeys.Select(k => KeyValue(ownerInfo, k))],
                IncludeDeleted = !hideDeleted,
            }, ct);
        }
        var ownerKeyProperty = ownerInfo.PropertyAt(ownerInfo.KeyColumns[0]);
        var targetKeyProperty = target.PropertyAt(target.KeyColumns[0]);
        var wanted = new HashSet<object>(ownerKeys);
        var owners = new Dictionary<object, List<object>>();
        foreach (var pair in answer.Links ?? [])
        {
            if (pair.Count != 2 || pair[0].ToClr(ownerKeyProperty) is not { } ownerKey || pair[1].ToClr(targetKeyProperty) is not { } targetKey || !wanted.Contains(ownerKey))
                throw Invalid();
            if (!owners.TryGetValue(targetKey, out var list))
                owners[targetKey] = list = [];
            list.Add(ownerKey);
        }
        var shaped = ShapeRemote<object?>(target, BoxRows(target, answer.Rows, hideDeleted), group);
        var result = new List<(object, object)>(shaped.Count);
        foreach (var item in shaped)
        {
            if (item is null || !owners.TryGetValue(InfoFor(item.GetType()).KeyOf(item).ValueAt(0), out var linkedTo))
                continue;
            foreach (var ownerKey in linkedTo)
                result.Add((item, ownerKey));
        }
        return result;
    }

    // The JSON writer would put another character in the place of a lone surrogate, and the server would look for that key.
    private static SpoWireValue KeyValue(EntityInfo info, object? key)
    {
        UnicodeText.Refuse(key, info.Table.Name, info.Table.Columns[info.KeyColumns[0]].Name);
        return SpoWireValue.From(key);
    }

    // Get by key: null when there is no visible row or it is soft-deleted, as locally.
    private async Task<SPOLiteObject?> ReadByKeyRemoteAsync(bool async, EntityInfo info, SpoKeyValue key, CancellationToken ct, bool exactClass)
    {
        var row = await ReadVisibleRowRemoteAsync(async, info, key, ct);
        if (row is null || (exactClass && !ReferenceEquals(info, row.Info)))
            return null;
        var entity = Materialize(row.Info, row, deferLoaded: true);
        return TrackLoaded(row.Info, entity, key);
    }

    private async Task<RemoteBoxedRow?> ReadVisibleRowRemoteAsync(bool async, EntityInfo info, SpoKeyValue key, CancellationToken ct)
    {
        if (info.KeyColumns.Count != 1)
            throw Refused("a composite key");
        var answer = await SendReadAsync(async, new SpoRemoteGet { Entity = info.Metadata.Id.Value, Key = KeyValue(info, key.ValueAt(0)) }, ct);
        if (answer.Rows.Count == 0)
            return null;
        if (answer.Rows.Count != 1)
            throw Invalid();
        var boxed = BoxRow(info, answer.Rows[0]);
        if (!info.KeyOf(boxed).Equals(key))
            throw Invalid();
        return boxed.Info.HasSoftDelete && boxed[boxed.Info.IsDeletedColumn] is true ? null : boxed;
    }

    // The current row of one stored object, deleted rows included (Reload, the company of a row); null when it is gone or hidden.
    private async Task<RemoteBoxedRow?> ReadRemoteRowAsync(bool async, EntityInfo info, SpoKeyValue key, CancellationToken ct)
    {
        var answer = await SendReadAsync(async, new SpoRemoteRefresh { Entity = info.Metadata.Id.Value, Keys = [KeyValue(info, key.ValueAt(0))] }, ct);
        if (answer.Rows.Count == 0)
            return null;
        if (answer.Rows.Count != 1)
            throw Invalid();
        var boxed = BoxRow(info, answer.Rows[0], exactClass: false);
        // A row of another class of the hierarchy is not the row of this object.
        return info.KeyOf(boxed).Equals(key) ? boxed : throw Invalid();
    }

    // Refresh of one chunk of keys of one class: every row is decoded here, before the refresh touches any object.
    private async Task<List<(Tracked Owner, IReadOnlyList<object?> Row)>> RefreshRemoteAsync(
        bool async, EntityInfo info, List<SpoKeyValue> keys, Dictionary<SpoKeyValue, Tracked> byKey, CancellationToken ct)
    {
        var answer = await SendReadAsync(async, new SpoRemoteRefresh { Entity = info.Metadata.Id.Value, Keys = [.. keys.Select(k => KeyValue(info, k.ValueAt(0)))] }, ct);
        var rows = new List<(Tracked, IReadOnlyList<object?>)>(answer.Rows.Count);
        var seen = new HashSet<SpoKeyValue>();
        foreach (var wire in answer.Rows)
        {
            var boxed = BoxRow(info, wire);
            var key = info.KeyOf(boxed);
            if (!keys.Contains(key) || !seen.Add(key))
                throw Invalid();
            // Another class of a hierarchy is not the row of the tracked object: it counts as gone, as locally.
            if (ReferenceEquals(boxed.Info, byKey[key].Info))
                rows.Add((byKey[key], boxed));
        }
        return rows;
    }
}
