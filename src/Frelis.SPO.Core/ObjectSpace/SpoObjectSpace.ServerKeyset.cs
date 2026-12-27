using System.Text;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Remote;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Core.ObjectSpace;

// Keyset pages for a remote client (card P1.F26.17, D-171 (3)): the server side of ToPageAfter. The page is read like a local one (same keys, same
// "after" condition, same signed token), then answered as rows with a continuation. Cursors are the server's own: made by the server-wide key ring,
// dated, and bound to the query, the caller's scope and the caller's user id, so one user cannot use the cursor of another.
internal sealed partial class SpoObjectSpace
{
    private static readonly byte[] UserLabel = Encoding.ASCII.GetBytes("SPO-USER-1");

    private async Task<SpoRemoteRows> ServerPageAfterAsync(bool async, EntityInfo info, ServerQuery request, CancellationToken ct)
    {
        var cursor = request.Cursor!; // Safe: the caller checked.
        var size = request.Take ?? throw Invalid();
        if (size < 1)
            throw Invalid();
        return await ServerReadAsync(async, "ServerPageAfter", info, async (token, rows) =>
        {
            var query = BuildServerListQuery(info, request);
            TraceAs(Diagnostics.SpoTraceOperation.Query, info);
            var dialect = Dialect;
            // Everything that can refuse the cursor runs here, before any statement: the signature, the age, then the query and user it belongs to.
            // The field grants were checked when the query was built, so a denied field never reaches a cursor decode.
            var keys = Keyset.KeysOf(query, dialect);
            var canonical = BindToUser(QueryFingerprint.Canonical(info.Metadata.Id.Value, rowScope.Query(query), keys, SeenSecurityVersion()), Context.UserId);
            var ring = model.CursorKeys;
            var now = cursor.Time.GetUtcNow();
            var after = cursor.After is null ? null : CursorToken.Read(ring, cursor.After, canonical, keys, now, cursor.Lifetime);

            var table = Keyset.ReadTable(query);
            var width = table.Columns.Count;
            var pathKeys = keys.Where(k => Keyset.IndexOf(table, k.Column) < 0).Select(static k => k.Column).Distinct(StringComparer.Ordinal).ToList();
            if (pathKeys.Count > 0 && query.Table.ReadAs is not null)
                throw SpoQueryNotSupportedException.ForOperator(pathKeys[0]);
            var read = query with
            {
                Skip = null,
                Where = after is null ? query.Where : Both(query.Where, Keyset.After(keys, after, dialect)),
                Take = size + 1, // one row more than the page tells whether a row follows
                Columns = pathKeys.Count == 0 ? null : [.. table.Columns.Select(static c => c.Name), .. pathKeys],
            };
            var found = async ? await connection.QueryAsync(rowScope.Query(read), token) : connection.Query(rowScope.Query(read));
            await OpenRowsAsync(async, info, found, token); // D-93, card P1.F16.4

            IReadOnlyList<IReadOnlyList<object?>> pageRows = found;
            if (found.Count > size)
            {
                var last = found[size - 1];
                var values = keys.Select(k => Keyset.CursorValue(k, last[Keyset.IndexOf(table, k.Column) is var at and >= 0 ? at : width + pathKeys.IndexOf(k.Column)])).ToArray();
                rows.Continuation = CursorToken.Create(ring, canonical, values, now) ?? throw SpoCursorException.NotIssuable(info.Metadata.ClrName, info.Metadata.Id.Value);
                pageRows = [.. found.Take(size)];
            }
            if (pathKeys.Count > 0)
                pageRows = [.. pageRows.Select(row => (IReadOnlyList<object?>)[.. row.Take(width)])];

            var group = GroupFor(info, Math.Clamp(size, 1, DefaultLoadCapacity));
            var items = Shape<object?>(info, pageRows, null, group);
            group?.Close();
            if (request.RowBudget is { } budget && items.Count > budget)
                throw new SpoServerRowLimitException();
            await RecordEntityListReadAuditAsync(async, info, "cursor", query.Where, items, token);
            await AddRowsAsync(async, info, items, rows, token);
            if (request.Include is { Count: > 0 } include && items.Count > 0)
                await WithRowBudgetAsync(request.RowBudget - items.Count, () =>
                    AddIncludesAsync(async, RemoteIncludeTree(info, include), items.OfType<object>().ToList(), [], request.IncludeDeleted, rows, token));
        }, ct);
    }

    // The version a cursor is bound to: what the security package has seen for the context's tenant (read at the first database call), so a
    // cursor from before a change of the security data is refused; without the package, the context's own number.
    private long SeenSecurityVersion() =>
        (model.ContextAdmission as Model.ISpoPermissionSnapshotProvider)?.ObservedSecurityVersion(Context) ?? Context.SecurityVersion;

    // The user id is part of the query a cursor belongs to: another user's cursor is another query (NotThisQuery), whatever the filters say.
    private static byte[] BindToUser(byte[] canonical, string? userId)
    {
        var user = Encoding.UTF8.GetBytes(userId ?? string.Empty);
        var length = new byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(length, user.Length);
        return [.. canonical, .. UserLabel, .. length, .. user];
    }
}
