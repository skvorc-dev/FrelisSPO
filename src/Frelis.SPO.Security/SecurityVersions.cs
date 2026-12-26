using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Abstractions.Entities;

namespace Frelis.SPO.Security;

/// <summary>
/// The tenant's security version and the user's stamp (card P1.F14.3, D-89): a change of roles, implied roles or settings raises the version of
/// the tenant; a change about one user changes that user's stamp instead. Both are written by the hooks of the changed rows, inside the same commit.
/// </summary>
/// <remarks>
/// The hooks may run more than once in one commit, so each raise checks first whether the row already carries a change of this commit.
/// A version row this ObjectSpace read earlier (the re-check of a commit does) may be older than the stored one after a change elsewhere, so a row without
/// change is read again before it is raised; a change between that read and the commit is still found by the version check and the row lock of the commit.
/// </remarks>
internal static class SecurityVersions
{
    // The tenant column of the settings and version rows: the empty key without tenant mode.
    internal static Guid TenantKey(ISpoExecutionContext context) => context.TenantId ?? Guid.Empty;

    internal static void Raise(ISpoObjectSpace space, ISpoExecutionContext context)
    {
        var tenant = TenantKey(context);
        var version = Pending(space, tenant);
        if (version is null)
        {
            // Card P1.F14.6: the tenant's one version row, whatever the committing context may read; a hidden row would be made twice.
            using var elevated = PackageReads.Elevate(space);
            version = space.Query<SpoSecurityVersion>().FirstOrDefault(v => v.Tenant == tenant);
            if (version is not null && space is SpoObjectSpace local)
                local.RefreshUnchangedAsync(false, version, default).GetAwaiter().GetResult();
        }
        Apply(space, tenant, version);
    }

    internal static async ValueTask RaiseAsync(ISpoObjectSpace space, ISpoExecutionContext context, CancellationToken cancellationToken)
    {
        var tenant = TenantKey(context);
        var version = Pending(space, tenant);
        if (version is null)
        {
            using var elevated = PackageReads.Elevate(space);
            version = await space.Query<SpoSecurityVersion>().FirstOrDefaultAsync(v => v.Tenant == tenant, cancellationToken).ConfigureAwait(false);
            if (version is not null && space is SpoObjectSpace local)
                await local.RefreshUnchangedAsync(true, version, cancellationToken).ConfigureAwait(false);
        }
        Apply(space, tenant, version);
    }

    // A version row made in this commit is not in the database yet, so it is looked for among the tracked objects first.
    private static SpoSecurityVersion? Pending(ISpoObjectSpace space, Guid tenant) =>
        space.ModifiedObjects.OfType<SpoSecurityVersion>().FirstOrDefault(v => v.Tenant == tenant);

    private static void Apply(ISpoObjectSpace space, Guid tenant, SpoSecurityVersion? version)
    {
        if (version is null)
        {
            var created = space.CreateObject<SpoSecurityVersion>();
            created.Tenant = tenant;
            created.Counter = 1;
        }
        else if (!space.IsModifiedObject(version))
            version.Counter++;
    }

    private sealed record PreparedLock(long Version, bool? Value);
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SpoUser, PreparedLock> PreparedLocks = new();

    internal static void PrepareLock(SpoUser user, bool? value)
    {
        PreparedLocks.AddOrUpdate(user, new PreparedLock(user.Version, value));
        user.IsLocked = value;
    }

    internal static bool IsPreparedLock(SpoUser user) =>
        PreparedLocks.TryGetValue(user, out var prepared) && prepared.Version == user.Version && prepared.Value == user.IsLocked;

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ISpoObjectSpace, Dictionary<Guid, Guid>> StampOnlyTouches = new();
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ISpoObjectSpace, Dictionary<Guid, Guid>> RotatedStamps = new();

    /// <summary>
    /// Gives the user a new stamp unless <see cref="TouchUser"/> itself already rotated it in this commit (or the user is new: a new user starts with its own stamp).
    /// A caller-set <see cref="SpoUser.SecurityStamp"/> never suppresses rotation (card P1.F14.19).
    /// </summary>
    /// <param name="space">The ObjectSpace.</param>
    /// <param name="user">The user.</param>
    /// <param name="decidedAtCommit">The new stamp is the caller's own change: the commit decides whether the caller may make it, as for any change of a user.</param>
    internal static void TouchUser(ISpoObjectSpace space, SpoUser? user, bool decidedAtCommit = false)
    {
        if (user is null || space.IsNewObject(user))
            return;
        var unmodifiedBefore = !space.IsModifiedObject(user);
        if (RotatedStamps.TryGetValue(space, out var rotated)
            && rotated.TryGetValue(user.Id, out var generated)
            && TryReadStamp(user, out var current)
            && current == generated)
            return;
        var stamp = SpoGuid.NewVersion7();
        user.SecurityStamp = stamp;
        RotatedStamps.GetOrCreateValue(space)[user.Id] = stamp;
        if (unmodifiedBefore && !decidedAtCommit)
            StampOnlyTouches.GetOrCreateValue(space)[user.Id] = stamp;
    }

    /// <summary>Reads <see cref="SpoUser.SecurityStamp"/> when granted; returns false when withheld on a non-system read (card P1.F14.24).</summary>
    internal static bool TryReadStamp(SpoUser user, out Guid stamp)
    {
        try
        {
            stamp = user.SecurityStamp;
            return true;
        }
        catch (Frelis.SPO.Abstractions.Exceptions.SpoFieldNotGrantedException)
        {
            stamp = Guid.Empty;
            return false;
        }
    }

    /// <summary>Touches the stored (original) user of a deleted assignment or company link, even if the caller mutated <c>User</c> in memory before deleting (card P1.F14.19).</summary>
    internal static void TouchOriginalUser(ISpoObjectSpace space, Frelis.SPO.Abstractions.Entities.SPOLiteObject link, SpoUser? currentUser, string userKeyPropertyName)
    {
        var origId = space.GetOriginalValue(link, userKeyPropertyName) is Guid id ? id : Guid.Empty;
        if (origId != Guid.Empty && origId != currentUser?.Id)
        {
            using var elevated = PackageReads.ElevateRows(space);
            TouchUser(space, space.GetObjectByKey<SpoUser>(origId));
            return;
        }
        TouchUser(space, currentUser);
    }

    /// <summary>The asynchronous form of <see cref="TouchOriginalUser"/>.</summary>
    internal static async ValueTask TouchOriginalUserAsync(ISpoObjectSpace space, Frelis.SPO.Abstractions.Entities.SPOLiteObject link, SpoUser? currentUser,
        string userKeyPropertyName, CancellationToken cancellationToken)
    {
        var origId = space.GetOriginalValue(link, userKeyPropertyName) is Guid id ? id : Guid.Empty;
        if (origId != Guid.Empty && origId != currentUser?.Id)
        {
            using var elevated = PackageReads.ElevateRows(space);
            TouchUser(space, await space.GetObjectByKeyAsync<SpoUser>(origId, cancellationToken).ConfigureAwait(false));
            return;
        }
        TouchUser(space, currentUser);
    }

    /// <summary>
    /// Whether the current user stamp was issued by the rotation path in this commit, or was validated by the write gate in an earlier attempt of the
    /// same commit (a transient failure retries the server attempt, and the gate runs again on the same, still unsaved, row).
    /// </summary>
    internal static bool HasRotatedStamp(ISpoObjectSpace space, SpoUser user) =>
        (RotatedStamps.TryGetValue(space, out var rotated) && rotated.TryGetValue(user.Id, out var stamp)
            && TryReadStamp(user, out var current) && current == stamp)
        || (ValidatedStamps.TryGetValue(space, out var validated) && validated.TryGetValue(user.Id, out var seen)
            && TryReadStamp(user, out var now) && seen.Stamp == now && seen.Version == user.Version);

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ISpoObjectSpace, Dictionary<Guid, (Guid Stamp, long Version)>> ValidatedStamps = new();

    /// <summary>Remembers the stamp the gate accepted for the unsaved row; it is void once the row's version moves on (a saved commit) or the stamp changes.</summary>
    internal static void MarkValidatedStamp(ISpoObjectSpace space, SpoUser user)
    {
        if (TryReadStamp(user, out var stamp))
            ValidatedStamps.GetOrCreateValue(space)[user.Id] = (stamp, user.Version);
    }

    /// <summary>Clears the per-commit rotation record for <paramref name="user"/> after the final write invariant runs, so later commits on the same space always rotate again.</summary>
    internal static void ClearRotatedStamp(ISpoObjectSpace space, SpoUser user)
    {
        if (RotatedStamps.TryGetValue(space, out var rotated))
            rotated.Remove(user.Id);
    }

    /// <summary>
    /// Consumes and returns whether <paramref name="user"/> was only modified by <see cref="TouchUser"/> rotating its security stamp in this commit
    /// (as a side effect of an authorized <see cref="SpoUserRole"/> or <see cref="SpoUserCompany"/> change). Single-use so a later commit on the same space
    /// is never exempted.
    /// </summary>
    internal static bool ConsumeStampOnlyTouch(SpoSavingContext save, SpoUser user)
    {
        if (!StampOnlyTouches.TryGetValue(save.Space, out var touches)
            || !touches.Remove(user.Id, out var expected) || user.SecurityStamp != expected)
            return false;
        foreach (var name in save.ChangedProperties)
            if (name != nameof(SpoUser.SecurityStamp))
                return false;
        return true;
    }
}
