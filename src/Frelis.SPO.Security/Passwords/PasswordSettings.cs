using System.Security.Cryptography;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Security.Resources;

namespace Frelis.SPO.Security.Passwords;

internal static class PasswordSettings
{
    internal static SecurityRealm? RealmOf(ISpoObjectSpace space) =>
        (space as SpoObjectSpace)?.Model.ContextAdmission as SecurityRealm;

    internal static SpoPasswordPolicy? Apply(SpoPasswordPolicy floor, SpoSecuritySettings? stored)
    {
        if (stored is null)
            return floor;

        try
        {
            var policy = new SpoPasswordPolicy(stored.PasswordMinimumLength ?? floor.MinimumLength,
                stored.PasswordMaximumLength ?? floor.MaximumLength, stored.PasswordRequireUppercase ?? floor.RequireUppercase,
                stored.PasswordRequireLowercase ?? floor.RequireLowercase, stored.PasswordRequireDigit ?? floor.RequireDigit,
                stored.PasswordRequireSymbol ?? floor.RequireSymbol);
            return policy.IsAtLeastAsStrictAs(floor) ? policy : null;
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    internal static bool CheckCredential(SpoSavingContext save, SpoUser user)
    {
        if (!save.ExecutionContext.IsSystem && !PrimaryFactors.IsPrepared(save.Space, user))
        {
            save.Reject(SpoSecurityException.SecurityDataDenied, SecurityMessages.SecurityDataDenied, nameof(SpoUser.PasswordHash));
            return false;
        }

        if (IsCredentialSupported(RealmOf(save.Space), user.PasswordHash))
            return true;

        save.Reject(SpoSecurityException.PasswordHashInvalid, SecurityMessages.PasswordHashInvalid, nameof(SpoUser.PasswordHash));
        return false;
    }

    // Existing eligible credentials can be verified and rehashed after a configuration upgrade.
    internal static bool IsValidCredential(SecurityRealm? realm, string? hash) =>
        hash is not null && CheckHash(realm, hash, requireConfiguredCosts: false);

    // Newly persisted credentials must meet the configured costs. An account may deliberately have no password.
    internal static bool IsCredentialSupported(SecurityRealm? realm, string? hash) =>
        hash is null || CheckHash(realm, hash, requireConfiguredCosts: true);

    private static bool CheckHash(SecurityRealm? realm, string hash, bool requireConfiguredCosts)
    {
        if (realm is not { Passwords: not null })
            return false;

        var settings = realm.PasswordHashSettings;
        Span<byte> salt = stackalloc byte[PhcString.SaltLength];
        Span<byte> tag = stackalloc byte[PhcString.TagLength];
        try
        {
            return PhcString.TryRead(hash, settings, salt, tag, out var memoryKiB, out var passes)
                && (!requireConfiguredCosts || memoryKiB >= settings.MemoryKiB && passes >= settings.Passes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(salt);
            CryptographicOperations.ZeroMemory(tag);
        }
    }
}
