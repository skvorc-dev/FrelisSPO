using System.Security.Cryptography;
using System.Text;
using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Security.Resources;

namespace Frelis.SPO.Security;

internal sealed partial class SignInService
{
    private PasskeyService PasskeyVerifier() => new(realm.Passkeys ?? throw SpoSecurityException.PasskeyConfiguration());

    internal async Task<SpoPasskeyRequest> BeginPasskeyRegistrationAsync(SpoSecurityContext context, CancellationToken ct)
    {
        var verifier = PasskeyVerifier();
        var (userId, stamp) = ContextUser(context);
        await using var space = Open(context.TenantId);
        return await CommittedAsync(space, async _ =>
        {
            var user = await RequireUnlockedAsync(space, userId, stamp, ct, checksNoCode: true).ConfigureAwait(false);
            return await IssuePasskeyRegistrationAsync(space, verifier, user, null, ct).ConfigureAwait(false);
        }, cancellationToken: ct).ConfigureAwait(false);
    }

    internal async Task<SpoPasskeyRequest> BeginRequiredPasskeyRegistrationAsync(Guid? tenant, SpoPendingHandle handle, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(handle);
        var verifier = PasskeyVerifier();
        await using var space = Open(tenant);
        var found = await ChallengeStore.FindAsync(space, handle, ChallengePurpose.Enrollment, Now(), ct).ConfigureAwait(false)
            ?? throw SpoSecurityException.ContextDenied();
        return await CommittedAsync(space, async _ =>
        {
            var user = await RequireUnlockedAsync(space, found.UserId, found.Stamp, ct).ConfigureAwait(false);
            var active = await ChallengeStore.RefreshAsync(space, found, Now(), ct).ConfigureAwait(false)
                ?? throw SpoSecurityException.ContextDenied();
            return await IssuePasskeyRegistrationAsync(space, verifier, user, active, ct).ConfigureAwait(false);
        }, cancellationToken: ct).ConfigureAwait(false);
    }

    private async Task<SpoPasskeyRequest> IssuePasskeyRegistrationAsync(ISpoObjectSpace space, PasskeyService verifier, SpoUser user,
        ChallengeStore.Pending? parent, CancellationToken ct)
    {
        var existing = await PasskeyService.DescriptorsAsync(space, user.Id, ct).ConfigureAwait(false);
        if (existing.Length >= PasskeyService.MaximumCredentials)
            throw SpoSecurityException.ContextDenied();
        var json = verifier.CreateRegistrationOptions(user, existing);
        var handle = await ChallengeStore.IssueAsync(space, user, ChallengePurpose.PasskeyRegistration, Now(), ct,
            optionsJson: json, parentId: parent?.Id, deadline: parent?.ExpiresUtc).ConfigureAwait(false);
        await CommitRequiredAsync(space, ct).ConfigureAwait(false);
        return new(handle, json);
    }

    internal async Task<SpoPasskeyRegistrationResult> CompletePasskeyRegistrationAsync(Guid? tenant, SpoPendingHandle handle, string response, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(handle);
        ArgumentNullException.ThrowIfNull(response);
        var verifier = PasskeyVerifier();
        await using var space = Open(tenant);
        var found = await ChallengeStore.FindAsync(space, handle, ChallengePurpose.PasskeyRegistration, Now(), ct).ConfigureAwait(false);
        if (found is null)
            return await NotRegisteredAsync(space, ct).ConfigureAwait(false);

        SpoUser? registered;
        try
        {
            registered = await CommittedAsync(space, async _ =>
            {
                var user = await LockUserAsync(space, found.UserId, ct).ConfigureAwait(false);
                var now = Now();
                if (!Usable(user, found.Stamp))
                    return null;
                var state = await StateOfAsync(space, found.UserId, ct).ConfigureAwait(false);
                var current = await ChallengeStore.RefreshAsync(space, found, now, ct).ConfigureAwait(false);
                if (current?.OptionsJson is not { } json)
                    return null;
                // A temporary password lock stops a registration that is a step of a sign-in, not one of a signed-in session.
                if (user!.IsLocked == true || (current.ParentId is not null && IsTemporarilyLocked(state, now)))
                    return null;
                var parent = current.ParentId is null ? null
                    : await ChallengeStore.FindParentAsync(space, current, ChallengePurpose.Enrollment, now, ct).ConfigureAwait(false);
                if (current.ParentId is not null && parent is null)
                    return null;

                var credential = await verifier.RegisterAsync(space, json, response, ct).ConfigureAwait(false);
                // Verification is asynchronous: the deadline of the enrollment is judged at the time of consumption, not before.
                now = Now();
                if (credential is null)
                {
                    if (await ChallengeStore.RejectAsync(space, current, now, ct).ConfigureAwait(false) && parent is not null)
                        await ChallengeStore.RejectAsync(space, parent, now, ct).ConfigureAwait(false);
                    return null;
                }
                if (!await ChallengeStore.UseAsync(space, current, now, ct).ConfigureAwait(false))
                    return null;
                if (parent is not null && !await ChallengeStore.UseAsync(space, parent, now, ct).ConfigureAwait(false))
                    throw new ContinuationChangedException();

                var passkey = space.CreateObject<SpoPasskey>();
                passkey.User = user!;
                passkey.CredentialId = credential.Id;
                passkey.CredentialDigest = PasskeyService.Digest(credential.Id);
                passkey.PublicKey = credential.PublicKey;
                passkey.AuthenticatorModelId = credential.AaGuid;
                passkey.SignatureCounter = credential.SignCount;
                if (realm.RemovePasswordOnPasskey && user!.PasswordHash is not null)
                    PrimaryFactors.Prepare(user, null, null);
                SecurityVersions.TouchUser(space, user);
                // The registration completes a sign-in: like every other success it clears the failed attempts, in the same unit.
                MarkSuccess(space, user!, state, now);
                // The credential, the stamp, the password removal and the consumed handles stand together or not at all. The typed
                // PasskeyRegistered event is staged by the credential's saving hook and is part of this transaction.
                await CommitRequiredAsync(space, ct).ConfigureAwait(false);
                return user;
            }, cancellationToken: ct).ConfigureAwait(false);
        }
        catch (ContinuationChangedException)
        {
            return await NotRegisteredAsync(space, ct).ConfigureAwait(false);
        }
        catch (SpoUniqueViolationException error) when (error.Table == "spo_passkey" || error.Entity == SpoPasskey.SpoMetadata.ClrName)
        {
            // The failed insertion rolled back the first transaction. Record the same refusal in a clean transaction.
            await using var retry = Open(tenant);
            await CommittedAsync(retry, async _ =>
            {
                var user = await LockUserAsync(retry, found.UserId, ct).ConfigureAwait(false);
                if (!Usable(user, found.Stamp))
                    return false;
                var now = Now();
                var current = await ChallengeStore.RefreshAsync(retry, found, now, ct).ConfigureAwait(false);
                if (current is null || !await ChallengeStore.RejectAsync(retry, current, now, ct).ConfigureAwait(false))
                    return false;
                if (current.ParentId is not null && await ChallengeStore.FindParentAsync(retry, current, ChallengePurpose.Enrollment, now, ct).ConfigureAwait(false) is { } parent)
                    await ChallengeStore.RejectAsync(retry, parent, now, ct).ConfigureAwait(false);
                return true;
            }, cancellationToken: ct).ConfigureAwait(false);
            return await NotRegisteredAsync(retry, ct).ConfigureAwait(false);
        }
        if (registered is null)
            return await NotRegisteredAsync(space, ct).ConfigureAwait(false);

        // The credential is committed: from here the registration stands whatever the session check says, and the caller's cancellation no
        // longer reaches it (ToResultAsync ignores it for the committed success).
        var signIn = await ToResultAsync(space, tenant, new Outcome(SpoSignInStatus.Succeeded, registered), ct).ConfigureAwait(false);
        if (signIn.Status == SpoSignInStatus.Failed && signIn.FailureReason == SpoSignInFailureReason.None)
            signIn = new(SpoSignInStatus.Failed, failureReason: SpoSignInFailureReason.SessionRefused);
        return new(true, signIn);
    }

    private static async Task<SpoPasskeyRegistrationResult> NotRegisteredAsync(ISpoObjectSpace space, CancellationToken ct) =>
        new(false, await FailAsync(space, ct).ConfigureAwait(false));

    internal async Task<SpoPasskeyRequest> BeginPasskeySignInAsync(Guid? tenant, string sourceKey, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceKey);
        if (sourceKey.Length > 256)
            throw new ArgumentException(SecurityMessages.PasskeySourceKeyTooLong, nameof(sourceKey));
        var sourceBytes = Encoding.UTF8.GetBytes(sourceKey);
        string sourceBucketHash;
        try
        {
            sourceBucketHash = Convert.ToHexString(SHA256.HashData(sourceBytes));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(sourceBytes);
        }
        var verifier = PasskeyVerifier();
        await using var space = Open(tenant);
        return await CommittedAsync(space, async _ =>
        {
            var options = verifier.CreateAssertionOptions();
            var handle = await ChallengeStore.IssueDiscoverableAsync(space, Now(), options, sourceBucketHash, ct).ConfigureAwait(false);
            await CommitRequiredAsync(space, ct).ConfigureAwait(false);
            return new SpoPasskeyRequest(handle, options);
        }, new SpoTransactionOptions { Isolation = SpoIsolationLevel.Serializable, Retries = 2 }, ct).ConfigureAwait(false);
    }

    internal async Task<SpoPasskeyRequest> BeginPasskeySecondFactorAsync(Guid? tenant, SpoPendingHandle pending, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(pending);
        var verifier = PasskeyVerifier();
        await using var space = Open(tenant);
        var found = await ChallengeStore.FindAsync(space, pending, ChallengePurpose.SecondFactor, Now(), ct).ConfigureAwait(false)
            ?? throw SpoSecurityException.ContextDenied();

        return await CommittedAsync(space, async _ =>
        {
            var user = await RequireUnlockedAsync(space, found.UserId, found.Stamp, ct).ConfigureAwait(false);
            var now = Now();
            var parent = await ChallengeStore.RefreshAsync(space, found, now, ct).ConfigureAwait(false)
                ?? throw SpoSecurityException.ContextDenied();
            var existing = await PasskeyService.DescriptorsAsync(space, user.Id, ct).ConfigureAwait(false);
            if (existing.Length == 0)
                throw SpoSecurityException.ContextDenied();
            var options = verifier.CreateAssertionOptions(existing);
            var handle = await ChallengeStore.IssueAsync(space, user, ChallengePurpose.PasskeySecondFactor, now, ct,
                optionsJson: options, parentId: parent.Id, deadline: parent.ExpiresUtc).ConfigureAwait(false);
            await CommitRequiredAsync(space, ct).ConfigureAwait(false);
            return new SpoPasskeyRequest(handle, options);
        }, cancellationToken: ct).ConfigureAwait(false);
    }

    internal async Task<SpoSignInResult> CompletePasskeySignInAsync(Guid? tenant, SpoPendingHandle handle, string response, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(handle);
        ArgumentNullException.ThrowIfNull(response);
        var verifier = PasskeyVerifier();
        await using var space = Open(tenant);
        var found = await ChallengeStore.FindAsync(space, handle, ChallengePurpose.PasskeyDiscoverable, Now(), ct).ConfigureAwait(false)
            ?? await ChallengeStore.FindAsync(space, handle, ChallengePurpose.PasskeySecondFactor, Now(), ct).ConfigureAwait(false);
        if (found is null)
            return await FailAsync(space, ct).ConfigureAwait(false);

        var assertion = PasskeyService.ReadAssertion(response);
        var discoverable = found.Purpose == ChallengePurpose.PasskeyDiscoverable;
        if (discoverable != (found.BoundUserId is null))
            return await FailAsync(space, ct).ConfigureAwait(false);
        (Outcome Result, PasskeyService.Check Check, bool EnteredLockout) attempt;
        try
        {
            attempt = await CommittedAsync(space, async _ =>
            {
                var check = PasskeyService.Check.Rejected;
                var candidate = assertion is null ? null : await PasskeyService.FindAsync(space, assertion.RawId, ct).ConfigureAwait(false);
                var userId = discoverable ? candidate?.UserId : found.UserId;
                var user = userId is { } id ? await LockUserAsync(space, id, ct).ConfigureAwait(false) : null;
                var now = Now();
                var current = await ChallengeStore.RefreshAsync(space, found, now, ct).ConfigureAwait(false);
                if (current?.OptionsJson is not { } json)
                    return (new Outcome(SpoSignInStatus.Failed), check, false);
                var state = user is not null ? await StateOfAsync(space, user.Id, ct).ConfigureAwait(false) : null;
                // A temporary password lock does not stop a passkey sign-in; as the second factor of a password sign-in it does.
                if (user is not { IsActive: true } || user.IsLocked == true
                    || (!discoverable && (IsTemporarilyLocked(state, now) || !Usable(user, found.Stamp))))
                {
                    await ChallengeStore.RejectAsync(space, current, now, ct).ConfigureAwait(false);
                    return (new Outcome(SpoSignInStatus.Failed), check, false);
                }

                var parent = discoverable ? null : await ChallengeStore.FindParentAsync(space, current, ChallengePurpose.SecondFactor, now, ct).ConfigureAwait(false);
                if (!discoverable && parent is null)
                    return (new Outcome(SpoSignInStatus.Failed), check, false);

                // Re-read the credential under the user lock before comparing its counter.
                if (candidate is not null && candidate.UserId == user.Id && assertion is not null)
                {
                    var passkey = await space.GetForUpdateAsync<SpoPasskey>(candidate.Id, SpoLockMode.Exclusive, cancellationToken: ct).ConfigureAwait(false);
                    if (passkey is not null && passkey.UserId == user.Id)
                        check = await verifier.VerifyAsync(json, assertion, passkey, discoverable, ct).ConfigureAwait(false);
                }
                now = Now();
                if (check != PasskeyService.Check.Accepted)
                {
                    var recorded = await ChallengeStore.RejectAsync(space, current, now, ct).ConfigureAwait(false);
                    if (!recorded)
                        check = PasskeyService.Check.Rejected;
                    var enteredLockout = false;
                    if (recorded && parent is not null && await ChallengeStore.RejectAsync(space, parent, now, ct).ConfigureAwait(false))
                    {
                        enteredLockout = CountFailure(space, user, state, now);
                        await CommitRequiredAsync(space, ct).ConfigureAwait(false);
                    }
                    return (new Outcome(SpoSignInStatus.Failed, user), check, enteredLockout);
                }

                if (!await ChallengeStore.UseAsync(space, current, now, ct).ConfigureAwait(false)
                    || (parent is not null && !await ChallengeStore.UseAsync(space, parent, now, ct).ConfigureAwait(false)))
                    throw new ContinuationChangedException();

                var verifiedExternal = parent?.VerifiedExternal == true;
                var factors = await secondFactors.DecideAsync(space, user, verifiedExternal, alreadySatisfied: true, ct).ConfigureAwait(false);
                var result = await ContinueAsync(space, user, state, factors, verifiedExternal, true, now, ct).ConfigureAwait(false);
                return (result, check, false);
            }, cancellationToken: ct).ConfigureAwait(false);
        }
        catch (ContinuationChangedException)
        {
            return await FailAsync(space, ct).ConfigureAwait(false);
        }
        // Best effort, like every event of a refusal: the attempt already committed, and a failed write never replaces its answer.
        if (attempt.Check == PasskeyService.Check.CloneSuspected)
            await AuditAsync(space, SpoAuditKind.PasskeyCloneSuspected, attempt.Result.User, committed: true, ct).ConfigureAwait(false);
        if (attempt.EnteredLockout)
            await AuditAsync(space, SpoAuditKind.LockedOut, attempt.Result.User, committed: true, ct).ConfigureAwait(false);

        return await ToResultAsync(space, tenant, attempt.Result, ct).ConfigureAwait(false);
    }
}
