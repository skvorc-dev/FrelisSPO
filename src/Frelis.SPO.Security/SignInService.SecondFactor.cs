using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.ObjectSpace;

namespace Frelis.SPO.Security;

internal sealed partial class SignInService
{
    internal enum FactorMethod
    {
        Totp,
        Recovery,
        Enrollment,
    }

    private sealed class ContinuationChangedException : Exception;

    internal async Task<SpoAuthenticatorEnrollment> BeginEnrollmentAsync(SpoSecurityContext context, CancellationToken ct)
    {
        var (userId, stamp) = ContextUser(context);
        await using var space = Open(context.TenantId);
        return await AtKeyBoundaryAsync(() => space.ExecuteInTransactionAsync(async _ =>
        {
            var user = await RequireUnlockedAsync(space, userId, stamp, ct).ConfigureAwait(false);
            var result = await secondFactors.BeginAsync(space, user, Now(), ct).ConfigureAwait(false);
            await CommitRequiredAsync(space, ct).ConfigureAwait(false);
            return result;
        }, cancellationToken: ct)).ConfigureAwait(false);
    }

    internal async Task<SpoAuthenticatorEnrollment> BeginEnrollmentAsync(Guid? tenant, SpoPendingHandle handle, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(handle);
        await using var space = Open(tenant);
        var found = await ChallengeStore.FindAsync(space, handle, ChallengePurpose.Enrollment, Now(), ct).ConfigureAwait(false)
            ?? throw SpoSecurityException.ContextDenied();
        return await AtKeyBoundaryAsync(() => space.ExecuteInTransactionAsync(async _ =>
        {
            var user = await RequireUnlockedAsync(space, found.UserId, found.Stamp, ct).ConfigureAwait(false);
            var now = Now();
            var current = await ChallengeStore.RefreshAsync(space, found, now, ct).ConfigureAwait(false);
            if (current is null || !await ChallengeStore.UseAsync(space, current, now, ct).ConfigureAwait(false))
                throw SpoSecurityException.ContextDenied();
            var enrollment = await secondFactors.BeginAsync(space, user, now, ct, current.ExpiresUtc,
                current.SecondFactorSatisfied == true, current.VerifiedExternal == true).ConfigureAwait(false);
            await CommitRequiredAsync(space, ct).ConfigureAwait(false);
            return enrollment;
        }, cancellationToken: ct)).ConfigureAwait(false);
    }

    internal async Task<IReadOnlyList<string>> RegenerateRecoveryAsync(SpoSecurityContext context, CancellationToken ct)
    {
        var (userId, stamp) = ContextUser(context);
        await using var space = Open(context.TenantId);
        var result = await AtKeyBoundaryAsync(() => space.ExecuteInTransactionAsync(async _ =>
        {
            var user = await RequireUnlockedAsync(space, userId, stamp, ct).ConfigureAwait(false);
            var codes = await secondFactors.RegenerateAsync(space, user, ct).ConfigureAwait(false);
            SecurityVersions.TouchUser(space, user);
            await CommitRequiredAsync(space, ct).ConfigureAwait(false);
            return (User: user, Codes: codes);
        }, cancellationToken: ct)).ConfigureAwait(false);

        await AuditAsync(space, SpoAuditKind.RecoveryCodesRegenerated, result.User, committed: true, ct).ConfigureAwait(false);
        return result.Codes;
    }

    internal async Task<SpoSignInResult> CompleteSecondFactorAsync(Guid? tenant, SpoPendingHandle handle, string code, FactorMethod method, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(handle);
        ArgumentNullException.ThrowIfNull(code);
        await using var space = Open(tenant);
        var enrollment = method == FactorMethod.Enrollment;
        var purpose = enrollment ? ChallengePurpose.Enrollment : ChallengePurpose.SecondFactor;
        var found = await ChallengeStore.FindAsync(space, handle, purpose, Now(), ct).ConfigureAwait(false);
        if (found is null)
            return await FailAsync(space, ct).ConfigureAwait(false);

        (Outcome Result, bool EnteredLockout, bool Verified) attempt;
        try
        {
            attempt = await space.ExecuteInTransactionAsync(async _ =>
            {
                var user = await LockUserAsync(space, found.UserId, ct).ConfigureAwait(false);
                if (!Usable(user, found.Stamp))
                    return (new Outcome(SpoSignInStatus.Failed), false, false);
                var state = await StateOfAsync(space, found.UserId, ct).ConfigureAwait(false);
                var now = Now();
                if (IsLocked(user!, state, now))
                    return (new Outcome(SpoSignInStatus.Failed), false, false);

                var current = await ChallengeStore.RefreshAsync(space, found, now, ct).ConfigureAwait(false);
                if (current is null)
                    return (new Outcome(SpoSignInStatus.Failed), false, false);
                var check = method == FactorMethod.Recovery
                    ? await secondFactors.UseRecoveryAsync(space, user!, code, now, ct).ConfigureAwait(false)
                    : await secondFactors.CheckTotpAsync(space, user!, code, now, enrollment, ct).ConfigureAwait(false);
                if (check == SecondFactorService.Check.KeyUnavailable)
                    return (new Outcome(SpoSignInStatus.Failed, user, Reason: SpoSignInFailureReason.KeyUnavailable), false, false);
                if (check == SecondFactorService.Check.Busy)
                    return (new Outcome(SpoSignInStatus.Failed, user), false, false);
                now = Now();
                if (check == SecondFactorService.Check.Rejected)
                {
                    var recorded = await ChallengeStore.RejectAsync(space, current, now, ct).ConfigureAwait(false);
                    if (!recorded)
                        return (new Outcome(SpoSignInStatus.Failed, user), false, false);
                    var locked = CountFailure(space, user!, state, now);
                    await CommitRequiredAsync(space, ct).ConfigureAwait(false);
                    return (new Outcome(SpoSignInStatus.Failed, user), locked, false);
                }

                // Both the factor's state and its pending handle must change in the same transaction.
                if (!await ChallengeStore.UseAsync(space, current, now, ct).ConfigureAwait(false))
                    throw new ContinuationChangedException();
                if (enrollment)
                    SecurityVersions.TouchUser(space, user!);

                var verifiedExternal = current.VerifiedExternal == true;
                var factors = await secondFactors.DecideAsync(space, user!, verifiedExternal, true, ct).ConfigureAwait(false);
                var result = await ContinueAsync(space, user!, state, factors, verifiedExternal, true, now, ct).ConfigureAwait(false);
                return (result, false, true);
            }, cancellationToken: ct).ConfigureAwait(false);
        }
        catch (ContinuationChangedException)
        {
            return await FailAsync(space, ct).ConfigureAwait(false);
        }

        if (attempt.EnteredLockout)
            await AuditAsync(space, SpoAuditKind.LockedOut, attempt.Result.User, committed: true, ct).ConfigureAwait(false);
        if (attempt.Verified && method is FactorMethod.Enrollment or FactorMethod.Recovery)
        {
            var auditKind = enrollment ? SpoAuditKind.MfaEnrolled : SpoAuditKind.RecoveryCodeUsed;
            await AuditAsync(space, auditKind, attempt.Result.User, committed: true, ct).ConfigureAwait(false);
        }
        return await ToResultAsync(space, tenant, attempt.Result, ct).ConfigureAwait(false);
    }

    private (Guid UserId, Guid Stamp) ContextUser(SpoSecurityContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!realm.Admits(context) || context.Handle.UserKey is not { } user || context.Handle.Stamp is not { } stamp)
            throw SpoSecurityException.ContextDenied();
        return (user, stamp);
    }

    private async Task<SpoUser> RequireUnlockedAsync(ISpoObjectSpace space, Guid userId, Guid stamp, CancellationToken ct)
    {
        var user = await LockUserAsync(space, userId, ct).ConfigureAwait(false);
        if (!Usable(user, stamp))
            throw SpoSecurityException.ContextDenied();
        var state = await StateOfAsync(space, userId, ct).ConfigureAwait(false);
        if (IsLocked(user!, state, Now()))
            throw SpoSecurityException.ContextDenied();
        return user!;
    }

    private static async Task<T> AtKeyBoundaryAsync<T>(Func<Task<T>> work)
    {
        try
        {
            return await work().ConfigureAwait(false);
        }
        catch (Exception error) when (SecondFactorService.IsKeyUnavailable(error))
        {
            throw SpoSecurityException.MfaKeys();
        }
    }
}
