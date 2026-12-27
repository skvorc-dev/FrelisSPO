using System.Linq.Expressions;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Core.ObjectSpace;

// ToPageAfter (card P1.F18.4, D-91): one page after a signed cursor, by keyset. The rows are read as boxed rows, so the cursor is made from the
// last row the database returned (never from an instance the identity map holds, edited or marked for delete), and a path key can be read
// beside the entity's own columns.
internal sealed partial class SpoObjectSpace
{
    internal async Task<SpoCursorPage<T>> PageAfterAsync<T>(bool async, Type entityType, Expression expression, string? cursor, int size, bool count, CancellationToken ct,
        bool offsetForComputedSort)
    {
        var nested = Enter(CallKind.Read, "Query");
        try
        {
            ct = await BeginReadCallAsync(nested, ct, async, "ToPageAfterAsync").ConfigureAwait(false);
            await EnsureOpenAsync(async, ct);
            var remotePlan = RefuseRemoteQuery(expression, cursor, size);
            if (remotePlan is not null)
            {
                if (!FillsRelated)
                    return await RemotePageAfterAsync<T>(async, remotePlan, size, count, ct);
                // D-180: the page's objects are filled like a list's, through remote reads.
                var outer = includedForFill;
                var answeredIncludes = includedForFill = remotePlan.Query.Include is { Count: > 0 } ? [] : null;
                SpoCursorPage<T> answered;
                try
                {
                    answered = await RemotePageAfterAsync<T>(async, remotePlan, size, count, ct);
                }
                finally
                {
                    includedForFill = outer;
                }
                if (Fills(InfoFor(remotePlan.EntityType)) || answeredIncludes is { Count: > 0 })
                    await FillLoadedAsync(async, answered.Items, answeredIncludes, ct);
                return answered;
            }
            var info = InfoFor(entityType);
            TraceAs(SpoTraceOperation.Query, info);
            var dialect = (connection as ISqlDialectProvider)?.Dialect;
            // The plan holds the query definition. The fingerprint and signed cursor are checked against this call's fully scoped query.
            (var query, var terminal, var projection, var project, _, var includes, var includeDeleted, var readOnly, var ignored, info) =
                TranslateQuery(expression, info);
            if (terminal != QueryTerminal.List || projection is not null || project is not null || query.Join is not null || query.Grouping is not null)
                throw SpoQueryNotSupportedException.ForOperator("ToPageAfter");
            IgnoreFilters(info, ignored);
            CheckReadGranted(info); // D-178 (1): before any statement

            // Server collections can read a computed sort by offset. Direct cursor calls still use the standard key validation below.
            if (offsetForComputedSort && query.OrderBy.Any(static order => order.Expression is not null))
                throw SpoCursorException.NotIssuable(info.Metadata.ClrName);

            // Everything that can refuse the cursor runs here, before any statement: the signature, then the query it belongs to.
            var keys = Keyset.KeysOf(query, dialect);
            var canonical = QueryFingerprint.Canonical(info.Metadata.Id.Value, rowScope.Query(query), keys, SeenSecurityVersion());
            var ring = model.CursorKeys;
            var after = cursor is null ? null : CursorToken.Read(ring, cursor, canonical, keys);

            // A key read through a reference is selected behind the entity's own columns, which keep their positions.
            var table = Keyset.ReadTable(query);
            var width = table.Columns.Count;
            var pathKeys = keys.Where(k => Keyset.IndexOf(table, k.Column) < 0).Select(static k => k.Column).Distinct(StringComparer.Ordinal).ToList();
            // A class of a hierarchy names its columns by name, and a name can repeat across its tables: not with a key read through a reference.
            if (pathKeys.Count > 0 && query.Table.ReadAs is not null)
                throw SpoQueryNotSupportedException.ForOperator(pathKeys[0]);
            var read = query with
            {
                Where = after is null ? query.Where : Both(query.Where, Keyset.After(keys, after, dialect)),
                Take = size + 1, // one row more than the page tells whether a row follows
                Columns = pathKeys.Count == 0 ? null : [.. table.Columns.Select(static c => c.Name), .. pathKeys],
            };
            var scoped = CacheCursorSelect(rowScope.Query(read), info);
            var rows = async ? await connection.QueryAsync(scoped, ct) : connection.Query(scoped);
            await OpenRowsAsync(async, info, rows, ct); // D-93, card P1.F16.4

            string? next = null;
            IReadOnlyList<IReadOnlyList<object?>> pageRows = rows;
            if (rows.Count > size)
            {
                var last = rows[size - 1];
                var values = keys.Select(k => Keyset.CursorValue(k, last[Keyset.IndexOf(table, k.Column) is var at and >= 0 ? at : width + pathKeys.IndexOf(k.Column)])).ToArray();
                next = CursorToken.Create(ring, canonical, values) ?? throw SpoCursorException.NotIssuable(info.Metadata.ClrName);
                pageRows = [.. rows.Take(size)];
            }
            if (pathKeys.Count > 0)
                pageRows = [.. pageRows.Select(row => (IReadOnlyList<object?>)[.. row.Take(width)])];

            List<T> items;
            if (info.IsView)
            {
                items = MaterializeViews<T>(info, pageRows, rowScope.Grants?.Of(info)?.ReadDenied);
            }
            else if (readOnly)
            {
                readOnlyRows = [];
                items = ShapeReadOnly<T>(info, pageRows, readOnlyRows);
            }
            else
            {
                var group = GroupFor(info, Math.Clamp(size, 1, DefaultLoadCapacity));
                items = Shape<T>(info, pageRows, null, group);
                group?.Close();
            }
            if (model.AuditReadTable is not null && items.Count > 0)
                await RecordEntityListReadAuditAsync(async, info, "cursor", query.Where, items, ct);
            ignoringScope = null;
            List<object>? included = null;
            if (includes.Count > 0)
            {
                var outer = includedForFill;
                included = includedForFill = FillsRelated ? [] : null;
                try
                {
                    await LoadIncludesAsync(async, items.ConvertAll(static e => (object)e!), includes, includeDeleted, ct);
                }
                finally
                {
                    includedForFill = outer;
                }
            }
            // D-180: the backing-field references of the page, after its includes.
            if (Fills(info) || included is { Count: > 0 })
                await FillLoadedAsync(async, items, included, ct);

            long? total = null;
            if (count)
            {
                ct.ThrowIfCancellationRequested();
                total = async ? await connection.CountAsync(rowScope.Query(query), ct) : connection.Count(rowScope.Query(query));
            }
            return new SpoCursorPage<T>(items, size, next, total);
        }
        catch (Exception failure) when (LockError(failure) is { } locked)
        {
            throw locked; // D-86: the provider's lock error as the typed one, with the provider's exception inside
        }
        finally
        {
            readOnlyRows = null;
            ignoringScope = null;
            Leave(nested);
        }
    }

    private SpoQuery CacheCursorSelect(SpoQuery scoped, EntityInfo info)
    {
        if (scoped.Render is not null || model.StatementCache is not { } cache || scoped.References is not null || scoped.Table.Shape is not null
            || scoped.Table.ReadAs is not null || scoped.OrderBy.Any(static o => o.Expression is not null))
            return scoped;
        var shape = new StatementShapeKeyBuilder().Text("cursor-select").Operation(StatementOperation.SelectWhere)
            .Entity(info.Metadata.Id.Value).CursorSelect(scoped);
        if (!shape.TryBuildBytes(out var bytes) || bytes.Length > MaxCachedShapeLength)
        {
            cache.NoteUncacheable();
            return scoped;
        }
        var key = new StatementShapeKey(bytes);
        var entry = cache.TryGet(StatementPartition.Queries, key)
            ?? cache.Add(StatementPartition.Queries, key, new StatementCacheEntry(string.Empty, [], NewRenderSlot(cache)));
        return scoped with { Render = (SpoRenderSlot)entry.Binding! }; // This key prefix stores render slots only.
    }

    private static SpoPredicate Both(SpoPredicate? where, SpoPredicate keyset) => where is null ? keyset : new SpoAndPredicate(where, keyset);
}
