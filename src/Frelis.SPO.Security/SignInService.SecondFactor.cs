using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Query;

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
        return await AtKeyBoundaryAsync(() => CommittedAsync(space, async _ =>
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
        return await AtKeyBoundaryAsync(() => CommittedAsync(space, async _ =>
        {
            var user = await RequireUnlockedAsync(space, found.UserId, found.Stamp, ct).ConfigureAwait(false);
            var now = Now();
            var current = await ChallengeStore.RefreshAsync(space, found, now, ct).ConfigureAwait(false);
            if (current is null || !await ChallengeStore.UseAsync(space, current, now, ct).ConfigureAwait(false))
                throw SpoSecurityException.ContextDenied();
            var enrollment = await secondFactors.BeginAsync(space, user, now, ct, current.ExpiresUtc,
                current.SecondFactorSatisfied == true, current.VerifiedExternal == true).ConfigureAwait(false);
            // The setup is asynchronous: the deadline of the parent is judged again, at the time of commit, so neither the consumption nor the setup stands.
            if (current.ExpiresUtc <= Now())
                throw SpoSecurityException.ContextDenied();
            await CommitRequiredAsync(space, ct).ConfigureAwait(false);
            return enrollment;
        }, cancellationToken: ct)).ConfigureAwait(false);
    }

    internal async Task<IReadOnlyList<string>> RegenerateRecoveryAsync(SpoSecurityContext context, CancellationToken ct) =>
        (await RegenerateAsync(context, ct).ConfigureAwait(false)).Codes;

    internal async Task<SpoRecoveryCodesResult> RegenerateRecoveryWithContextAsync(SpoSecurityContext context, CancellationToken ct)
    {
        var (codes, stamp) = await RegenerateAsync(context, ct).ConfigureAwait(false);
        // The codes are committed: from here the caller's cancellation cannot turn them into an exception, because they are shown once.
        SpoSecurityContext? fresh = null;
        try
        {
            fresh = await service.CreateContextAsync(context.TenantId, context.UserKey!.Value, stamp, context.CurrentCompanyId, context.ActiveCompanyIds,
                CancellationToken.None).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Any failure, a lost connection too: the old codes are gone and the new ones exist only here. No context fails closed.
        catch (Exception)
        {
        }
#pragma warning restore CA1031
        return new(codes, fresh);
    }

    private async Task<(IReadOnlyList<string> Codes, Guid Stamp)> RegenerateAsync(SpoSecurityContext context, CancellationToken ct)
    {
        var (userId, stamp) = ContextUser(context);
        await using var space = Open(context.TenantId);
        // The Argon2id hashes are made before the write transaction opens, so the database write lock is not held for them; the transaction
        // applies the codes only if the user, the factor and the key are still those the codes were made against.
        var plan = await AtKeyBoundaryAsync(async () =>
        {
            var current = await space.Query<SpoUser>().Where(row => row.Id == userId).Select(row => new UserStampActiveRow(row.SecurityStamp, row.IsActive))
                .FirstOrDefaultAsync(ct).ConfigureAwait(false);
            if (current is not { IsActive: true } || !SecurityService.StampMatches(current.SecurityStamp, stamp))
                throw SpoSecurityException.ContextDenied();
            return await secondFactors.PrepareRegenerationAsync(space, userId, ct).ConfigureAwait(false);
        }).ConfigureAwait(false);
        return await AtKeyBoundaryAsync(() => CommittedAsync(space, async _ =>
        {
            var user = await RequireUnlockedAsync(space, userId, stamp, ct, checksNoCode: true).ConfigureAwait(false);
            var codes = await secondFactors.ApplyRegenerationAsync(space, user, plan, ct).ConfigureAwait(false);
            SecurityVersions.TouchUser(space, user);
            await CommitRequiredAsync(space, ct).ConfigureAwait(false);
            return (codes, user.SecurityStamp);
        }, cancellationToken: ct)).ConfigureAwait(false);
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

        // The recovery code's slow hash checks run before the write transaction opens; the transaction consumes only the row that matched.
        // They are not paid for when the transaction would refuse the user anyway, or one handle could be repeated for them until it expires.
        if (method == FactorMethod.Recovery && !await HashingWorthwhileAsync(space, found, passwordChange: false, ct).ConfigureAwait(false))
            return await FailAsync(space, ct).ConfigureAwait(false);
        var proof = method == FactorMethod.Recovery
            ? await secondFactors.VerifyRecoveryAsync(space, found.UserId, code, ct).ConfigureAwait(false)
            : default;
        (Outcome Result, bool EnteredLockout) attempt;
        try
        {
            attempt = await CommittedAsync(space, async _ =>
            {
                var user = await LockUserAsync(space, found.UserId, ct).ConfigureAwait(false);
                if (!Usable(user, found.Stamp))
                    return (new Outcome(SpoSignInStatus.Failed), false);
                var state = await StateOfAsync(space, found.UserId, ct).ConfigureAwait(false);
                var now = Now();
                if (IsLocked(user!, state, now))
                    return (new Outcome(SpoSignInStatus.Failed), false);

                var current = await ChallengeStore.RefreshAsync(space, found, now, ct).ConfigureAwait(false);
                if (current is null)
                    return (new Outcome(SpoSignInStatus.Failed), false);
                var check = method == FactorMethod.Recovery
                    ? proof.Status == SecondFactorService.Check.Accepted
                        ? await secondFactors.ConsumeRecoveryAsync(space, user!, proof.RowId, now, ct).ConfigureAwait(false)
                        : proof.Status
                    : await secondFactors.CheckTotpAsync(space, user!, code, now, enrollment, ct).ConfigureAwait(false);
                if (check == SecondFactorService.Check.KeyUnavailable)
                    return (new Outcome(SpoSignInStatus.Failed, user, Reason: SpoSignInFailureReason.KeyUnavailable), false);
                if (check == SecondFactorService.Check.Busy)
                    return (new Outcome(SpoSignInStatus.Failed, user), false);
                now = Now();
                if (check == SecondFactorService.Check.Rejected)
                {
                    var recorded = await ChallengeStore.RejectAsync(space, current, now, ct).ConfigureAwait(false);
                    if (!recorded)
                        return (new Outcome(SpoSignInStatus.Failed, user), false);
                    var locked = CountFailure(space, user!, state, now);
                    await CommitRequiredAsync(space, ct).ConfigureAwait(false);
                    return (new Outcome(SpoSignInStatus.Failed, user), locked);
                }

                // Both the factor's state and its pending handle must change in the same transaction.
                if (!await ChallengeStore.UseAsync(space, current, now, ct).ConfigureAwait(false))
                    throw new ContinuationChangedException();
                if (enrollment)
                    SecurityVersions.TouchUser(space, user!);

                var verifiedExternal = current.VerifiedExternal == true;
                var factors = await secondFactors.DecideAsync(space, user!, verifiedExternal, true, ct).ConfigureAwait(false);
                var result = await ContinueAsync(space, user!, state, factors, verifiedExternal, true, now, ct).ConfigureAwait(false);
                return (result, false);
            }, cancellationToken: ct).ConfigureAwait(false);
        }
        catch (ContinuationChangedException)
        {
            return await FailAsync(space, ct).ConfigureAwait(false);
        }

        if (attempt.EnteredLockout)
            await AuditAsync(space, SpoAuditKind.LockedOut, attempt.Result.User, committed: true, ct).ConfigureAwait(false);
        return await ToResultAsync(space, tenant, attempt.Result, ct).ConfigureAwait(false);
    }

    private (Guid UserId, Guid Stamp) ContextUser(SpoSecurityContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!realm.Admits(context) || context.Handle.UserKey is not { } user || context.Handle.Stamp is not { } stamp)
            throw SpoSecurityException.ContextDenied();
        return (user, stamp);
    }

    // A temporary password lock stops the steps of a sign-in and those that check a code; checksNoCode is for what a signed-in session does
    // beside them, which only an administrator's lock stops.
    private async Task<SpoUser> RequireUnlockedAsync(ISpoObjectSpace space, Guid userId, Guid stamp, CancellationToken ct, bool checksNoCode = false)
    {
        var user = await LockUserAsync(space, userId, ct).ConfigureAwait(false);
        if (!Usable(user, stamp))
            throw SpoSecurityException.ContextDenied();
        var state = await StateOfAsync(space, userId, ct).ConfigureAwait(false);
        if (user!.IsLocked == true || (!checksNoCode && IsTemporarilyLocked(state, Now())))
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
