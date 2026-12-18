using System.Runtime.CompilerServices;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Security.Passwords;
using Frelis.SPO.Security.Resources;

namespace Frelis.SPO.Security;

internal static class PrimaryFactors
{
    private sealed record PreparedCredential(long Version, string? Hash, bool? MustChange, Guid? RehashStamp = null);

    private static readonly ConditionalWeakTable<SpoUser, PreparedCredential> Prepared = new();
    private static readonly ConditionalWeakTable<SpoUser, object> ServiceUsers = new();

    private sealed record ClearedCredential(string Hash, bool? MustChange);

    private static readonly ConditionalWeakTable<SpoUser, ClearedCredential> Cleared = new();

    // Linking an external login clears the password when the realm turns password login off for linked users. The credential is kept
    // so that removing that staged link again, before the commit, puts back exactly what the link took.
    private sealed record StoredCredential(string? Hash, bool? MustChange);

    // The stored values are read like PasswordOfAsync does, because the caller may be denied the fields themselves.
    internal static async ValueTask ClearForLinkAsync(ISpoObjectSpace space, SpoUser user, bool async, CancellationToken cancellationToken)
    {
        StoredCredential? original;
        if (space.IsNewObject(user) || IsPrepared(space, user))
            original = new(user.PasswordHash, user.MustChangePassword);
        else
        {
            using var elevated = PackageReads.Elevate(space);
            var rows = await RuleData.ListAsync(space.Query<SpoUser>().Where(candidate => candidate.Id == user.Id)
                .Select(candidate => new StoredCredential(candidate.PasswordHash, candidate.MustChangePassword)), async, cancellationToken).ConfigureAwait(false);
            original = rows.Count == 0 ? null : rows[0];
        }
        if (original?.Hash is { } hash)
            Cleared.AddOrUpdate(user, new(hash, original.MustChange));
        Prepare(user, null, null);
    }

    // Only the clear made by a link is reversed: a password set after it stays, and a link that is still staged keeps the clear.
    internal static async ValueTask RestoreAfterUnlinkAsync(ISpoObjectSpace space, SpoUser user, bool async, CancellationToken cancellationToken)
    {
        if (!Cleared.TryGetValue(user, out var original))
            return;
        if (await HasExternalAsync(space, user, async, cancellationToken).ConfigureAwait(false))
            return;
        Cleared.Remove(user);
        // The clear is still the last prepared credential: a password set after the link was staged (prepared again) is kept.
        if (Prepared.TryGetValue(user, out var last) && last.Hash is null)
            Prepare(user, original.Hash, original.MustChange);
    }

    internal static void Created(SpoUser user) => ServiceUsers.GetOrCreateValue(user);

    internal static void Prepare(SpoUser user, string? hash, bool? mustChange)
    {
        Prepared.AddOrUpdate(user, new(user.Version, hash, mustChange));
        user.PasswordHash = hash;
        user.MustChangePassword = mustChange;
    }

    // A verified, transparent cost upgrade changes only the encoded credential, not access or the replacement flag.
    internal static void PrepareRehash(SpoUser user, string hash)
    {
        Prepared.AddOrUpdate(user, new(user.Version, hash, user.MustChangePassword, user.SecurityStamp));
        user.PasswordHash = hash;
    }

    internal static bool IsPreparedRehash(ISpoObjectSpace space, SpoUser user) =>
        space.Context.IsSystem && Prepared.TryGetValue(user, out var expected) && expected.RehashStamp is not null
        && user.MustChangePassword != true && IsPrepared(space, user);

    internal static bool PreservesRehashStamp(ISpoObjectSpace space, SpoUser user) =>
        IsPreparedRehash(space, user) && Prepared.TryGetValue(user, out var expected) && expected.RehashStamp == user.SecurityStamp;

    // Only the exact values produced by this package for this version can go through a non-system commit.
    internal static bool IsPrepared(ISpoObjectSpace space, SpoUser user) =>
        Prepared.TryGetValue(user, out var expected) && expected.Version == user.Version
        && space.IsGranted(user, nameof(SpoUser.PasswordHash)) && ReferenceEquals(expected.Hash, user.PasswordHash)
        && expected.MustChange == user.MustChangePassword;

    internal static bool ChangesCredential(SpoSavingContext save)
    {
        foreach (var name in save.ChangedProperties)
            if (name is nameof(SpoUser.PasswordHash) or nameof(SpoUser.MustChangePassword))
                return true;
        return false;
    }

    internal static async ValueTask<string?> PasswordOfAsync(ISpoObjectSpace space, SpoUser user, bool async, CancellationToken cancellationToken)
    {
        // A system caller may assign the credential directly, which the package never prepared: its staged value is the one that will be stored.
        if (space.IsNewObject(user) || IsPrepared(space, user) || (space.Context.IsSystem && space.IsModifiedObject(user)))
            return user.PasswordHash;
        using var elevated = PackageReads.Elevate(space);
        var rows = await RuleData.ListAsync(space.Query<SpoUser>().Where(candidate => candidate.Id == user.Id).Select(candidate => candidate.PasswordHash),
            async, cancellationToken).ConfigureAwait(false);
        return rows.Count == 0 ? null : rows[0];
    }

    internal static async ValueTask<bool> HasExternalAsync(ISpoObjectSpace space, SpoUser user, bool async, CancellationToken cancellationToken)
    {
        HashSet<Guid> removed = [];
        foreach (var login in space.ModifiedObjects.OfType<SpoUserLogin>())
        {
            if (login.UserId != user.Id || login.Kind != LoginKind.External)
                continue;
            if (space.IsObjectToDelete(login))
                removed.Add(login.Id);
            else if (space.IsNewObject(login))
                return true;
        }
        if (space.IsNewObject(user))
            return false;
        using var elevated = PackageReads.Elevate(space);
        var stored = await RuleData.ListAsync(space.Query<SpoUserLogin>()
            .Where(login => login.UserId == user.Id && login.Kind == LoginKind.External).Select(login => login.Id), async, cancellationToken).ConfigureAwait(false);
        return stored.Any(id => !removed.Contains(id));
    }

    private static async ValueTask<bool> HasPasskeyAsync(ISpoObjectSpace space, SpoUser user, bool async, CancellationToken cancellationToken)
    {
        if (PasswordSettings.RealmOf(space)?.Passkeys is null)
            return false;
        HashSet<Guid> removed = [];
        foreach (var passkey in space.ModifiedObjects.OfType<SpoPasskey>())
        {
            if (passkey.UserId != user.Id)
                continue;
            if (space.IsObjectToDelete(passkey))
                removed.Add(passkey.Id);
            else if (space.IsNewObject(passkey))
                return true;
        }
        if (space.IsNewObject(user))
            return false;
        using var elevated = PackageReads.Elevate(space);
        var stored = await RuleData.ListAsync(space.Query<SpoPasskey>().Where(row => row.UserId == user.Id).Select(row => row.Id),
            async, cancellationToken).ConfigureAwait(false);
        return stored.Any(id => !removed.Contains(id));
    }

    internal static async ValueTask CheckSaved(SpoSavingContext save, SpoUser user, bool async)
    {
        if (PasswordSettings.RealmOf(save.Space) is not { IsExternal: false } realm || save.Space.IsObjectToDelete(user))
            return;
        var credentialChanged = ChangesCredential(save);
        var enforceNew = save.IsNew && (realm.EnforcesPrimaryFactors || ServiceUsers.TryGetValue(user, out _));
        if (!credentialChanged && !enforceNew)
            return;

        if (credentialChanged && !save.ExecutionContext.IsSystem && !IsPrepared(save.Space, user))
        {
            save.Reject(SpoSecurityException.SecurityDataDenied, SecurityMessages.SecurityDataDenied, nameof(SpoUser.PasswordHash));
            return;
        }

        var hash = user.PasswordHash;
        if (hash is not null && realm.PasswordLoginMode == SpoPasswordLogin.Disabled)
        {
            save.Reject(SpoSecurityException.PasswordLoginUnavailable, SecurityMessages.PasswordLoginUnavailable);
            return;
        }

        if (hash is not null && realm.PasswordLoginMode == SpoPasswordLogin.Enabled)
            return;

        var hasExternal = await HasExternalAsync(save.Space, user, async, save.CancellationToken).ConfigureAwait(false);
        if (hash is not null && hasExternal && realm.PasswordLoginMode == SpoPasswordLogin.DisabledWhenExternalLinked)
            save.Reject(SpoSecurityException.PasswordLoginUnavailable, SecurityMessages.PasswordLoginUnavailable);
        else if (hash is null && !hasExternal && !await HasPasskeyAsync(save.Space, user, async, save.CancellationToken).ConfigureAwait(false))
            save.Reject(SpoSecurityException.PrimaryFactorRequired, SecurityMessages.PrimaryFactorRequired);
    }

    internal static async ValueTask CheckRemoval(SpoDeletingContext delete, SpoUser user, bool async)
    {
        if (delete.Space.IsObjectToDelete(user))
            return;
        var realm = PasswordSettings.RealmOf(delete.Space)!;
        if (realm.PasswordLoginMode != SpoPasswordLogin.Disabled)
        {
            var hash = await PasswordOfAsync(delete.Space, user, async, delete.CancellationToken).ConfigureAwait(false);
            if (PasswordSettings.IsValidCredential(realm, hash))
                return;
        }
        if (!await HasExternalAsync(delete.Space, user, async, delete.CancellationToken).ConfigureAwait(false)
            && !await HasPasskeyAsync(delete.Space, user, async, delete.CancellationToken).ConfigureAwait(false))
            delete.Reject(SpoSecurityException.PrimaryFactorRequired, SecurityMessages.PrimaryFactorRequired);
    }

    internal static async ValueTask CheckLinked(SpoSavingContext save, SpoUser user, bool async)
    {
        if (PasswordSettings.RealmOf(save.Space)?.PasswordLoginMode == SpoPasswordLogin.DisabledWhenExternalLinked
            && await PasswordOfAsync(save.Space, user, async, save.CancellationToken).ConfigureAwait(false) is not null)
            save.Reject(SpoSecurityException.PasswordLoginUnavailable, SecurityMessages.PasswordLoginUnavailable);
    }
}
