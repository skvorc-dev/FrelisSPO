using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;

namespace Frelis.SPO.Security;

/// <summary>What an ObjectSpace knows of its context's permissions: the tenant version they were compiled at and one set per company it works in (card P1.F14.5).</summary>
/// <param name="Version">The tenant's security version of the sets.</param>
/// <param name="Sets">One immutable set per company the context has active; the empty key stands for a model without company mode.</param>
internal sealed record SpaceKnowledge(long Version, IReadOnlyDictionary<Guid, EffectivePermissions> Sets)
{
    /// <summary>The set for a company; null when the ObjectSpace does not know that company (it grants nothing then).</summary>
    internal EffectivePermissions? For(Guid? company) => Sets.GetValueOrDefault(company ?? Guid.Empty);
}

/// <summary>
/// The state of the security of one data layer set (card P1.F14.5, D-89, D-149): the cache of compiled permission sets, what this instance knows of each tenant's
/// security version and each user's stamp and when it read them, and what each open ObjectSpace knows. Made once per <see cref="SpoSecurity.Create"/> and shared by
/// the services made with the same ObjectSpace factory; safe to use from any thread.
/// </summary>
/// <remarks>
/// <para><b>Refresh.</b> An ObjectSpace does no database work when it is made (step F9). At its first database call <see cref="RefreshAsync"/> asks for the tenant's
/// version and the user's stamp whenever what this instance knows of them is older than the refresh interval (default 2 seconds), through a system ObjectSpace of
/// its own, then takes the sets for the ObjectSpace's companies from the cache or compiles them. A stale stamp or an inactive user is
/// <see cref="SpoSecurityContextExpiredException"/> and the ObjectSpace stays unopened.</para>
/// <para><b>Commit.</b> Inside the transaction of every commit with work, before the write gates, <see cref="RecheckAsync"/> compares the ObjectSpace's version with the
/// stored one under a shared lock (see its file), so a write never uses a set older than the commit's own transaction sees.</para>
/// <para><b>Changes in this instance.</b> The security change sink (<see cref="Changed"/>) marks the tenant stale and evicts its sets at once; other instances lag at
/// most the interval, and their commits are protected by the re-check.</para>
/// </remarks>
internal sealed partial class SecurityRuntime
{
    private const string Reason = "security refresh";

    private sealed record Observed(long Value, long ReadAt);

    private sealed record UserObserved(Guid Stamp, bool Active, long ReadAt, long Version);

    private readonly ConcurrentDictionary<Guid, Observed> tenants = new();
    private readonly TenantClockCache<(Guid Tenant, Guid User), UserObserved> users;
    private readonly ConcurrentDictionary<Guid, Lazy<Task>> seeded = new();
    private readonly Lock observationGate = new();
    private long observationEpoch;
    private readonly ConditionalWeakTable<ISpoObjectSpace, SpaceKnowledge> spaces = new();

    internal SecurityRuntime(SecurityRealm realm, ISpoObjectSpaceFactory factory, RuleModel model, ISpoTrace? trace, TimeProvider time, bool tenantMode, bool companyMode)
    {
        Realm = realm;
        Factory = factory;
        Model = model;
        Trace = trace;
        Time = time;
        TenantMode = tenantMode;
        CompanyMode = companyMode;
        Cache = new PermissionCache(realm.CacheSize);
        users = new(realm.CacheSize, static key => key.Tenant);
    }

    internal SecurityRealm Realm { get; }

    internal ISpoObjectSpaceFactory Factory { get; }

    internal RuleModel Model { get; }

    internal ISpoTrace? Trace { get; }

    internal TimeProvider Time { get; }

    internal bool TenantMode { get; }

    internal bool CompanyMode { get; }

    /// <summary>The compiled sets of every tenant, bounded.</summary>
    internal PermissionCache Cache { get; }

    /// <summary>How many times a database read for the tenant version or a user was made; for the tests (a flood of wrong passwords must not make any).</summary>
    internal long VersionReads => Interlocked.Read(ref versionReads);

    private long versionReads;

    /// <summary>How many permission sets were compiled; for the tests (a commit that finds nothing changed compiles nothing).</summary>
    internal long Compiles => Interlocked.Read(ref compiles);

    private long compiles;

    /// <summary>The knowledge an ObjectSpace holds, or null when it has none (it was opened without a refresh, or refused one).</summary>
    internal SpaceKnowledge? KnowledgeOf(ISpoObjectSpace space) => spaces.TryGetValue(space, out var knowledge) ? knowledge : null;

    /// <summary>The set an ObjectSpace holds for a company, or null; a caller that gets null grants nothing (fail closed).</summary>
    internal EffectivePermissions? PermissionsOf(ISpoObjectSpace space, Guid? company) => KnowledgeOf(space)?.For(company);

    /// <summary>The latest security version observed for <paramref name="tenantId"/> by this process, or null if not yet observed (card P1.F14.16).</summary>
    internal long? ObservedVersion(Guid? tenantId) =>
        tenants.TryGetValue(tenantId ?? Guid.Empty, out var observed) ? observed.Value : null;

    private long Now() => Time.GetUtcNow().UtcTicks;

    // A clock that was set back makes the age negative: nothing is known about it, so it is read again.
    private bool Fresh(long readAt) => readAt != 0 && Now() - readAt is var age and >= 0 && age < Realm.RefreshInterval.Ticks;

    private static SpoTenantScope ScopeOf(Guid? tenant) => tenant is { } t ? SpoTenantScope.ForTenant(t) : default;

    private ISpoObjectSpace OpenSystem(Guid? tenant) => Factory.CreateSystemObjectSpace(Reason, ScopeOf(tenant));

    /// <summary>Called by the security change sink after a commit that changed security data in this instance: the next refresh reads the version again and the tenant's sets go.</summary>
    internal void Changed(Guid? tenantId, IReadOnlyList<EntityMetadata> types)
    {
        var tenant = tenantId ?? Guid.Empty;
        lock (observationGate)
        {
            Interlocked.Increment(ref observationEpoch);
            tenants.TryRemove(tenant, out _);
            users.EvictTenant(tenant);
        }
        Cache.EvictTenant(tenant);
    }

    /// <summary>The first database call of an ObjectSpace: refreshes what is known, compiles when needed and remembers the result for the ObjectSpace.</summary>
    internal async ValueTask RefreshAsync(ISpoObjectSpace space, bool async, CancellationToken cancellationToken)
    {
        if (space.Context is not SpoSecurityContext context || !Realm.Admits(context))
            throw SpoSecurityException.ContextDenied();
        spaces.AddOrUpdate(space, await KnowAsync(context, async, cancellationToken).ConfigureAwait(false));
        PackageReads.ForgetAnswers(space);
    }

    /// <summary>The knowledge for a context without an ObjectSpace (the service's own checks): the same refresh, the same cache.</summary>
    internal async ValueTask<SpaceKnowledge> KnowAsync(SpoSecurityContext context, bool async, CancellationToken cancellationToken)
    {
        var tenant = context.TenantId;
        var tenantKey = tenant ?? Guid.Empty;
        // The roles defined in code are seeded into a tenant once per process, at its first use; an up-to-date tenant costs two reads (card P1.F14.3 (c)).
        // A synchronous call cannot await the seeding: it works with what the tenant has, and the application seeds at onboarding.
        if (async)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var seed = seeded.GetOrAdd(tenantKey, static (key, runtime) => new(() => runtime.SeedTenantAsync(key)), this);
            await seed.Value.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        ISpoObjectSpace? reader = null;
        try
        {
            tenants.TryGetValue(tenantKey, out var observed);
            var builtIn = !Realm.IsExternal;
            var user = builtIn ? context.UserKey!.Value : Guid.Empty;
            UserObserved? userSeen = null;
            if (builtIn)
                users.TryGet((tenantKey, user), out userSeen);
            if (observed is null || !Fresh(observed.ReadAt)
                || (builtIn && (userSeen is null || userSeen.Version != observed.Value || !Fresh(userSeen.ReadAt))))
            {
                var epoch = Interlocked.Read(ref observationEpoch);
                reader = OpenSystem(tenant);
                Interlocked.Increment(ref versionReads);
                var version = await ReadCounterAsync(reader, tenantKey, async, cancellationToken).ConfigureAwait(false);
                observed = Observe(tenantKey, version, epoch);
                if (builtIn)
                    userSeen = await ReadUserAsync(reader, tenantKey, user, async, cancellationToken, version, epoch).ConfigureAwait(false);
            }
            if (builtIn)
                CheckNotExpired(context, userSeen);

            var sets = new Dictionary<Guid, EffectivePermissions>();
            foreach (var company in CompaniesOf(context))
            {
                var held = RolesFor(context, company);
                var key = new PermissionKey(tenantKey, context.UserId!, company, observed.Value, builtIn ? userSeen!.Stamp : null, builtIn ? string.Empty : PermissionKey.Of(held));
                if (!Cache.TryGet(key, out var set))
                {
                    reader ??= OpenSystem(tenant);
                    set = Cache.Add(key, await CompileAsync(reader, context, company, async, cancellationToken).ConfigureAwait(false));
                }
                sets[company ?? Guid.Empty] = set;
            }
            return new SpaceKnowledge(observed.Value, sets);
        }
        finally
        {
            if (async)
            {
                if (reader is not null)
                    await reader.DisposeAsync().ConfigureAwait(false);
            }
            else
                reader?.Dispose();
        }
    }

    // The companies the context works in: its active ones (the current is one of them), or null without company mode.
    private IEnumerable<Guid?> CompaniesOf(SpoSecurityContext context)
    {
        if (!CompanyMode)
            return [null];
        var companies = new HashSet<Guid?>(context.ActiveCompanyIds.Select(c => (Guid?)c));
        if (context.CurrentCompanyId is { } current)
            companies.Add(current);
        return companies;
    }

    // The role names that apply to a company, for the key of an external identity.
    private static IEnumerable<string> RolesFor(SpoSecurityContext context, Guid? company) => context.Handle.ExternalRolesFor(company);

    private async Task SeedTenantAsync(Guid tenantKey)
    {
        // Some providers complete their async calls inline. Yield so callers can cancel their own wait even on those providers.
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        try
        {
            await new RoleSeeder(Realm, Factory, Model).SeedAsync(tenantKey == Guid.Empty ? null : tenantKey, CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
            seeded.TryRemove(tenantKey, out _);
            throw;
        }
    }

    // The stored counter of the tenant's version row (the tenant column is unique: one row at most); 0 while the tenant has none.
    private static async ValueTask<long> ReadCounterAsync(ISpoObjectSpace reader, Guid tenantKey, bool async, CancellationToken cancellationToken)
    {
        var counters = await RuleData.ListAsync(reader.Query<SpoSecurityVersion>().Where(v => v.Tenant == tenantKey).Select(v => v.Counter), async, cancellationToken)
            .ConfigureAwait(false);
        return counters.Count == 0 ? 0 : counters[0];
    }

    // A read already in flight when an invalidation happens can finish, but cannot publish its observation.
    private Observed Observe(Guid tenantKey, long counter, long epoch)
    {
        var seen = new Observed(counter, Now());
        lock (observationGate)
        {
            if (epoch == observationEpoch && (!tenants.TryGetValue(tenantKey, out var old) || old.Value <= counter))
                tenants[tenantKey] = seen;
        }
        return seen;
    }

    internal sealed record UserRow(Guid Stamp, bool Active, bool? Locked);

    internal static async ValueTask<UserRow?> ReadLiveUserAsync(ISpoObjectSpace space, Guid user, bool async, CancellationToken cancellationToken)
    {
        var query = space.Query<SpoUser>().Where(u => u.Id == user).Select(u => new UserRow(u.SecurityStamp, u.IsActive, u.IsLocked));
        return async ? await query.FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false) : query.FirstOrDefault();
    }

    private async ValueTask<UserObserved?> ReadUserAsync(ISpoObjectSpace reader, Guid tenantKey, Guid user, bool async,
        CancellationToken cancellationToken, long version, long epoch, bool remember = true)
    {
        var row = await ReadLiveUserAsync(reader, user, async, cancellationToken).ConfigureAwait(false);
        var seen = row is null ? null : new UserObserved(row.Stamp, row.Active && row.Locked != true, Now(), version);
        if (remember)
        {
            lock (observationGate)
            {
                if (epoch == observationEpoch && tenants.TryGetValue(tenantKey, out var observed) && observed.Value == version)
                {
                    if (seen is null)
                        users.Remove((tenantKey, user));
                    else
                        users.Add((tenantKey, user), seen, replace: true);
                }
            }
        }
        return seen;
    }

    // Unknown, inactive and a stamp that is no longer the user's: one refusal, so a caller learns nothing about which (card P1.F14.5, as in P1.F14.2).
    private static void CheckNotExpired(SpoSecurityContext context, UserObserved? seen)
    {
        if (seen is null || !seen.Active || context.Handle.Stamp != seen.Stamp)
            throw new SpoSecurityContextExpiredException();
    }

    /// <summary>
    /// Compiles the permission set of a context for a company from the rule tables as <paramref name="reader"/> sees them: the roles it holds (assignments of a built-in
    /// user, the names of an external identity), their implied closure, and the readable rules of those roles. Unknown role names grant nothing and are traced.
    /// </summary>
    internal async ValueTask<EffectivePermissions> CompileAsync(ISpoObjectSpace reader, SpoSecurityContext context, Guid? company, bool async, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref compiles);
        var data = await RuleData.LoadAsync(reader, async, cancellationToken).ConfigureAwait(false);
        var assigned = Realm.IsExternal ? []
            : async ? await RoleResolver.AssignedAsync(reader, context, company, cancellationToken).ConfigureAwait(false) : RoleResolver.Assigned(reader, context, company);
        var held = RoleResolver.Combine([.. data.Roles], [.. data.Edges], context, assigned, company);
        foreach (var name in held.UnknownNames)
            RoleResolver.TraceUnknown(Trace, name);
        var rules = RuleSet.Create(data, Model, held);
        return EffectivePermissions.Compile(rules, Model, held);
    }
}
