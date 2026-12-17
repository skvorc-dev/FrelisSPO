using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Security.Passwords;

namespace Frelis.SPO.Security;

internal sealed class SignInService(SecurityService service, SecurityRealm realm, ISpoObjectSpaceFactory factory, TimeProvider clock, PasswordHasher? passwordVerifier = null)
{
    internal const int MaximumFailedAttempts = 5;
    private static readonly TimeSpan LockoutDuration = TimeSpan.FromMinutes(15);
    private static readonly SpoSignInResult Failed = new(SpoSignInStatus.Failed);
    private static readonly SpoSignInResult Locked = new(SpoSignInStatus.LockedOut);

    private sealed record Candidate(Guid Id, Guid Stamp, bool Active, string? Hash);
    private sealed record ExternalCandidate(Guid UserId, string Provider, string Subject);
    private sealed record ExternalAccount(Guid Id, Guid Stamp, bool Active);
    private sealed record Outcome(SpoSignInStatus Status, SpoUser? User = null, SpoPendingHandle? Pending = null);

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

        var outcome = await FinishFirstFactorAsync(space, candidate, verification.NeedsRehash ? password : null, cancellationToken).ConfigureAwait(false);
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

        var outcome = await space.ExecuteInTransactionAsync(async _ =>
        {
            var user = await LockUserAsync(space, pending.UserId, cancellationToken).ConfigureAwait(false);
            if (!Usable(user, pending.Stamp))
                return new Outcome(SpoSignInStatus.Failed);
            var state = await StateOfAsync(space, pending.UserId, cancellationToken).ConfigureAwait(false);
            var now = Now();
            if (IsLocked(user!, state, now) || user!.MustChangePassword != true
                || !await PasswordEnabledAsync(space, pending.UserId, cancellationToken).ConfigureAwait(false))
                return new Outcome(SpoSignInStatus.Failed);

            var current = await ChallengeStore.RefreshAsync(space, pending, now, cancellationToken).ConfigureAwait(false);
            if (current is null)
                return new Outcome(SpoSignInStatus.Failed);
            var activePolicy = await users.ReadPolicyAsync(space, true, cancellationToken).ConfigureAwait(false);
            if (!activePolicy.CheckPolicy(newPassword))
            {
                await ChallengeStore.RejectAsync(space, current, now, cancellationToken).ConfigureAwait(false);
                return new Outcome(SpoSignInStatus.Failed);
            }
            if (!await ChallengeStore.UseAsync(space, current, now, cancellationToken).ConfigureAwait(false))
                return new Outcome(SpoSignInStatus.Failed);
            PrimaryFactors.Prepare(user, encoded, false);
            MarkSuccess(space, user, state, now);
            await space.CommitChangesAsync(cancellationToken).ConfigureAwait(false);
            return new Outcome(SpoSignInStatus.Succeeded, user);
        }, cancellationToken: cancellationToken).ConfigureAwait(false);

        return await ToResultAsync(space, tenant, outcome, cancellationToken).ConfigureAwait(false);
    }

    private async Task RecordFailureAsync(ISpoObjectSpace space, Candidate? candidate, bool count, CancellationToken cancellationToken)
    {
        if (candidate is null)
        {
            await space.Audit.WriteSecurityEventAsync(SpoAuditKind.SignInFailed, cancellationToken: cancellationToken).ConfigureAwait(false);
            return;
        }

        var result = await space.ExecuteInTransactionAsync(async _ =>
        {
            var user = await LockUserAsync(space, candidate.Id, cancellationToken).ConfigureAwait(false);
            if (!count || !Usable(user, candidate.Stamp))
                return (User: user, EnteredLockout: false);

            var state = await StateOfAsync(space, candidate.Id, cancellationToken).ConfigureAwait(false);
            var now = Now();
            if (IsLocked(user!, state, now))
                return (User: user, EnteredLockout: false);
            state ??= MakeState(space, user!);
            // An expired lock starts a fresh count. During a lock neither the count nor its end moves.
            var failed = state.LockedUntilUtc is not null ? 1 : Math.Clamp(state.FailedAttempts, 0, MaximumFailedAttempts - 1) + 1;
            var locked = failed >= MaximumFailedAttempts;
            state.FailedAttempts = failed;
            state.LockedUntilUtc = locked ? now.Add(LockoutDuration) : null;
            await space.CommitChangesAsync(cancellationToken).ConfigureAwait(false);
            return (User: user, EnteredLockout: locked);
        }, cancellationToken: cancellationToken).ConfigureAwait(false);

        if (result.EnteredLockout)
            await space.Audit.WriteSecurityEventAsync(SpoAuditKind.LockedOut, result.User, cancellationToken).ConfigureAwait(false);
        await space.Audit.WriteSecurityEventAsync(SpoAuditKind.SignInFailed, result.User, cancellationToken).ConfigureAwait(false);
    }

    private async Task<Outcome> FinishFirstFactorAsync(ISpoObjectSpace space, Candidate candidate, string? passwordToRehash, CancellationToken cancellationToken,
        string? externalKey = null)
    {
        return await space.ExecuteInTransactionAsync(async _ =>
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
            if (IsLocked(user!, state, now))
                return new Outcome(SpoSignInStatus.LockedOut, user);

            var next = NextStage(secondFactorRequired: false, needsPasswordChange: user!.MustChangePassword == true, enrollmentRequired: false);
            if (next != SpoSignInStatus.Succeeded)
            {
                var purpose = next switch
                {
                    SpoSignInStatus.SecondFactorRequired => ChallengePurpose.SecondFactor,
                    SpoSignInStatus.EnrollmentRequired => ChallengePurpose.Enrollment,
                    _ => ChallengePurpose.PasswordChange,
                };
                var pending = await ChallengeStore.IssueAsync(space, user, purpose, now, cancellationToken).ConfigureAwait(false);
                await space.CommitChangesAsync(cancellationToken).ConfigureAwait(false);
                return new Outcome(next, user, pending);
            }

            // The account checks and the credential recheck are under the user lock. Another successful rehash may already have upgraded this hash.
            if (passwordToRehash is not null && string.Equals(user.PasswordHash, candidate.Hash, StringComparison.Ordinal))
            {
                var upgraded = await (passwordVerifier ?? realm.SignInPasswordVerifier).HashAsync(passwordToRehash, cancellationToken).ConfigureAwait(false);
                if (upgraded is { Status: PasswordHashStatus.Succeeded, Phc: { } replacement })
                    PrimaryFactors.PrepareRehash(user, replacement);
            }
            MarkSuccess(space, user, state, now);
            await space.CommitChangesAsync(cancellationToken).ConfigureAwait(false);
            return new Outcome(SpoSignInStatus.Succeeded, user);
        }, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    private async Task<SpoSignInResult> ToResultAsync(ISpoObjectSpace space, Guid? tenant, Outcome outcome, CancellationToken cancellationToken)
    {
        switch (outcome.Status)
        {
            case SpoSignInStatus.Failed:
                return await FailAsync(space, cancellationToken, outcome.User).ConfigureAwait(false);
            case SpoSignInStatus.LockedOut:
                await space.Audit.WriteSecurityEventAsync(SpoAuditKind.SignInFailed, outcome.User, cancellationToken).ConfigureAwait(false);
                return Locked;
            case SpoSignInStatus.Succeeded:
                var user = outcome.User!;
                SpoSecurityContext context;
                try
                {
                    context = await service.CreateContextAsync(tenant, user.Id, user.SecurityStamp, cancellationToken: cancellationToken).ConfigureAwait(false);
                }
                catch (SpoSecurityException error) when (error.Code == SpoSecurityException.ContextRefused)
                {
                    return await FailAsync(space, cancellationToken, user).ConfigureAwait(false);
                }
                await space.Audit.WriteSecurityEventAsync(SpoAuditKind.SignIn, user, cancellationToken).ConfigureAwait(false);
                return new(SpoSignInStatus.Succeeded, context);
            default:
                return new(outcome.Status, pending: outcome.Pending);
        }
    }

    private static async Task<SpoSignInResult> FailAsync(ISpoObjectSpace space, CancellationToken cancellationToken, SpoUser? user = null)
    {
        await space.Audit.WriteSecurityEventAsync(SpoAuditKind.SignInFailed, user, cancellationToken).ConfigureAwait(false);
        return Failed;
    }

    private Task<SpoUser?> RejectContinuationAsync(ISpoObjectSpace space, ChallengeStore.Pending pending, CancellationToken cancellationToken) =>
        space.ExecuteInTransactionAsync(async _ =>
        {
            var user = await LockUserAsync(space, pending.UserId, cancellationToken).ConfigureAwait(false);
            if (!Usable(user, pending.Stamp))
                return null;
            var now = Now();
            var current = await ChallengeStore.RefreshAsync(space, pending, now, cancellationToken).ConfigureAwait(false);
            if (current is null)
                return null;
            await ChallengeStore.RejectAsync(space, current, now, cancellationToken).ConfigureAwait(false);
            return user;
        }, cancellationToken: cancellationToken);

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
        state ??= MakeState(space, user);
        state.FailedAttempts = 0;
        state.LockedUntilUtc = null;
        state.LastSignInUtc = now;
    }

    private ISpoObjectSpace Open(Guid? tenant) =>
        factory.CreateSystemObjectSpace("built-in sign-in", tenant is { } id ? SpoTenantScope.ForTenant(id) : default);

    private DateTime Now() => clock.GetUtcNow().UtcDateTime;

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
