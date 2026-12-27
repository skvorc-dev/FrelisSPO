using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.ObjectSpace;

// Row locks (D-86, card P1.F7.3): GetForUpdate reads a row by its key and locks it until the transaction ends.
internal sealed partial class SpoObjectSpace
{
    public T? GetForUpdate<T>(SpoKeyValue key, SpoLockMode mode, SpoLockWait? wait = null) where T : SPOLiteObject =>
        GetForUpdateCoreAsync<T>(false, key, mode, wait, default).GetAwaiter().GetResult();

    public Task<T?> GetForUpdateAsync<T>(SpoKeyValue key, SpoLockMode mode, SpoLockWait? wait = null, CancellationToken cancellationToken = default) where T : SPOLiteObject
    {
        cancellationToken.ThrowIfCancellationRequested();
        return GetForUpdateCoreAsync<T>(true, key, mode, wait, cancellationToken);
    }

    private async Task<T?> GetForUpdateCoreAsync<T>(bool async, SpoKeyValue key, SpoLockMode mode, SpoLockWait? wait, CancellationToken ct) where T : SPOLiteObject
    {
        RefuseRemote("GetForUpdate");
        RefuseNested("GetForUpdate");
        ArgumentNullException.ThrowIfNull(key);
        if (!Enum.IsDefined(mode))
            throw new ArgumentOutOfRangeException(nameof(mode));
        // A read for the rules of D-123: allowed from OnSavingServer, where the commit's transaction is open.
        var nested = Enter(CallKind.Read, "GetForUpdate");
        EntityInfo? asked = null;
        try
        {
            ct = await BeginReadCallAsync(nested, ct, async, "GetForUpdateAsync").ConfigureAwait(false);
            await EnsureOpenAsync(async, ct);
            // Fail closed before anything is read: a provider that cannot keep the promise of the mode does not get to ignore it.
            var locks = connection as IRowLockConnection;
            if (mode != SpoLockMode.None && (locks is null || !model.Provider.Capabilities.Contains(SpoCapability.RowLocks)))
                throw new SpoCapabilityMissingException(SpoCapability.RowLocks, model.Provider.Name);
            var info = asked = InfoFor(typeof(T));
            if (!info.Fits(key))
                throw new ArgumentException(CoreMessages.ObjectSpaceKeyMismatch(info.Metadata.ClrName), nameof(key));
            CheckReadGranted(info); // D-178 (1): before the identity map and any statement
            // A lock lives as long as its transaction: without one that outlives this call it would be gone when the call returns.
            if (block is null && RootSpace.userCode != UserCode.Server)
                throw new SpoObjectSpaceException(SpoObjectSpaceException.LockOutsideTransaction, CoreMessages.ObjectSpaceLockOutsideTransaction);

            map.TryGetValue((info.Identity, key), out var tracked);
            // D-84, card P1.F2b.5: an object of another class of the hierarchy under this key is not found for this class.
            if (tracked is not null && tracked.Entity is not T)
                return null;
            if (tracked is not null)
                info = asked = tracked.Info;
            var name = info.Metadata.ClrName;
            // A new object the transaction has not written has no row to lock.
            if (tracked is { IsNew: true })
                return tracked.PendingDelete ? null : (T)tracked.Entity;

            TraceAs(SpoTraceOperation.Get, info);
            IReadOnlyList<object?>? row;
            Guid? loadedCompany = null;
            var withCompany = NeedsRowCompanyForReadAudit(info);
            SpoLockWait? lockWait = null;
            if (mode == SpoLockMode.None)
            {
                if (withCompany)
                    (row, loadedCompany) = async ? await rowScope.ReadRowWithCompanyAsync(connection, info.Table, key, ct) : rowScope.ReadRowWithCompany(connection, info.Table, key);
                else
                    row = async ? await rowScope.ReadRowAsync(connection, info.Table, key, ct) : rowScope.ReadRow(connection, info.Table, key);
            }
            else
            {
                // Without a wait of its own the call waits what its block waits; outside a block, the model's lock wait.
                var bound = wait ?? new SpoLockWait(block?.LockWait ?? model.LockWait);
                lockWait = bound;
                // Safe: checked above for every mode but None.
                if (withCompany)
                    (row, loadedCompany) = async ? await rowScope.ReadRowLockedWithCompanyAsync(locks!, info.Table, key, mode, bound, ct) : rowScope.ReadRowLockedWithCompany(locks!, info.Table, key, mode, bound);
                else
                    row = async ? await rowScope.ReadRowLockedAsync(locks!, info.Table, key, mode, bound, ct) : rowScope.ReadRowLocked(locks!, info.Table, key, mode, bound);
            }

            await OpenRowAsync(async, info, row, ct); // D-93, card P1.F16.4
            if (tracked is null)
                (info, row) = Concrete(info, row);
            else
                row = RowOf(info, row);
            // Card P1.F2b.10: the read locked the root row. A class without a version check can change a row of its own tables without
            // writing the root's, so once the concrete class is known its own-table rows are locked too, root first, in level order.
            if (lockWait is { } held && row is not null && !info.HasVersion && info.Levels is { Count: > 1 } levels)
                for (var level = 1; level < levels.Count; level++)
                {
                    Checkpoint(ct); // a statement boundary (D-81)
                    await rowScope.LockLevelRowAsync(async, locks!, levels[level].Table, key, mode, held, ct);
                }
            if (tracked is null)
            {
                // Only an entity that keeps soft delete has the flag; a hidden row creates no instance (it stays locked all the same).
                if (row is null || (info.HasSoftDelete && row[info.IsDeletedColumn] is true))
                    return null;
                var locked = TrackLoaded(info, Materialize(info, row, deferLoaded: true), key);
                if (loadedCompany is { } company)
                    CompaniesW.AddOrUpdate(locked, company);
                await RecordLockedReadAsync(async, info, locked, loadedCompany, ct);
                if (Fills(info))
                    await FillAtLoadAsync(async, [locked], ct); // D-180: on the transaction that holds the lock
                return (T)locked;
            }

            var entity = tracked.Entity;
            // Marked for delete: not found, as for GetObjectByKey; the row, while it exists, is locked.
            if (tracked.PendingDelete)
                return null;

            if (!entity.SpoHasChanges && !tracked.PendingRestore && !IsWrittenInBlock(entity))
            {
                // Nothing of the user's is on the object: it takes the values of the row that is now locked.
                if (row is null || !IsVisible(tracked, row))
                {
                    LeaveBecauseRowIsGone(tracked);
                    return null;
                }
                RefreshFromRow(tracked, row);
                if (loadedCompany is { } refreshedCompany)
                    CompaniesW.AddOrUpdate(entity, refreshedCompany);
                await RecordLockedReadAsync(async, info, entity, loadedCompany, ct);
                return (T)entity;
            }

            // The object has changes, or the running block wrote it: it is not reloaded. The locked row must still be the one the
            // object was read or written with; a change is never dropped silently (D-30).
            if (row is null)
                throw info.HasVersion
                    ? new SpoConcurrencyException(name, key, entity)
                    : new SpoObjectSpaceException(SpoObjectSpaceException.RowMissing, CoreMessages.ObjectSpaceRowMissing(name), key);
            if (info.HasVersion && Convert.ToInt64(row[info.VersionColumn], System.Globalization.CultureInfo.InvariantCulture) != entity.SystemVersion)
                throw new SpoConcurrencyException(name, key, entity);
            return (T)entity;
        }
        catch (Exception failure) when (LockError(failure) is { } locked)
        {
            // D-92, card P1.F15.5: written when the block has ended, under the key text every other entry of the row has, so its history finds
            // it. A server hook of a plain commit has no block and its transaction is still open: the commit records its own failure.
            if (locked is SpoLockTimeoutException && block is not null && asked is not null)
            {
                Guid? timeoutCompany = map.TryGetValue((asked.Identity, key), out var held) && TryGetCompany(held.Entity, out var known) ? (Guid)known : null;
                await RecordSecurityAuditAsync(
                    async, Abstractions.Audit.SpoAuditKind.LockTimeout, asked.Metadata, Audit.AuditEntryBuilder.KeyTextOf([.. key.Values], key.Count),
                    SpoLockTimeoutException.ErrorCode, timeoutCompany).ConfigureAwait(false);
            }
            throw locked; // D-86: the provider's lock error as the typed one, with the provider's exception inside
        }
        finally
        {
            // The notes of a call a hook made belong to the commit around it.
            if (!nested)
                objectChanges = null;
            Leave(nested);
        }
    }

    // A row read by key is a read of its class for the trail, whichever method asks for it.
    private ValueTask RecordLockedReadAsync(bool async, EntityInfo info, SPOLiteObject entity, Guid? rowCompany, CancellationToken ct) =>
        AuditsReads(info) && Audit.AuditEntryBuilder.KeyTextOf(info, entity) is { } keyText
            ? RecordSingleRowReadAuditAsync(async, info, "get-by-key", keyText, rowCompany ?? KnownRowCompany(info, entity), ct)
            : ValueTask.CompletedTask;

    /// <summary>
    /// <c>[SpoHook(SpoHookSide.Server, Lock = …)]</c> (D-86, card P1.F7.4): inside the commit's transaction and before any server hook
    /// runs, locks the existing row of every object the commit saves whose class asks for it.
    /// </summary>
    /// <remarks>
    /// The rows are locked in a fixed order, table name and then key, so two commits that save the same objects ask for the same
    /// locks in the same order and never deadlock on each other. A new object has no row yet and is not locked. A row that is gone,
    /// or whose version is no longer the one the object was read or written with, fails the commit with the usual concurrency error;
    /// no server hook has run then and nothing is written.
    /// </remarks>
    private async Task LockForServerHooksAsync(bool async, List<Tracked> targets, CancellationToken ct)
    {
        List<Tracked>? rows = null;
        for (var i = 0; i < targets.Count; i++)
            if (!targets[i].IsNew && targets[i].Info.Metadata.ServerHookLock != SpoLockMode.None)
                (rows ??= []).Add(targets[i]);
        if (rows is null)
            return;
        // The model's activation checked the capability; a connection that hides the seam cannot keep the promise either.
        if (connection is not IRowLockConnection locks)
            throw new SpoCapabilityMissingException(SpoCapability.RowLocks, model.Provider.Name);

        rows.Sort(static (left, right) =>
        {
            var byTable = string.CompareOrdinal(left.Info.Table.Name, right.Info.Table.Name);
            return byTable != 0 ? byTable : CompareKeys(left.Key, right.Key);
        });
        var bound = new SpoLockWait(block?.LockWait ?? model.LockWait);
        for (var i = 0; i < rows.Count; i++)
        {
            var tracked = rows[i];
            var (info, entity) = (tracked.Info, tracked.Entity);
            Checkpoint(ct); // a statement boundary (D-81)
            TraceAs(SpoTraceOperation.Get, info);
            var mode = info.Metadata.ServerHookLock;
            // Card P1.F14.6: the lock holds the row being written, whatever the context may read of it; the tenant and company scope stay, the query filters do
            // not (the write itself still carries the update filter). A security class's row (the security version) is often one the context cannot read.
            var scope = ElevatedScope;
            var row = RowOf(info, async ? await scope.ReadRowLockedAsync(locks, info.Table, tracked.Key, mode, bound, ct) : scope.ReadRowLocked(locks, info.Table, tracked.Key, mode, bound));
            if (row is null)
                throw info.HasVersion
                    ? new SpoConcurrencyException(info.Metadata.ClrName, tracked.Key, entity)
                    : new SpoObjectSpaceException(SpoObjectSpaceException.RowMissing, CoreMessages.ObjectSpaceRowMissing(info.Metadata.ClrName), tracked.Key);
            // An update of [SpoNotVersioned] properties only checks no version; if a server hook then changes another property, the write checks it.
            if (info.HasVersion && !IsNotVersionedUpdate(tracked)
                && Convert.ToInt64(row[info.VersionColumn], System.Globalization.CultureInfo.InvariantCulture) != entity.SystemVersion)
                throw new SpoConcurrencyException(info.Metadata.ClrName, tracked.Key, entity);
        }
    }

    // The order of keys of one table, the same in every process: by value, text ordinally. Keys of one table have one type.
    private static int CompareKeys(SpoKeyValue left, SpoKeyValue right)
    {
        var count = Math.Min(left.Count, right.Count);
        for (var i = 0; i < count; i++)
        {
            var compared = (left.ValueAt(i), right.ValueAt(i)) switch
            {
                (string a, string b) => string.CompareOrdinal(a, b),
                (Guid a, Guid b) => a.CompareTo(b),
                (int a, int b) => a.CompareTo(b),
                (long a, long b) => a.CompareTo(b),
                var (a, b) => string.CompareOrdinal(
                    Convert.ToString(a, System.Globalization.CultureInfo.InvariantCulture), Convert.ToString(b, System.Globalization.CultureInfo.InvariantCulture)),
            };
            if (compared != 0)
                return compared;
        }
        return left.Count.CompareTo(right.Count);
    }
}
