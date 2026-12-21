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

    /// <summary>The result of checking a submitted recovery code before the write transaction: a status and, when it matched, the stored row.</summary>
    internal readonly record struct RecoveryProof(Check Status, Guid RowId);

    // The slow hash checks run here, before the write transaction and its lock open, against a snapshot of the unused rows. The transaction then
    // consumes only the row that matched (ConsumeRecoveryAsync), so two uses of one code still end with exactly one winner.
    internal async Task<RecoveryProof> VerifyRecoveryAsync(ISpoObjectSpace space, Guid userId, string code, CancellationToken ct)
    {
        var entries = await space.Query<SpoRecoveryCode>().Where(row => row.UserId == userId && row.UsedUtc == null)
            .Take(RecoveryCodes.Count + 1).Select(row => new RecoveryRow(row.Id, row.KeyId, row.Digest)).ToListAsync(ct).ConfigureAwait(false);
        if (entries.Count > RecoveryCodes.Count)
            return new(Check.Rejected, Guid.Empty);
        Guid? matched = null;
        try
        {
            foreach (var group in entries.GroupBy(row => row.KeyId))
            {
                using var key = await ((SpoObjectSpace)space).OpenSecurityKeyOutsideBlockAsync(group.Key, ct).ConfigureAwait(false);
                var digest = RecoveryCodes.Digest(code, key.Key, userId);
                if (digest is null)
                    return new(Check.Rejected, Guid.Empty);
                try
                {
                    var preimage = Convert.ToHexString(digest);
                    foreach (var candidate in group)
                    {
                        var verifier = candidate.Digest.Length <= 120 ? Encoding.ASCII.GetString(candidate.Digest) : null;
                        var verification = await realm.SignInPasswordVerifier.VerifyAsync(preimage, verifier, true, ct).ConfigureAwait(false);
                        if (verification.Status == PasswordHashStatus.Busy)
                            return new(Check.Busy, Guid.Empty);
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
            return new(Check.KeyUnavailable, Guid.Empty);
        }

        return matched is { } entry ? new(Check.Accepted, entry) : new(Check.Rejected, Guid.Empty);
    }

    internal async Task<Check> ConsumeRecoveryAsync(ISpoObjectSpace space, SpoUser user, Guid entry, DateTime now, CancellationToken ct)
    {
        // The conditional update guards a second use; it marks the row one millisecond early. The row is loaded first so the use is also a tracked
        // change: it triggers the typed event, and the service reads its exact time back after the commit, so a Committing handler that holds the
        // row back is found and the unit does not stand. A row that is gone (codes regenerated meanwhile) or already used is not consumed.
        var tracked = await space.Query<SpoRecoveryCode>().Where(row => row.Id == entry && row.UserId == user.Id).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        var provisional = now.AddMilliseconds(-1);
        var changed = await space.Query<SpoRecoveryCode>().Where(row => row.Id == entry && row.UserId == user.Id && row.UsedUtc == null).WithoutHooks()
            .ExecuteUpdateAsync(set => set.Set(row => row.UsedUtc, (DateTime?)provisional), ct).ConfigureAwait(false);
        if (changed != 1 || tracked is null)
            return Check.Rejected;
        tracked.UsedUtc = now; // the row's saving hook stages the event, written in this unit's transaction
        return Check.Accepted;
    }

    /// <summary>New recovery codes and their stored hashes, made before the write transaction, and the state they were made against.</summary>
    internal sealed record RegenerationPlan(IReadOnlyList<string> Codes, IReadOnlyList<byte[]> Hashes, Guid KeyId, Guid UserStamp, Guid StateId,
        Guid StateKeyId, DateTime ConfirmedUtc);

    // Everything slow happens here. The active key is read outside a transaction to derive the cheap per-code digests; the Argon2id hashes
    // are then made with no transaction open. ApplyRegenerationAsync decides again under the row lock.
    internal async Task<RegenerationPlan> PrepareRegenerationAsync(ISpoObjectSpace space, Guid userId, CancellationToken ct)
    {
        var account = await space.Query<SpoUser>().Where(row => row.Id == userId).Select(row => new UserStampRow(row.SecurityStamp)).FirstOrDefaultAsync(ct)
            .ConfigureAwait(false) ?? throw SpoSecurityException.ContextDenied();
        var state = await space.Query<SpoLoginState>().Where(row => row.UserId == userId)
            .Select(row => new FactorIdentityRow(row.Id, row.KeyId, row.ConfirmedUtc)).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (state?.ConfirmedUtc is not { } confirmed)
            throw SpoSecurityException.ContextDenied();

        var codes = new List<string>(RecoveryCodes.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (codes.Count < RecoveryCodes.Count)
        {
            var code = RecoveryCodes.Generate();
            if (seen.Add(code))
                codes.Add(code);
        }

        var digests = new List<byte[]>(codes.Count);
        try
        {
            Guid? opened = null;
            // The active key is read with no transaction, so no commit hook of the host runs for it. Only a tenant that has no security key yet
            // needs a transaction, to make one; that happens once.
            if (await ((SpoObjectSpace)space).FindActiveSecurityKeyOutsideBlockAsync(ct).ConfigureAwait(false) is { } active)
            {
                using (active)
                {
                    foreach (var code in codes)
                        digests.Add(RecoveryCodes.Digest(code, active.Key, userId)!);
                    opened = active.Id;
                }
            }
            else
            {
                try
                {
                    await space.ExecuteInTransactionAsync(async _ =>
                    {
                        using var key = await OpenKeyAsync(space, null, ct).ConfigureAwait(false);
                        foreach (var code in codes)
                            digests.Add(RecoveryCodes.Digest(code, key.Key, userId)!);
                        opened = key.Id;
                        return key.Id;
                    }, null, ct).ConfigureAwait(false);
                }
                catch (SpoAfterCommitException) when (opened is not null)
                {
                    // The key was made and committed; a host hook that runs after it failed. The digests stand.
                }
            }

            var keyId = opened!.Value;

            var hashes = new List<byte[]>(codes.Count);
            foreach (var digest in digests)
            {
                var hash = await realm.SignInPasswordVerifier.HashAsync(Convert.ToHexString(digest), ct).ConfigureAwait(false);
                if (hash.Status != PasswordHashStatus.Succeeded || hash.Phc is null)
                    throw SpoSecurityException.PasswordBusy();
                hashes.Add(Encoding.ASCII.GetBytes(hash.Phc));
            }
            return new(codes, hashes, keyId, account.SecurityStamp, state.Id, state.KeyId, confirmed);
        }
        finally
        {
            foreach (var digest in digests)
                CryptographicOperations.ZeroMemory(digest);
        }
    }

    // Runs under the user's row lock: the plan stands only if the user, the factor and the active key are still those it was made against. Any
    // change is the same denial a concurrent change gets elsewhere, and nothing has been written yet.
    internal async Task<IReadOnlyList<string>> ApplyRegenerationAsync(ISpoObjectSpace space, SpoUser user, RegenerationPlan plan, CancellationToken ct)
    {
        var policy = await ReadPolicyAsync(space, ct).ConfigureAwait(false);
        var state = await StateOfAsync(space, user.Id, ct).ConfigureAwait(false);
        if (policy.Requirement == SpoMfaRequirement.Off || state?.ConfirmedUtc is null)
            throw SpoSecurityException.ContextDenied();
        if (!SecurityService.StampMatches(user.SecurityStamp, plan.UserStamp) || state.Id != plan.StateId || state.KeyId != plan.StateKeyId
            || state.ConfirmedUtc != plan.ConfirmedUtc)
            throw SpoSecurityException.ContextDenied();
        using (var key = await OpenKeyAsync(space, null, ct).ConfigureAwait(false))
        {
            if (key.Id != plan.KeyId)
                throw SpoSecurityException.ContextDenied();
        }

        await space.Query<SpoRecoveryCode>().Where(row => row.UserId == user.Id).ExecuteDeleteAsync(ct).ConfigureAwait(false);
        for (var index = 0; index < plan.Codes.Count; index++)
        {
            var row = space.CreateObject<SpoRecoveryCode>();
            row.User = user;
            row.KeyId = plan.KeyId;
            row.Digest = plan.Hashes[index];
        }

        return plan.Codes;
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
