using System.Security.Cryptography;
using System.Text;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Protection;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Security.Passwords;

namespace Frelis.SPO.Security;

internal sealed class SecondFactorService(SecurityRealm realm)
{
    internal enum Check
    {
        Rejected,
        Accepted,
        KeyUnavailable,
        Busy,
    }

    internal readonly record struct Requirement(bool SecondFactorRequired, bool EnrollmentRequired);
    private sealed record Policy(SpoMfaRequirement Requirement, bool TrustExternal);

    internal async Task<Requirement> DecideAsync(ISpoObjectSpace space, SpoUser user, bool verifiedExternal, bool alreadySatisfied, CancellationToken ct)
    {
        var policy = await ReadPolicyAsync(space, ct).ConfigureAwait(false);
        if (alreadySatisfied || policy.Requirement == SpoMfaRequirement.Off)
            return default;
        if (verifiedExternal && policy.TrustExternal)
            return default;

        var enrolled = await space.Query<SpoLoginState>().Where(row => row.UserId == user.Id && row.ConfirmedUtc != null)
            .AnyAsync(ct).ConfigureAwait(false);
        if (enrolled || (realm.Passkeys is not null && await space.Query<SpoPasskey>().Where(row => row.UserId == user.Id)
                .AnyAsync(ct).ConfigureAwait(false)))
            return new(true, false);
        var required = policy.Requirement == SpoMfaRequirement.Required
            || (policy.Requirement == SpoMfaRequirement.RequiredForAdmins && await IsAdministratorAsync(space, user.Id, ct).ConfigureAwait(false));
        return new(false, required);
    }

    internal async Task<SpoAuthenticatorEnrollment> BeginAsync(ISpoObjectSpace space, SpoUser user, DateTime now, CancellationToken ct,
        DateTime? deadline = null, bool secondFactorSatisfied = false, bool verifiedExternal = false)
    {
        var policy = await ReadPolicyAsync(space, ct).ConfigureAwait(false);
        if (policy.Requirement == SpoMfaRequirement.Off)
            throw SpoSecurityException.MfaConfiguration();
        var state = await StateOfAsync(space, user.Id, ct).ConfigureAwait(false);
        if (state?.ConfirmedUtc is not null)
            throw SpoSecurityException.ContextDenied();

        using var key = await OpenKeyAsync(space, null, ct).ConfigureAwait(false);
        if (state is null)
        {
            state = space.CreateObject<SpoLoginState>();
            state.User = user;
        }
        var secret = RandomNumberGenerator.GetBytes(Totp.SecretLength);
        string setup;
        try
        {
            state.KeyId = key.Id;
            state.EncryptedSecret = AuthenticatorSecret.Encrypt(secret, key.Key, SecurityVersions.TenantKey(space.Context), user.Id, state.Id);
            setup = AuthenticatorSecret.Base32(secret);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secret);
        }

        state.EnrollmentStamp = user.SecurityStamp;
        var expiry = now.Add(ChallengeStore.Lifetime);
        state.EnrollmentExpiresUtc = deadline is { } limit && limit < expiry ? limit : expiry;
        state.LastAcceptedStep = null;
        var pending = await ChallengeStore.IssueAsync(space, user, ChallengePurpose.Enrollment, now, ct,
            secondFactorSatisfied, verifiedExternal, deadline: state.EnrollmentExpiresUtc).ConfigureAwait(false);
        return new(setup, state.EnrollmentExpiresUtc, pending);
    }

    internal async Task<Check> CheckTotpAsync(ISpoObjectSpace space, SpoUser user, string code, DateTime now, bool enrollment, CancellationToken ct)
    {
        if (enrollment && (await ReadPolicyAsync(space, ct).ConfigureAwait(false)).Requirement == SpoMfaRequirement.Off)
            return Check.Rejected;
        var state = await StateOfAsync(space, user.Id, ct).ConfigureAwait(false);
        if (state is null || (enrollment
            ? state.ConfirmedUtc is not null || state.EnrollmentExpiresUtc <= now || !SecurityService.StampMatches(state.EnrollmentStamp, user.SecurityStamp)
            : state.ConfirmedUtc is null))
            return Check.Rejected;

        try
        {
            using var key = await OpenKeyAsync(space, state.KeyId, ct).ConfigureAwait(false);
            if (!TryAccept(state, key, SecurityVersions.TenantKey(space.Context), user.Id, code, now, out var step))
                return Check.Rejected;
            state.LastAcceptedStep = step;
            if (enrollment)
                state.ConfirmedUtc = now;
            return Check.Accepted;
        }
        catch (Exception error) when (IsKeyUnavailable(error))
        {
            return Check.KeyUnavailable;
        }
    }

    internal async Task<Check> UseRecoveryAsync(ISpoObjectSpace space, SpoUser user, string code, DateTime now, CancellationToken ct)
    {
        var entries = await space.Query<SpoRecoveryCode>().Where(row => row.UserId == user.Id && row.UsedUtc == null)
            .Take(RecoveryCodes.Count + 1).Select(row => new RecoveryRow(row.Id, row.KeyId, row.Digest)).ToListAsync(ct).ConfigureAwait(false);
        if (entries.Count > RecoveryCodes.Count)
            return Check.Rejected;
        Guid? matched = null;
        try
        {
            foreach (var group in entries.GroupBy(row => row.KeyId))
            {
                using var key = await OpenKeyAsync(space, group.Key, ct).ConfigureAwait(false);
                var digest = RecoveryCodes.Digest(code, key.Key, user.Id);
                if (digest is null)
                    return Check.Rejected;
                try
                {
                    var preimage = Convert.ToHexString(digest);
                    foreach (var candidate in group)
                    {
                        var verifier = candidate.Digest.Length <= 120 ? Encoding.ASCII.GetString(candidate.Digest) : null;
                        var verification = await realm.SignInPasswordVerifier.VerifyAsync(preimage, verifier, true, ct).ConfigureAwait(false);
                        if (verification.Status == PasswordHashStatus.Busy)
                            return Check.Busy;
                        if (verification.Status == PasswordHashStatus.Succeeded)
                            matched = candidate.Id;
                    }
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(digest);
                }
            }
        }
        catch (Exception error) when (IsKeyUnavailable(error))
        {
            return Check.KeyUnavailable;
        }

        if (matched is not { } entry)
            return Check.Rejected;
        // The conditional update guards a second use; it marks the row one millisecond early. The row is loaded first so the use is also a tracked
        // change: it triggers the typed event, and the service reads its exact time back after the commit, so a Committing handler that holds the
        // row back is found and the unit does not stand.
        var tracked = await space.Query<SpoRecoveryCode>().Where(row => row.Id == entry && row.UserId == user.Id).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        var provisional = now.AddMilliseconds(-1);
        var changed = await space.Query<SpoRecoveryCode>().Where(row => row.Id == entry && row.UserId == user.Id && row.UsedUtc == null).WithoutHooks()
            .ExecuteUpdateAsync(set => set.Set(row => row.UsedUtc, (DateTime?)provisional), ct).ConfigureAwait(false);
        if (changed != 1 || tracked is null)
            return Check.Rejected;
        tracked.UsedUtc = now; // the row's saving hook stages the event, written in this unit's transaction
        return Check.Accepted;
    }

    internal async Task<IReadOnlyList<string>> RegenerateAsync(ISpoObjectSpace space, SpoUser user, CancellationToken ct)
    {
        var policy = await ReadPolicyAsync(space, ct).ConfigureAwait(false);
        var state = await StateOfAsync(space, user.Id, ct).ConfigureAwait(false);
        if (policy.Requirement == SpoMfaRequirement.Off || state?.ConfirmedUtc is null)
            throw SpoSecurityException.ContextDenied();

        using var key = await OpenKeyAsync(space, null, ct).ConfigureAwait(false);
        await space.Query<SpoRecoveryCode>().Where(row => row.UserId == user.Id).ExecuteDeleteAsync(ct).ConfigureAwait(false);
        var result = new List<string>(RecoveryCodes.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (result.Count < RecoveryCodes.Count)
        {
            var code = RecoveryCodes.Generate();
            if (!seen.Add(code))
                continue;
            var row = space.CreateObject<SpoRecoveryCode>();
            row.User = user;
            row.KeyId = key.Id;
            var digest = RecoveryCodes.Digest(code, key.Key, user.Id)!;
            try
            {
                var hash = await realm.SignInPasswordVerifier.HashAsync(Convert.ToHexString(digest), ct).ConfigureAwait(false);
                if (hash.Status != PasswordHashStatus.Succeeded || hash.Phc is null)
                    throw SpoSecurityException.PasswordBusy();
                row.Digest = Encoding.ASCII.GetBytes(hash.Phc);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(digest);
            }
            result.Add(code);
        }

        return result.AsReadOnly();
    }

    private async Task<Policy> ReadPolicyAsync(ISpoObjectSpace space, CancellationToken ct)
    {
        var tenant = SecurityVersions.TenantKey(space.Context);
        var stored = await space.Query<SpoSecuritySettings>().FirstOrDefaultAsync(row => row.Tenant == tenant, ct).ConfigureAwait(false);
        var requirement = stored?.MfaRequirement ?? realm.MfaRequirement;
        if (!Enum.IsDefined(requirement) || requirement < realm.MfaRequirement)
            throw SpoSecurityException.MfaConfiguration();
        return new(requirement, realm.ExternalMfaMode == SpoExternalLoginMfa.TenantChooses && stored?.ExternalLoginSatisfiesMfa == true);
    }

    private static async Task<bool> IsAdministratorAsync(ISpoObjectSpace space, Guid userId, CancellationToken ct)
    {
        var assigned = await space.Query<SpoUserRole>().Where(row => row.UserId == userId).Select(row => row.RoleId).ToListAsync(ct).ConfigureAwait(false);
        if (assigned.Count == 0)
            return false;
        var administrators = await space.Query<SpoRole>().Where(role => role.IsAdministrative).Select(role => role.Id).ToListAsync(ct).ConfigureAwait(false);
        var edges = await RoleGraph.LoadAsync(space, ct).ConfigureAwait(false);
        return new RoleGraph(edges).Closure(assigned).Overlaps(administrators);
    }

    private static Task<SpoLoginState?> StateOfAsync(ISpoObjectSpace space, Guid user, CancellationToken ct) =>
        space.Query<SpoLoginState>().Where(row => row.UserId == user).FirstOrDefaultAsync(ct);

    private static Task<UnwrappedKey> OpenKeyAsync(ISpoObjectSpace space, Guid? id, CancellationToken ct) =>
        ((SpoObjectSpace)space).OpenSecurityPurposeKeyAsync(id, ct);

    internal static bool IsKeyUnavailable(Exception error) =>
        error is SpoTenantKeyUnavailableException or SpoTenantKeyMismatchException or SpoKeyUnknownException;

    private static bool TryAccept(SpoLoginState state, UnwrappedKey key, Guid tenant, Guid user, string code, DateTime now, out long step)
    {
        Span<byte> secret = stackalloc byte[Totp.SecretLength];
        try
        {
            step = -1;
            return AuthenticatorSecret.TryDecrypt(state.EncryptedSecret, key.Key, tenant, user, state.Id, secret)
                && Totp.TryAccept(secret, code, new DateTimeOffset(now, TimeSpan.Zero), state.LastAcceptedStep, out step);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secret);
        }
    }

    private sealed record RecoveryRow(Guid Id, Guid KeyId, byte[] Digest);
}
