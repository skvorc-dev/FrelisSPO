using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Security.Passwords;

namespace Frelis.SPO.Security;

internal sealed partial class SignInService
{
    private readonly SecurityService service;
    private readonly SecurityRealm realm;
    private readonly ISpoObjectSpaceFactory factory;
    private readonly TimeProvider clock;
    private readonly SecondFactorService secondFactors;
    private readonly PasswordHasher? passwordVerifier;

    internal SignInService(SecurityService service, SecurityRealm realm, ISpoObjectSpaceFactory factory, TimeProvider clock, PasswordHasher? passwordVerifier = null)
    {
        this.service = service;
        this.realm = realm;
        this.factory = factory;
        this.clock = clock;
        this.passwordVerifier = passwordVerifier;
        secondFactors = new SecondFactorService(realm);
    }

    internal const int MaximumFailedAttempts = 5;
    private static readonly TimeSpan LockoutDuration = TimeSpan.FromMinutes(15);
    private static readonly SpoSignInResult Failed = new(SpoSignInStatus.Failed);
    private static readonly SpoSignInResult Locked = new(SpoSignInStatus.LockedOut);
    // The reason of the audit entry of a password attempt against a locked account: the caller gets the ordinary failure, the host can tell.
    private const string LockedReason = "SignInFailed: account locked";

    private sealed record Candidate(Guid Id, Guid Stamp, bool Active, string? Hash);
    private sealed record ExternalCandidate(Guid UserId, string Provider, string Subject);
    private sealed record ExternalAccount(Guid Id, Guid Stamp, bool Active);
    private sealed record Rehash(string Replacement);
    private sealed record Outcome(SpoSignInStatus Status, SpoUser? User = null, SpoPendingHandle? Pending = null,
        SpoSignInFailureReason Reason = SpoSignInFailureReason.None, bool AccountLocked = false);

    internal async Task<SpoSignInResult> PasswordAsync(Guid? tenant, string userName, string password, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(userName);
        ArgumentNullException.ThrowIfNull(password);
        await using var space = Open(tenant);
        var normalized = Normalize(userName);
        var candidates = space.Query<SpoUser>().Where(user => normalized != null && user.NormalizedUserName == normalized)
            .Select(user => new Candidate(user.Id, user.SecurityStamp, user.IsActive, user.PasswordHash));
        var candidate = await candidates.FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        var canUsePassword = await PasswordEnabledAsync(space, candidate?.Id ?? Guid.Empty, cancellationToken).ConfigureAwait(false);
        var passwords = passwordVerifier ?? realm.SignInPasswordVerifier;
        canUsePassword &= candidate is { Active: true } && PasswordSettings.IsValidCredential(realm, candidate.Hash);
        var verification = await passwords.VerifyAsync(password, candidate?.Hash, canUsePassword, cancellationToken).ConfigureAwait(false);
        if (verification.Status == PasswordHashStatus.Busy)
            return await FailAsync(space, cancellationToken).ConfigureAwait(false);

        if (verification.Status != PasswordHashStatus.Succeeded || candidate is null)
        {
            // The public answer is fixed here. Recording a failure cannot turn it into LockedOut or expose the submitted name.
            await RecordFailureAsync(space, candidate, canUsePassword, cancellationToken).ConfigureAwait(false);
            return Failed;
        }

        // The upgraded hash costs tens of milliseconds of Argon2id: it is made here, before the write transaction and its row lock open. The
        // transaction applies it only if the stored hash and the account are still the ones that were verified.
        Rehash? rehash = null;
        if (verification.NeedsRehash && await RehashWorthwhileAsync(space, candidate.Id, cancellationToken).ConfigureAwait(false))
        {
            var upgraded = await passwords.HashAsync(password, cancellationToken, verification.StoredMemoryKiB, verification.StoredPasses).ConfigureAwait(false);
            if (upgraded is { Status: PasswordHashStatus.Succeeded, Phc: { } replacement })
                rehash = new Rehash(replacement);
        }
        var outcome = await FinishFirstFactorAsync(space, candidate, rehash, cancellationToken).ConfigureAwait(false);
        return await ToResultAsync(space, tenant, outcome, cancellationToken).ConfigureAwait(false);
    }

    internal async Task<SpoSignInResult> ExternalAsync(Guid? tenant, string provider, string subjectId, CancellationToken cancellationToken)
    {
        await using var space = Open(tenant);
        if (!ExternalLoginKey.TryCreate(provider, subjectId, out var key))
            return await FailAsync(space, cancellationToken).ConfigureAwait(false);

        var link = await space.Query<SpoUserLogin>()
            .Where(login => login.IdentityKey == key && login.Kind == LoginKind.External)
            .Select(login => new ExternalCandidate(login.UserId, login.Provider, login.SubjectId))
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (link is null || !string.Equals(link.Provider, provider, StringComparison.Ordinal)
            || !string.Equals(link.Subject, subjectId, StringComparison.Ordinal))
            return await FailAsync(space, cancellationToken).ConfigureAwait(false);

        var account = await space.Query<SpoUser>().Where(user => user.Id == link.UserId)
            .Select(user => new ExternalAccount(user.Id, user.SecurityStamp, user.IsActive)).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (account is null)
            return await FailAsync(space, cancellationToken).ConfigureAwait(false);
        var candidate = new Candidate(account.Id, account.Stamp, account.Active, null);
        var outcome = await FinishFirstFactorAsync(space, candidate, passwordToRehash: null, cancellationToken, externalKey: key).ConfigureAwait(false);
        return await ToResultAsync(space, tenant, outcome, cancellationToken).ConfigureAwait(false);
    }

    internal async Task<SpoSignInResult> CompletePasswordAsync(Guid? tenant, SpoPendingHandle handle, string newPassword,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(handle);
        ArgumentNullException.ThrowIfNull(newPassword);
        await using var space = Open(tenant);
        var pending = await ChallengeStore.FindAsync(space, handle, ChallengePurpose.PasswordChange, Now(), cancellationToken).ConfigureAwait(false);
        if (pending is null)
            return await FailAsync(space, cancellationToken).ConfigureAwait(false);

        // As for a recovery code: no hash for a user the transaction refuses.
        if (!await HashingWorthwhileAsync(space, pending, passwordChange: true, cancellationToken).ConfigureAwait(false))
            return await FailAsync(space, cancellationToken).ConfigureAwait(false);

        var users = new UserService(realm);
        string encoded;
        try
        {
            encoded = await users.HashAsync(space, null, newPassword, true, cancellationToken).ConfigureAwait(false);
        }
        catch (SpoSecurityException error) when (error.Code == SpoSecurityException.PasswordRequirementsNotMet)
        {
            var rejectedUser = await RejectContinuationAsync(space, pending, cancellationToken).ConfigureAwait(false);
            return await FailAsync(space, cancellationToken, rejectedUser).ConfigureAwait(false);
        }
        catch (SpoSecurityException error) when (error.Code is SpoSecurityException.PasswordLoginUnavailable or SpoSecurityException.PasswordServiceBusy)
        {
            return await FailAsync(space, cancellationToken).ConfigureAwait(false);
        }

        // The new password must differ from the stored one: whoever set that one still knows it.
        var stored = await space.Query<SpoUser>().Where(row => row.Id == pending.UserId).Select(row => row.PasswordHash)
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (stored is not null)
        {
            var repeated = await (passwordVerifier ?? realm.SignInPasswordVerifier)
                .VerifyAsync(newPassword, stored, PasswordSettings.IsValidCredential(realm, stored), cancellationToken).ConfigureAwait(false);
            if (repeated.Status == PasswordHashStatus.Busy)
                return await FailAsync(space, cancellationToken).ConfigureAwait(false);
            if (repeated.Status == PasswordHashStatus.Succeeded)
            {
                var rejectedUser = await RejectContinuationAsync(space, pending, cancellationToken).ConfigureAwait(false);
                return await FailAsync(space, cancellationToken, rejectedUser).ConfigureAwait(false);
            }
        }

        var outcome = await CommittedAsync(space, async _ =>
        {
            var user = await LockUserAsync(space, pending.UserId, cancellationToken).ConfigureAwait(false);
            if (!Usable(user, pending.Stamp))
                return new Outcome(SpoSignInStatus.Failed);
            var state = await StateOfAsync(space, pending.UserId, cancellationToken).ConfigureAwait(false);
            var now = Now();
            // The password was verified before this continuation was issued (or another factor proved the user): a temporary lock does not stop it.
            if (user!.IsLocked == true || user.MustChangePassword != true
                || !await PasswordEnabledAsync(space, pending.UserId, cancellationToken).ConfigureAwait(false))
                return new Outcome(SpoSignInStatus.Failed);

            var current = await ChallengeStore.RefreshAsync(space, pending, now, cancellationToken).ConfigureAwait(false);
            if (current is null)
                return new Outcome(SpoSignInStatus.Failed);
            var activePolicy = await users.ReadPolicyAsync(space, true, cancellationToken).ConfigureAwait(false);
            var factors = await PasswordChangeFactorsAsync(space, user, current, cancellationToken).ConfigureAwait(false);
            // An enrolled factor now needs verification. Enrollment alone still follows password replacement.
            if (factors.SecondFactorRequired)
                return new Outcome(SpoSignInStatus.Failed);

            // The checks can take a while. Judge expiry at the time the challenge is changed.
            var mutation = Now();
            if (!activePolicy.CheckPolicy(newPassword))
            {
                await ChallengeStore.RejectAsync(space, current, mutation, cancellationToken).ConfigureAwait(false);
                return new Outcome(SpoSignInStatus.Failed);
            }
            if (!await ChallengeStore.UseAsync(space, current, mutation, cancellationToken).ConfigureAwait(false))
                return new Outcome(SpoSignInStatus.Failed);
            PrimaryFactors.Prepare(user, encoded, false);
            SecurityVersions.TouchUser(space, user);
            return await ContinueAsync(space, user, state, factors, current.VerifiedExternal == true, current.SecondFactorSatisfied == true,
                mutation, cancellationToken).ConfigureAwait(false);
        }, cancellationToken: cancellationToken).ConfigureAwait(false);

        return await ToResultAsync(space, tenant, outcome, cancellationToken).ConfigureAwait(false);
    }

    private async Task RecordFailureAsync(ISpoObjectSpace space, Candidate? candidate, bool count, CancellationToken cancellationToken)
    {
        if (candidate is null)
        {
            await AuditAsync(space, SpoAuditKind.SignInFailed, null, committed: false, cancellationToken).ConfigureAwait(false);
            return;
        }

        var result = await CommittedAsync(space, async _ =>
        {
            var user = await LockUserAsync(space, candidate.Id, cancellationToken).ConfigureAwait(false);
            if (!count || !Usable(user, candidate.Stamp))
                return (User: user, EnteredLockout: false, AccountLocked: false);

            var state = await StateOfAsync(space, candidate.Id, cancellationToken).ConfigureAwait(false);
            var now = Now();
            if (IsLocked(user!, state, now))
                return (User: user, EnteredLockout: false, AccountLocked: true);
            var locked = CountFailure(space, user!, state, now);
            await CommitRequiredAsync(space, cancellationToken).ConfigureAwait(false);
            return (User: user, EnteredLockout: locked, AccountLocked: false);
        }, cancellationToken: cancellationToken).ConfigureAwait(false);

        // The lockout is committed: its event cannot fail the call, and the answer stays the fixed failure.
        if (result.EnteredLockout)
            await AuditAsync(space, SpoAuditKind.LockedOut, result.User, committed: true, cancellationToken).ConfigureAwait(false);
        await AuditAsync(space, SpoAuditKind.SignInFailed, result.User, committed: result.EnteredLockout, cancellationToken,
            result.AccountLocked ? LockedReason : null).ConfigureAwait(false);
    }

    // Called with the user's row locked in the transaction recording the corresponding refusal.
    private static bool CountFailure(ISpoObjectSpace space, SpoUser user, SpoUserState? state, DateTime now)
    {
        state ??= MakeState(space, user);
        // An expired lock starts a fresh count. During a lock neither the count nor its end moves.
        var failed = state.LockedUntilUtc is not null ? 1 : Math.Clamp(state.FailedAttempts, 0, MaximumFailedAttempts - 1) + 1;
        var locked = failed >= MaximumFailedAttempts;
        state.FailedAttempts = failed;
        state.LockedUntilUtc = locked ? now.Add(LockoutDuration) : null;
        return locked;
    }

    // A best-effort read before the hashing of a continuation: whether the transaction, which decides again under the row lock, can still accept it.
    private async Task<bool> HashingWorthwhileAsync(ISpoObjectSpace space, ChallengeStore.Pending pending, bool passwordChange, CancellationToken cancellationToken)
    {
        var user = await space.Query<SpoUser>().Where(row => row.Id == pending.UserId)
            .Select(row => new ContinuationUserRow(row.SecurityStamp, row.IsActive, row.IsLocked, row.MustChangePassword))
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (user is not { IsActive: true } || user.IsLocked == true || !SecurityService.StampMatches(user.SecurityStamp, pending.Stamp))
            return false;
        // A temporary lock does not stop a forced password change.
        if (passwordChange)
            return user.MustChangePassword == true;
        var lockedUntil = await space.Query<SpoUserState>().Where(state => state.UserId == pending.UserId).Select(state => state.LockedUntilUtc)
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return lockedUntil is not { } end || end <= Now();
    }

    // A best-effort read before the transaction: a locked account or a forced change never gets the upgraded hash, so the hash is not paid for.
    // The transaction decides again under the row lock.
    private async Task<bool> RehashWorthwhileAsync(ISpoObjectSpace space, Guid userId, CancellationToken cancellationToken)
    {
        var flags = await space.Query<SpoUser>().Where(row => row.Id == userId).Select(row => new UserFlagRow(row.MustChangePassword, row.IsLocked))
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (flags is null || flags.MustChangePassword == true || flags.IsLocked == true)
            return false;
        // A projection, not the entity: a tracked state read here would keep its old row version through the hashing, and a failed attempt
        // committed meanwhile would make the success write conflict. The transaction reads the row fresh under the lock.
        var lockedUntil = await space.Query<SpoUserState>().Where(state => state.UserId == userId).Select(state => state.LockedUntilUtc)
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return lockedUntil is not { } end || end <= Now();
    }

    private async Task<Outcome> FinishFirstFactorAsync(ISpoObjectSpace space, Candidate candidate, Rehash? passwordToRehash, CancellationToken cancellationToken,
        string? externalKey = null)
    {
        return await CommittedAsync(space, async _ =>
        {
            var user = await LockUserAsync(space, candidate.Id, cancellationToken).ConfigureAwait(false);
            if (!Usable(user, candidate.Stamp))
                return new Outcome(SpoSignInStatus.Failed, user);
            if (externalKey is not null)
            {
                var linked = await space.Query<SpoUserLogin>()
                    .Where(login => login.IdentityKey == externalKey && login.UserId == candidate.Id && login.Kind == LoginKind.External)
                    .AnyAsync(cancellationToken).ConfigureAwait(false);
                if (!linked)
                    return new Outcome(SpoSignInStatus.Failed);
            }

            var state = await StateOfAsync(space, candidate.Id, cancellationToken).ConfigureAwait(false);
            var now = Now();
            var verifiedExternal = externalKey is not null;
            var temporarilyLocked = IsTemporarilyLocked(state, now);
            // A locked account answers a right password like a wrong one, so the lock confirms no guess. Another factor proves the user by
            // itself: it is told of an administrator's lock, and a temporary lock of the password does not stop it.
            if (!verifiedExternal && (user!.IsLocked == true || temporarilyLocked))
                return new Outcome(SpoSignInStatus.Failed, user, AccountLocked: true);
            if (user!.IsLocked == true)
                return new Outcome(SpoSignInStatus.LockedOut, user);

            var factors = await secondFactors.DecideAsync(space, user, verifiedExternal, false, cancellationToken).ConfigureAwait(false);
            // A temporary lock still holds back every step that checks a code.
            if (temporarilyLocked && (factors.SecondFactorRequired || factors.EnrollmentRequired))
                return new Outcome(SpoSignInStatus.LockedOut, user);
            // The password is verified and the account usable: an eligible rehash (made before this transaction opened) goes in with whatever stage
            // follows, including the issue of a second-factor challenge. A forced change replaces the hash anyway.
            if (user!.MustChangePassword != true
                && passwordToRehash is not null && string.Equals(user.PasswordHash, candidate.Hash, StringComparison.Ordinal))
                PrimaryFactors.PrepareRehash(user, passwordToRehash.Replacement);
            return await ContinueAsync(space, user, state, factors, verifiedExternal, false, now, cancellationToken).ConfigureAwait(false);
        }, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    private static async Task<Outcome> ContinueAsync(ISpoObjectSpace space, SpoUser user, SpoUserState? state, SecondFactorService.Requirement factors,
        bool verifiedExternal, bool verifiedAuthenticator, DateTime now, CancellationToken cancellationToken)
    {
        var next = NextStage(factors.SecondFactorRequired, user.MustChangePassword == true, factors.EnrollmentRequired);
        if (next == SpoSignInStatus.Succeeded)
        {
            MarkSuccess(space, user, state, now);
            await CommitRequiredAsync(space, cancellationToken).ConfigureAwait(false);
            return new Outcome(next, user);
        }

        var purpose = next switch
        {
            SpoSignInStatus.SecondFactorRequired => ChallengePurpose.SecondFactor,
            SpoSignInStatus.EnrollmentRequired => ChallengePurpose.Enrollment,
            _ => ChallengePurpose.PasswordChange,
        };
        var pending = await ChallengeStore.IssueAsync(space, user, purpose, now, cancellationToken, verifiedAuthenticator, verifiedExternal).ConfigureAwait(false);
        await CommitRequiredAsync(space, cancellationToken).ConfigureAwait(false);
        return new Outcome(next, user, pending);
    }

    private async Task<SpoSignInResult> ToResultAsync(ISpoObjectSpace space, Guid? tenant, Outcome outcome, CancellationToken cancellationToken)
    {
        switch (outcome.Status)
        {
            case SpoSignInStatus.Failed:
                await AuditAsync(space, SpoAuditKind.SignInFailed, outcome.User, committed: false, cancellationToken,
                    outcome.AccountLocked ? LockedReason : null).ConfigureAwait(false);
                return outcome.Reason == SpoSignInFailureReason.None ? Failed : new(outcome.Status, failureReason: outcome.Reason);
            case SpoSignInStatus.LockedOut:
                await AuditAsync(space, SpoAuditKind.SignInFailed, outcome.User, committed: true, cancellationToken).ConfigureAwait(false);
                return Locked;
            case SpoSignInStatus.Succeeded:
                var user = outcome.User!;
                SpoSecurityContext context;
                // The unit is committed, so its handles are consumed and the caller's cancellation can no longer turn the success into an exception that
                // a retry cannot repair. The account and stamp recheck of CreateContextAsync still runs.
                cancellationToken = CancellationToken.None;
                try
                {
                    context = await service.CreateContextAsync(tenant, user.Id, user.SecurityStamp, cancellationToken: cancellationToken).ConfigureAwait(false);
                }
                catch (SpoSecurityException error) when (error.Code == SpoSecurityException.ContextRefused)
                {
                    return await FailAsync(space, cancellationToken, user).ConfigureAwait(false);
                }
                // The sign-in state is committed and the context issued: neither the stamp nor its event can turn the result into an exception.
                await StampSignInAsync(space, user.Id, cancellationToken).ConfigureAwait(false);
                await AuditAsync(space, SpoAuditKind.SignIn, user, committed: true, cancellationToken).ConfigureAwait(false);
                return new(SpoSignInStatus.Succeeded, context);
            default:
                return new(outcome.Status, pending: outcome.Pending);
        }
    }

    private static async Task<SpoSignInResult> FailAsync(ISpoObjectSpace space, CancellationToken cancellationToken, SpoUser? user = null)
    {
        await AuditAsync(space, SpoAuditKind.SignInFailed, user, committed: false, cancellationToken).ConfigureAwait(false);
        return Failed;
    }

    // Authentication events of the answer, not of a change: a failed write is best effort and never replaces the answer. Once something
    // committed (committed: true) not even the caller's cancellation does, because the result is the only account of it.
    private static async Task AuditAsync(ISpoObjectSpace space, SpoAuditKind kind, SpoUser? about, bool committed, CancellationToken cancellationToken,
        string? reason = null)
    {
        try
        {
            if (reason is null)
                await space.Audit.WriteSecurityEventAsync(kind, about, cancellationToken).ConfigureAwait(false);
            else
                await ((SpoObjectSpace)space).AuditWriteSecurityEventAsync(kind, about, cancellationToken, reason).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!committed)
        {
            throw;
        }
#pragma warning disable CA1031 // best effort by design, see above
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }

    // The sign-in time is taken when the context was issued: a refused context leaves it where it was.
    private async Task StampSignInAsync(ISpoObjectSpace space, Guid userId, CancellationToken cancellationToken)
    {
        var now = Now();
        try
        {
            // Monotonic: a concurrent sign-in that already stored a newer time keeps it, and a zero-row update is fine.
            await space.Query<SpoUserState>().Where(state => state.UserId == userId && (state.LastSignInUtc == null || state.LastSignInUtc < now))
                .ExecuteUpdateAsync(set => set.Set(state => state.LastSignInUtc, (DateTime?)now), cancellationToken).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // the committed sign-in stands; only its informational timestamp is lost
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }

    // A host Committing handler may exclude rows of this unit; a unit whose required rows were not written must not stand. Inside the
    // unit's transaction a commit only writes, so the rows are read back from it rather than asked of the ObjectSpace's flags.
    private static async Task CommitRequiredAsync(ISpoObjectSpace space, CancellationToken cancellationToken)
    {
        var states = new List<SpoUserState>();
        var challenges = new List<SpoSecurityChallenge>();
        var factors = new List<SpoLoginState>();
        var codes = new List<SpoRecoveryCode>();
        var users = new List<SpoUser>();
        var passkeys = new List<SpoPasskey>();
        foreach (var item in space.ModifiedObjects)
        {
            if (space.IsObjectToDelete(item))
                continue;
            switch (item)
            {
                case SpoUserState state:
                    states.Add(state);
                    break;
                case SpoSecurityChallenge challenge when space.IsNewObject(challenge):
                    challenges.Add(challenge);
                    break;
                case SpoLoginState factor:
                    factors.Add(factor);
                    break;
                case SpoRecoveryCode code:
                    codes.Add(code);
                    break;
                case SpoPasskey passkey:
                    passkeys.Add(passkey);
                    break;
                case SpoUser user:
                    users.Add(user);
                    break;
            }
        }
        await space.CommitChangesAsync(cancellationToken).ConfigureAwait(false);
        foreach (var state in states)
        {
            var id = state.Id;
            var stored = await space.Query<SpoUserState>().Where(row => row.Id == id)
                .Select(row => new AttemptStateRow(row.FailedAttempts, row.LockedUntilUtc)).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            if (stored is null || stored.FailedAttempts != state.FailedAttempts || stored.LockedUntilUtc != state.LockedUntilUtc)
                throw SpoSecurityException.RowsExcluded();
        }
        foreach (var challenge in challenges)
        {
            var id = challenge.Id;
            if (!await space.Query<SpoSecurityChallenge>().Where(row => row.Id == id).AnyAsync(cancellationToken).ConfigureAwait(false))
                throw SpoSecurityException.RowsExcluded();
        }
        foreach (var factor in factors)
        {
            var id = factor.Id;
            var stored = await space.Query<SpoLoginState>().Where(row => row.Id == id)
                .Select(row => new FactorStateRow(row.KeyId, row.EncryptedSecret, row.EnrollmentExpiresUtc, row.ConfirmedUtc, row.LastAcceptedStep, row.EnrollmentStamp))
                .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            if (stored is null || stored.KeyId != factor.KeyId || !stored.EncryptedSecret.AsSpan().SequenceEqual(factor.EncryptedSecret)
                || stored.EnrollmentExpiresUtc != factor.EnrollmentExpiresUtc || stored.ConfirmedUtc != factor.ConfirmedUtc
                || stored.LastAcceptedStep != factor.LastAcceptedStep || stored.EnrollmentStamp != factor.EnrollmentStamp)
                throw SpoSecurityException.RowsExcluded();
        }
        foreach (var code in codes)
        {
            var id = code.Id;
            var stored = await space.Query<SpoRecoveryCode>().Where(row => row.Id == id)
                .Select(row => new RecoveryCodeStateRow(row.KeyId, row.Digest, row.UsedUtc)).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            if (stored is null || stored.KeyId != code.KeyId || !stored.Digest.AsSpan().SequenceEqual(code.Digest) || stored.UsedUtc != code.UsedUtc)
                throw SpoSecurityException.RowsExcluded();
        }
        foreach (var passkey in passkeys)
        {
            var id = passkey.Id;
            var stored = await space.Query<SpoPasskey>().Where(row => row.Id == id)
                .Select(row => new PasskeyStateRow(row.CredentialDigest, row.PublicKey, row.SignatureCounter)).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            if (stored is null || stored.CredentialDigest != passkey.CredentialDigest || !stored.PublicKey.AsSpan().SequenceEqual(passkey.PublicKey)
                || stored.SignatureCounter != passkey.SignatureCounter)
                throw SpoSecurityException.RowsExcluded();
        }
        foreach (var user in users)
        {
            var id = user.Id;
            var stored = await space.Query<SpoUser>().Where(row => row.Id == id).Select(row => new UserStampRow(row.SecurityStamp))
                .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            if (stored is null || stored.SecurityStamp != user.SecurityStamp)
                throw SpoSecurityException.RowsExcluded();
        }
    }

    // A SpoAfterCommitException means the transaction itself committed and only an after-commit hook threw. The block's value is then the
    // committed answer: it is returned, never turned into an error that a caller would retry or take for a rollback. Any other exception,
    // and one thrown before the block finished, keeps its meaning. The failure is traced (SecurityChangeSinkFailed), never lost.
    private async Task<T> CommittedAsync<T>(ISpoObjectSpace space, Func<ISpoTransactionScope, Task<T>> block,
        SpoTransactionOptions? options = null, CancellationToken cancellationToken = default)
    {
        T value = default!; // read only after finished is set
        var finished = false;
        try
        {
            return await space.ExecuteInTransactionAsync(async scope =>
            {
                finished = false;
                var result = await block(scope).ConfigureAwait(false);
                value = result;
                finished = true;
                return result;
            }, options, cancellationToken).ConfigureAwait(false);
        }
        catch (SpoAfterCommitException failure) when (finished)
        {
            service.TraceAfterCommitFailed(failure); // the host learns of a failing sink; the caller still gets the committed result
            return value;
        }
    }

    private Task<SpoUser?> RejectContinuationAsync(ISpoObjectSpace space, ChallengeStore.Pending pending, CancellationToken cancellationToken) =>
        CommittedAsync(space, async _ =>
        {
            var user = await LockUserAsync(space, pending.UserId, cancellationToken).ConfigureAwait(false);
            if (!Usable(user, pending.Stamp))
                return null;
            var current = await ChallengeStore.RefreshAsync(space, pending, Now(), cancellationToken).ConfigureAwait(false);
            if (current is null)
                return null;
            var factors = await PasswordChangeFactorsAsync(space, user!, current, cancellationToken).ConfigureAwait(false);
            if (factors.SecondFactorRequired)
                return null;
            await ChallengeStore.RejectAsync(space, current, Now(), cancellationToken).ConfigureAwait(false);
            return user;
        }, cancellationToken: cancellationToken);

    private Task<SecondFactorService.Requirement> PasswordChangeFactorsAsync(ISpoObjectSpace space, SpoUser user, ChallengeStore.Pending pending,
        CancellationToken cancellationToken) =>
        secondFactors.DecideAsync(space, user, pending.VerifiedExternal == true, pending.SecondFactorSatisfied == true, cancellationToken);

    internal static SpoSignInStatus NextStage(bool secondFactorRequired, bool needsPasswordChange, bool enrollmentRequired)
    {
        if (secondFactorRequired)
            return SpoSignInStatus.SecondFactorRequired;
        if (needsPasswordChange)
            return SpoSignInStatus.PasswordChangeRequired;
        return enrollmentRequired ? SpoSignInStatus.EnrollmentRequired : SpoSignInStatus.Succeeded;
    }

    internal static Task<SpoUserState?> StateOfAsync(ISpoObjectSpace space, Guid userId, CancellationToken cancellationToken) =>
        space.Query<SpoUserState>().Where(state => state.UserId == userId).FirstOrDefaultAsync(cancellationToken);

    internal static bool IsTemporarilyLocked(SpoUserState? state, DateTime now) => state?.LockedUntilUtc is { } end && end > now;

    private static bool IsLocked(SpoUser user, SpoUserState? state, DateTime now) => user.IsLocked == true || IsTemporarilyLocked(state, now);

    private static bool Usable(SpoUser? user, Guid stamp) =>
        user is { IsActive: true } && SecurityService.StampMatches(user.SecurityStamp, stamp);

    private static Task<SpoUser?> LockUserAsync(ISpoObjectSpace space, Guid userId, CancellationToken cancellationToken) =>
        space.GetForUpdateAsync<SpoUser>(userId, SpoLockMode.Exclusive, cancellationToken: cancellationToken);

    private async Task<bool> PasswordEnabledAsync(ISpoObjectSpace space, Guid userId, CancellationToken cancellationToken) =>
        realm.PasswordLoginMode switch
        {
            SpoPasswordLogin.Enabled => true,
            SpoPasswordLogin.DisabledWhenExternalLinked => !await space.Query<SpoUserLogin>()
                .Where(login => login.UserId == userId && login.Kind == LoginKind.External).AnyAsync(cancellationToken).ConfigureAwait(false),
            _ => false,
        };

    private static SpoUserState MakeState(ISpoObjectSpace space, SpoUser user)
    {
        var state = space.CreateObject<SpoUserState>();
        state.User = user;
        return state;
    }

    private static void MarkSuccess(ISpoObjectSpace space, SpoUser user, SpoUserState? state, DateTime now)
    {
        // A success by another factor during a temporary lock leaves the lock and its count: it must not give a guesser new attempts.
        if (IsTemporarilyLocked(state, now))
            return;
        state ??= MakeState(space, user);
        state.FailedAttempts = 0;
        state.LockedUntilUtc = null;
    }

    private ISpoObjectSpace Open(Guid? tenant) =>
        factory.CreateSystemObjectSpace("built-in sign-in", tenant is { } id ? SpoTenantScope.ForTenant(id) : default);

    // Whole microseconds, as SpoModel.UtcNow: the sign-in rows are stored and compared with it, and a finer time is refused by a database
    // that keeps microseconds.
    private DateTime Now()
    {
        var ticks = clock.GetUtcNow().UtcTicks;
        return new DateTime(ticks - ticks % TimeSpan.TicksPerMicrosecond, DateTimeKind.Utc);
    }

    private static string? Normalize(string value)
    {
        if (value.Length is < 1 or > 250 || string.IsNullOrWhiteSpace(value))
            return null;
        try
        {
            var normalized = SpoUser.Normalize(value);
            return normalized.Length <= 250 ? normalized : null;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}
