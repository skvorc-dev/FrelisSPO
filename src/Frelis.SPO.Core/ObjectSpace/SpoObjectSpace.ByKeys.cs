using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.ObjectSpace;

// Many objects by key in one call (card P1.F6.4, D-96): the answer of GetObjectByKey for each key, read with one statement per chunk
// of the keys the identity map does not answer. Everything a keyed read applies (read grants, tenant, companies, query filters,
// soft delete, the nested chain, read audit, the fill at load) applies here.
internal sealed partial class SpoObjectSpace
{
    public IReadOnlyList<T> GetObjectsByKey<T>(IEnumerable<SpoKeyValue> keys) where T : class =>
        GetManyCoreAsync<T>(false, Listed(keys), default).GetAwaiter().GetResult();

    public Task<IReadOnlyList<T>> GetObjectsByKeyAsync<T>(IEnumerable<SpoKeyValue> keys, CancellationToken cancellationToken = default) where T : class
    {
        var listed = Listed(keys);
        cancellationToken.ThrowIfCancellationRequested();
        return GetManyCoreAsync<T>(true, listed, cancellationToken);
    }

    // Enumerated before the call starts: the sequence is the caller's code, which may read through this ObjectSpace.
    private static SpoKeyValue[] Listed(IEnumerable<SpoKeyValue> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        var listed = keys.ToArray();
        foreach (var key in listed)
            ArgumentNullException.ThrowIfNull(key, nameof(keys));
        return listed;
    }

    private async Task<IReadOnlyList<T>> GetManyCoreAsync<T>(bool async, SpoKeyValue[] keys, CancellationToken ct) where T : class
    {
        var nested = Enter(CallKind.Read, "GetObjectsByKey");
        try
        {
            ct = await BeginReadCallAsync(nested, ct, async, "GetObjectsByKeyAsync").ConfigureAwait(false);
            // Card P1.F5b.11: a source is asked in this process; no connection is opened.
            if (SourceFor(typeof(T)) is null)
                await EnsureOpenAsync(async, ct);
            var info = InfoFor(typeof(T));
            // Every key is checked before anything is read.
            foreach (var key in keys)
                if (!info.Fits(key))
                    throw new ArgumentException(CoreMessages.ObjectSpaceKeyMismatch(info.Metadata.ClrName), nameof(keys));
            CheckReadGranted(info); // D-178 (1): before the identity map and any statement
            if (keys.Length == 0)
                return [];
            if (info.IsView)
                return await ReadViewsByKeysAsync<T>(async, info, keys, ct);
            // D-135: 0 is the unset value of a generated key, never a row to find.
            var wanted = info.Metadata.KeyGeneratedByDatabase ? [.. keys.Where(static key => !IsUnsetKey(key.ValueAt(0)))] : keys;
            var misses = wanted.Distinct().Where(key => !map.ContainsKey((info.Identity, key))).ToList();
            if (misses.Count > 0)
            {
                await LoadByKeysAsync(async, info, misses, ct);
                var read = new List<object>(misses.Count);
                foreach (var key in misses)
                    if (Held<T>(info, key) is { } found)
                        read.Add(found);
                if (read.Count > 0)
                {
                    if (model.AuditReadTable is not null)
                        await RecordEntityListReadAuditAsync(async, info, "get-by-key", null, read, ct);
                    // D-180: a tracked object was filled when it was loaded; the ones read now are filled here.
                    if (FillsRelated)
                        await FillAtLoadAsync(async, read, ct);
                }
            }
            var results = new List<T>(wanted.Length);
            foreach (var key in wanted)
                if (Held<T>(info, key) is { } found)
                    results.Add(found);
            return results;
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

    // The tracked object a read by this key answers with: none when pending delete, or of another class of the hierarchy (D-84).
    private T? Held<T>(EntityInfo info, SpoKeyValue key) where T : class =>
        map.TryGetValue((info.Identity, key), out var tracked) && !tracked.PendingDelete ? tracked.Entity as T : null;

    // Brings the rows of the keys the identity map does not hold into this ObjectSpace; a key without a visible row brings nothing.
    private async Task LoadByKeysAsync(bool async, EntityInfo info, List<SpoKeyValue> keys, CancellationToken ct)
    {
        CheckLink();
        // A non-persistent ObjectSpace without a link holds only what was created in it (card P1.F5b.5).
        var source = SourceOf(info);
        if (inMemorySpace && parent is null && source is null)
            return;
        // A child asks its ancestors first, as for one key (D-82).
        if (parent is not null)
        {
            var below = new List<SpoKeyValue>(keys.Count);
            foreach (var key in keys)
            {
                if (ChainHides(info.Identity, key))
                    continue;
                if (CopyFromChain(info, key, includeNew: true, out var from) is { } copied)
                    TrackLoaded(info, copied, key, from);
                else
                    below.Add(key);
            }
            keys = below;
        }
        // Card P1.F5b.11: a registered source is asked for each key the ObjectSpaces do not hold.
        if (source is not null)
        {
            foreach (var key in keys)
                await SourceFindAsync(async, info, source, key, ct);
            return;
        }
        if (info.IsNonPersistent || keys.Count == 0)
            return;
        // The objects of one call form the list their lazy loads batch over (D-83).
        var group = keys.Count > 1 ? GroupFor(info, keys.Count) : null;
        await ReadByKeysAsync(async, info, KeyColumnOf(info), [.. keys.Select(static key => key.ValueAt(0))], hideDeleted: true, ct, group,
            traceAs: SpoTraceOperation.Get);
        group?.Close();
    }

    // An entity and a view are keyed by their Id, one column.
    private static string KeyColumnOf(EntityInfo info) => info.Table.Columns[info.KeyColumns[0]].Name;

    // A view has no identity map (card P1.F19.3): every call reads, and a key asked for twice gives the one instance of its row.
    private async Task<IReadOnlyList<T>> ReadViewsByKeysAsync<T>(bool async, EntityInfo info, SpoKeyValue[] keys, CancellationToken ct) where T : class
    {
        CheckLink();
        if (inMemorySpace && parent is null)
            return [];
        RefuseRemote("GetObjectsByKey");
        rowScope.Grants?.RefuseView(info);
        var found = new Dictionary<SpoKeyValue, T>();
        var distinct = keys.Distinct().ToList();
        var column = KeyColumnOf(info);
        var perStatement = KeysPerStatement(new SpoQuery(info.Table, null, [], null, null));
        for (var start = 0; start < distinct.Count; start += Math.Min(perStatement, distinct.Count))
        {
            Checkpoint(ct); // a statement boundary (D-81)
            TraceAs(SpoTraceOperation.Get, info);
            var chunk = new SpoKeyInPredicate([column], [.. distinct.Skip(start).Take(perStatement).Select(static key => (IReadOnlyList<object>)[key.ValueAt(0)])]);
            var query = new SpoQuery(info.Table, chunk, [], null, null);
            var rows = async ? await connection.QueryAsync(rowScope.Query(query), ct) : connection.Query(rowScope.Query(query));
            foreach (var row in rows)
                if (row is not null)
                    found[info.KeyOf(row)] = (T)MaterializeView(info, row);
        }
        // One entry for the rows read, as GetObjectByKey writes one for its row; a view has no identity map, so every call read them.
        if (found.Count > 0 && AuditsReads(info))
        {
            var read = found.Keys.Take(model.AuditOptions.ReadKeyProbeLimit)
                .Select(static key => Audit.AuditEntryBuilder.KeyTextOf([.. key.Values], key.Count)).OfType<string>().ToList();
            await RecordReadAuditAsync(async, info, "get-by-key", null, found.Count, read, ct);
        }
        var results = new List<T>(keys.Length);
        foreach (var key in keys)
            if (found.TryGetValue(key, out var item))
                results.Add(item);
        return results;
    }
}
