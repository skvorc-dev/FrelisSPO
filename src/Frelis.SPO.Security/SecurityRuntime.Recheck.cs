using System.Globalization;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;

namespace Frelis.SPO.Security;

/// <remarks>
/// <para><b>The commit re-check</b> (card P1.F14.5, D-89). It runs inside the transaction of every commit with work, before the write gates, through the
/// committing ObjectSpace. It reads the tenant's stored version under a shared row lock, the lock first and the read second, so a rule change (which locks
/// the same row exclusively before it writes) either committed before and is seen, or waits until this commit ends: the commit is serialized before or after
/// it, and its gates never use a set older than its own transaction sees. A different version recompiles the sets inside the same transaction; the rule
/// tables are read with projections, so a commit never takes rights from its own pending rows. A built-in user is read again every time: a missing or
/// inactive user or another stamp is <see cref="SpoSecurityContextExpiredException"/>, and nothing is written.</para>
/// <para><b>Locks.</b> SQLite's commit holds the database write lock from its start, so the shared lock is that lock. On PostgreSQL (FOR SHARE against the
/// writer's FOR NO KEY UPDATE) and SQL Server (a held shared lock against the writer's update of the row) a plain commit and a rule change wait for each
/// other in one direction only. A commit that itself changes security data raises the version in its saving pass, so the server-hook lock of the version row
/// (exclusive) is taken before this re-check runs: it takes no second lock and reads the stored counter as the row's original value. No transaction
/// ever takes the shared lock first and the exclusive one second, so two security-data commits cannot deadlock on a lock upgrade.</para>
/// <para><b>Windows.</b> A tenant without a version row has nothing to lock: a first rule change racing with a commit is not serialized against it.
/// On a named data layer the security tables are in the default layer, on another connection: the re-check reads them there without a lock, so a
/// rule change committed after that read and before this commit ends is missed by at most this commit's duration.</para>
/// </remarks>
internal sealed partial class SecurityRuntime
{
    /// <summary>How many times a commit re-read the version; for the tests (one per commit, never more).</summary>
    internal long RecheckReads => Interlocked.Read(ref recheckReads);

    private long recheckReads;

    /// <summary>The commit re-check: brings the committing ObjectSpace's knowledge up to the stored version before the write gates ask it.</summary>
    /// <param name="space">The committing ObjectSpace, inside its commit's transaction and with a server hook's permissions.</param>
    /// <param name="model">The model of the ObjectSpace's data layer.</param>
    /// <param name="rowLocks">Whether the provider keeps row locks.</param>
    /// <param name="async">False on a synchronous commit: nothing incomplete is awaited then.</param>
    /// <param name="cancellationToken">The commit's token.</param>
    internal async ValueTask RecheckAsync(ISpoObjectSpace space, SpoModel model, bool rowLocks, bool async, CancellationToken cancellationToken)
    {
        if (space.Context is not SpoSecurityContext context || !Realm.Admits(context))
            throw SpoSecurityException.ContextDenied();
        cancellationToken.ThrowIfCancellationRequested();
        var tenantKey = context.TenantId ?? Guid.Empty;
        var epoch = Interlocked.Read(ref observationEpoch);
        ISpoObjectSpace? other = null;
        // Card P1.F14.6: the version, the user and the rule tables are read without the context's own query filters and field accesses.
        using var elevated = PackageReads.Elevate(space);
        try
        {
            // The security tables live in the default layer; a commit on a named layer reads them on a connection of their own (the window in the remarks).
            var reader = space;
            long stored;
            if (model.DataLayerName is not null)
            {
                reader = other = OpenSystem(context.TenantId);
                stored = await ReadCounterAsync(other, tenantKey, async, cancellationToken).ConfigureAwait(false);
            }
            else
                stored = await LockedCounterAsync(space, tenantKey, rowLocks, async, cancellationToken).ConfigureAwait(false);
            Interlocked.Increment(ref recheckReads);
            // In the application's own transaction what is read may be this ObjectSpace's earlier commit, which the application can still roll back:
            // it holds for this ObjectSpace and stays out of what the instance shares.
            var shared = !(ReferenceEquals(reader, space) && space is Frelis.SPO.Core.ObjectSpace.SpoObjectSpace { InApplicationTransaction: true });
            if (shared)
                Observe(tenantKey, stored, epoch);

            Guid? stamp = null;
            if (!Realm.IsExternal)
            {
                var user = await ReadUserAsync(reader, tenantKey, context.UserKey!.Value, async, cancellationToken, stored, epoch, shared).ConfigureAwait(false);
                CheckNotExpired(context, user);
                stamp = user!.Stamp; // Safe: CheckNotExpired throws for a missing user.
            }

            await SecurityDataRules.RecheckDeletionsAsync(space, async, cancellationToken).ConfigureAwait(false);

            // No knowledge (it was never refreshed in this runtime) counts as stale: the gates must never see "nothing known" for a sealed context.
            if (KnowledgeOf(space) is { } knowledge && knowledge.Version == stored)
                return;
            var sets = new Dictionary<Guid, EffectivePermissions>();
            foreach (var company in CompaniesOf(context))
            {
                var key = new PermissionKey(tenantKey, context.UserId!, company, stored, stamp,
                    Realm.IsExternal ? PermissionKey.Of(RolesFor(context, company)) : string.Empty);
                if (!shared)
                    sets[company ?? Guid.Empty] = await CompileAsync(reader, context, company, async, cancellationToken).ConfigureAwait(false);
                else if (Cache.TryGet(key, out var set))
                    sets[company ?? Guid.Empty] = set;
                else
                    sets[company ?? Guid.Empty] = Cache.Add(key, await CompileAsync(reader, context, company, async, cancellationToken).ConfigureAwait(false));
            }
            spaces.AddOrUpdate(space, new SpaceKnowledge(stored, sets));
            // The seams answered from the older knowledge and keep their answers for the ObjectSpace's life: they ask again from here on (card P1.F14.6b).
            PackageReads.ForgetAnswers(space);
        }
        finally
        {
            if (async)
            {
                if (other is not null)
                    await other.DisposeAsync().ConfigureAwait(false);
            }
            else
                other?.Dispose();
        }
    }

    // The tenant's stored counter as this commit's transaction sees it, behind a shared lock of the version row where the provider has row locks.
    private static async ValueTask<long> LockedCounterAsync(ISpoObjectSpace space, Guid tenantKey, bool rowLocks, bool async, CancellationToken cancellationToken)
    {
        // A security-data commit already holds the row exclusively (the server-hook lock) and carries the raised counter: the stored one is the original value.
        foreach (var modified in space.ModifiedObjects)
            if (modified is SpoSecurityVersion version && version.Tenant == tenantKey)
                return space.IsNewObject(version) ? 0 : Convert.ToInt64(space.GetOriginalValue(version, nameof(SpoSecurityVersion.Counter)), CultureInfo.InvariantCulture);
        if (!rowLocks)
            return await ReadCounterAsync(space, tenantKey, async, cancellationToken).ConfigureAwait(false);

        var ids = await RuleData.ListAsync(space.Query<SpoSecurityVersion>().Where(v => v.Tenant == tenantKey).Select(v => v.Id), async, cancellationToken)
            .ConfigureAwait(false);
        if (ids.Count == 0)
            return 0;
        // The lock first, the read second: the counter is read from the row as it is once the lock is held (as the role seeder does).
        var row = async
            ? await space.GetForUpdateAsync<SpoSecurityVersion>(ids[0], SpoLockMode.Shared, null, cancellationToken).ConfigureAwait(false)
            : space.GetForUpdate<SpoSecurityVersion>(ids[0], SpoLockMode.Shared);
        return row?.Counter ?? 0;
    }
}
