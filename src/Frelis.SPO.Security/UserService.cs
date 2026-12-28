using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Security.Passwords;

namespace Frelis.SPO.Security;

internal sealed class UserService(SecurityRealm realm) : ISpoUserService
{
    public TUser CreateUser<TUser>(ISpoObjectSpace space, string userName, string? password = null, bool mustChangePassword = false)
        where TUser : SpoUser =>
        CreateAsync<TUser>(space, userName, password, mustChangePassword, false, default).GetAwaiter().GetResult();

    public Task<TUser> CreateUserAsync<TUser>(ISpoObjectSpace space, string userName, string? password = null, bool mustChangePassword = false,
        CancellationToken cancellationToken = default) where TUser : SpoUser =>
        CreateAsync<TUser>(space, userName, password, mustChangePassword, true, cancellationToken).AsTask();

    public void SetPassword(ISpoObjectSpace space, SpoUser user, string password, bool mustChangePassword = false) =>
        SetAsync(space, user, password, mustChangePassword, false, default).GetAwaiter().GetResult();

    public Task SetPasswordAsync(ISpoObjectSpace space, SpoUser user, string password, bool mustChangePassword = false,
        CancellationToken cancellationToken = default) =>
        SetAsync(space, user, password, mustChangePassword, true, cancellationToken).AsTask();

    public void ChangePassword(ISpoObjectSpace space, SpoUser user, string currentPassword, string newPassword) =>
        ChangeAsync(space, user, currentPassword, newPassword, false, default).GetAwaiter().GetResult();

    public Task ChangePasswordAsync(ISpoObjectSpace space, SpoUser user, string currentPassword, string newPassword,
        CancellationToken cancellationToken = default) =>
        ChangeAsync(space, user, currentPassword, newPassword, true, cancellationToken).AsTask();

    public void RemovePasskeys(ISpoObjectSpace space, SpoUser user) =>
        RemoveFactorsAsync(space, user, passkeys: true, false, default).GetAwaiter().GetResult();

    public Task RemovePasskeysAsync(ISpoObjectSpace space, SpoUser user, CancellationToken cancellationToken = default) =>
        RemoveFactorsAsync(space, user, passkeys: true, true, cancellationToken).AsTask();

    public void ResetSecondFactor(ISpoObjectSpace space, SpoUser user) =>
        RemoveFactorsAsync(space, user, passkeys: false, false, default).GetAwaiter().GetResult();

    public Task ResetSecondFactorAsync(ISpoObjectSpace space, SpoUser user, CancellationToken cancellationToken = default) =>
        RemoveFactorsAsync(space, user, passkeys: false, true, cancellationToken).AsTask();

    public void AddExternalLogin(ISpoObjectSpace space, SpoUser user, string provider, string subjectId) =>
        SetLoginAsync(space, user, provider, subjectId, remove: false, false, default).GetAwaiter().GetResult();

    public Task AddExternalLoginAsync(ISpoObjectSpace space, SpoUser user, string provider, string subjectId,
        CancellationToken cancellationToken = default) =>
        SetLoginAsync(space, user, provider, subjectId, remove: false, true, cancellationToken).AsTask();

    public void RemoveLogin(ISpoObjectSpace space, SpoUser user, string provider, string subjectId) =>
        SetLoginAsync(space, user, provider, subjectId, remove: true, false, default).GetAwaiter().GetResult();

    public Task RemoveLoginAsync(ISpoObjectSpace space, SpoUser user, string provider, string subjectId,
        CancellationToken cancellationToken = default) =>
        SetLoginAsync(space, user, provider, subjectId, remove: true, true, cancellationToken).AsTask();

    public void Lock(ISpoObjectSpace space, SpoUser user) =>
        SetAccessAsync(space, user, UserAccess.Lock, false, default).GetAwaiter().GetResult();

    public Task LockAsync(ISpoObjectSpace space, SpoUser user, CancellationToken cancellationToken = default) =>
        SetAccessAsync(space, user, UserAccess.Lock, true, cancellationToken).AsTask();

    public void Unlock(ISpoObjectSpace space, SpoUser user) =>
        SetAccessAsync(space, user, UserAccess.Unlock, false, default).GetAwaiter().GetResult();

    public Task UnlockAsync(ISpoObjectSpace space, SpoUser user, CancellationToken cancellationToken = default) =>
        SetAccessAsync(space, user, UserAccess.Unlock, true, cancellationToken).AsTask();

    public void Deactivate(ISpoObjectSpace space, SpoUser user) =>
        SetAccessAsync(space, user, UserAccess.Deactivate, false, default).GetAwaiter().GetResult();

    public Task DeactivateAsync(ISpoObjectSpace space, SpoUser user, CancellationToken cancellationToken = default) =>
        SetAccessAsync(space, user, UserAccess.Deactivate, true, cancellationToken).AsTask();

    public void AssignRole(ISpoObjectSpace space, SpoUser user, string roleName, Guid company) =>
        SetRoleAsync(space, user, roleName, company, remove: false, false, default).GetAwaiter().GetResult();

    public Task AssignRoleAsync(ISpoObjectSpace space, SpoUser user, string roleName, Guid company, CancellationToken cancellationToken = default) =>
        SetRoleAsync(space, user, roleName, company, remove: false, true, cancellationToken).AsTask();

    public void RemoveRole(ISpoObjectSpace space, SpoUser user, string roleName, Guid company) =>
        SetRoleAsync(space, user, roleName, company, remove: true, false, default).GetAwaiter().GetResult();

    public Task RemoveRoleAsync(ISpoObjectSpace space, SpoUser user, string roleName, Guid company, CancellationToken cancellationToken = default) =>
        SetRoleAsync(space, user, roleName, company, remove: true, true, cancellationToken).AsTask();

    public void AllowCompany(ISpoObjectSpace space, SpoUser user, Guid company) =>
        SetCompanyAsync(space, user, company, remove: false, false, default).GetAwaiter().GetResult();

    public Task AllowCompanyAsync(ISpoObjectSpace space, SpoUser user, Guid company, CancellationToken cancellationToken = default) =>
        SetCompanyAsync(space, user, company, remove: false, true, cancellationToken).AsTask();

    public void Activate(ISpoObjectSpace space, SpoUser user) =>
        SetAccessAsync(space, user, UserAccess.Activate, false, default).GetAwaiter().GetResult();

    public Task ActivateAsync(ISpoObjectSpace space, SpoUser user, CancellationToken cancellationToken = default) =>
        SetAccessAsync(space, user, UserAccess.Activate, true, cancellationToken).AsTask();

    public void RemoveCompany(ISpoObjectSpace space, SpoUser user, Guid company) =>
        SetCompanyAsync(space, user, company, remove: true, false, default).GetAwaiter().GetResult();

    public Task RemoveCompanyAsync(ISpoObjectSpace space, SpoUser user, Guid company, CancellationToken cancellationToken = default) =>
        SetCompanyAsync(space, user, company, remove: true, true, cancellationToken).AsTask();

    private enum UserAccess { Lock, Unlock, Deactivate, Activate }

    private SpoObjectSpace CheckSpace(ISpoObjectSpace space)
    {
        ArgumentNullException.ThrowIfNull(space);
        if (space is not SpoObjectSpace { IsRemote: false, IsNested: false, IsNonPersistent: false } local
            || !ReferenceEquals(local.Model.ContextAdmission, realm)
            || (local.Model.TenantMode && local.Context.TenantId is null))
            throw SpoSecurityException.UserServiceSpace();
        return local;
    }

    private SpoObjectSpace CheckUser(ISpoObjectSpace space, SpoUser user)
    {
        ArgumentNullException.ThrowIfNull(user);
        var local = CheckSpace(space);
        // Refuses a user of another ObjectSpace as well (SpoObjectSpaceException.NotTracked).
        if (local.IsObjectToDelete(user))
            throw SpoSecurityException.UserServiceSpace();
        return local;
    }

    private async ValueTask<TUser> CreateAsync<TUser>(ISpoObjectSpace space, string userName, string? password, bool mustChangePassword,
        bool async, CancellationToken cancellationToken) where TUser : SpoUser
    {
        CheckSpace(space);
        await SecurityDataRules.RequireAsync(space, null, Guid.Empty, async, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(userName) || userName.Length > 250)
            throw SpoSecurityException.InvalidIdentity(nameof(userName));
        // The save normalizes the name, which refuses malformed UTF-16: refuse it here, before the hash is paid for and an object is tracked.
        try
        {
            _ = SpoUser.Normalize(userName);
        }
        catch (ArgumentException)
        {
            throw SpoSecurityException.InvalidIdentity(nameof(userName));
        }
        if (password is null && mustChangePassword)
            throw SpoSecurityException.ChangeRefused();

        var hash = password is null ? null : await HashAsync(space, null, password, async, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        var user = space.CreateObject<TUser>();
        user.UserName = userName;
        user.IsActive = true;
        PrimaryFactors.Created(user);
        if (hash is not null)
            PrimaryFactors.Prepare(user, hash, mustChangePassword);
        return user;
    }

    private async ValueTask SetAsync(ISpoObjectSpace space, SpoUser user, string password, bool mustChangePassword,
        bool async, CancellationToken cancellationToken)
    {
        CheckUser(space, user);
        await SecurityDataRules.RequireAsync(space, user, Guid.Empty, async, cancellationToken).ConfigureAwait(false);
        var hash = await HashAsync(space, user, password, async, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        PrimaryFactors.Prepare(user, hash, mustChangePassword);
    }

    private async ValueTask ChangeAsync(ISpoObjectSpace space, SpoUser user, string currentPassword, string newPassword,
        bool async, CancellationToken cancellationToken)
    {
        CheckUser(space, user);
        await SecurityDataRules.RequireAsync(space, user, Guid.Empty, async, cancellationToken).ConfigureAwait(false);
        ArgumentNullException.ThrowIfNull(currentPassword);
        if (!user.IsActive || user.IsLocked == true)
            throw SpoSecurityException.ChangeRefused();

        var stored = await PrimaryFactors.PasswordOfAsync(space, user, async, cancellationToken).ConfigureAwait(false);
        if (realm.Passwords is not { } passwords)
            throw SpoSecurityException.PasswordModeDenied();
        var canUsePassword = await PasswordAllowedAsync(space, user, async, cancellationToken).ConfigureAwait(false);
        var verification = passwords.VerifyAsync(currentPassword, stored, canUsePassword, cancellationToken);
        var result = async ? await verification.ConfigureAwait(false) : verification.AsTask().GetAwaiter().GetResult();
        if (result.Status == PasswordHashStatus.Busy)
            throw SpoSecurityException.PasswordBusy();
        if (result.Status != PasswordHashStatus.Succeeded)
            throw SpoSecurityException.ChangeRefused();
        var hash = await HashAsync(space, user, newPassword, async, cancellationToken).ConfigureAwait(false);
        var repeated = passwords.VerifyAsync(newPassword, stored, true, cancellationToken);
        var unchanged = async ? await repeated.ConfigureAwait(false) : repeated.AsTask().GetAwaiter().GetResult();
        if (unchanged.Status == PasswordHashStatus.Busy)
            throw SpoSecurityException.PasswordBusy();
        if (unchanged.Status == PasswordHashStatus.Succeeded)
            throw SpoSecurityException.PolicyDenied();
        cancellationToken.ThrowIfCancellationRequested();
        PrimaryFactors.Prepare(user, hash, false);
    }

    // Removes the user's passkeys, or the authenticator enrollment and recovery codes. The delete hooks of the rows check who may, rotate
    // the user's stamp and stage the audit event; the recovery codes have no hook of their own and go with the enrollment.
    private async ValueTask RemoveFactorsAsync(ISpoObjectSpace space, SpoUser user, bool passkeys, bool async, CancellationToken cancellationToken)
    {
        CheckUser(space, user);
        await SecurityDataRules.RequireAsync(space, user, Guid.Empty, async, cancellationToken).ConfigureAwait(false);
        if (space.IsNewObject(user))
            return;
        var userId = user.Id;
        List<SpoPasskey> credentials = [];
        List<SpoLoginState> enrollments = [];
        List<SpoRecoveryCode> codes = [];
        using (PackageReads.ElevateRows(space))
        {
            if (passkeys)
            {
                credentials = await RuleData.ListAsync(space.Query<SpoPasskey>().Where(row => row.UserId == userId), async, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                enrollments = await RuleData.ListAsync(space.Query<SpoLoginState>().Where(row => row.UserId == userId), async, cancellationToken).ConfigureAwait(false);
                codes = await RuleData.ListAsync(space.Query<SpoRecoveryCode>().Where(row => row.UserId == userId), async, cancellationToken).ConfigureAwait(false);
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        Remove(space, credentials, SpoPasskey.SpoMetadata);
        Remove(space, codes, SpoRecoveryCode.SpoMetadata);
        Remove(space, enrollments, SpoLoginState.SpoMetadata);
        // The delete hooks rotate the stamp. With nothing to delete it is rotated here: the user's sessions end in any case.
        if (credentials.Count + codes.Count + enrollments.Count == 0)
            SecurityVersions.TouchUser(space, user, decidedAtCommit: true);
    }

    private static void Remove<T>(ISpoObjectSpace space, List<T> rows, Frelis.SPO.Abstractions.Metadata.EntityMetadata type)
        where T : Frelis.SPO.Abstractions.Entities.SPOLiteObject
    {
        foreach (var row in rows)
            if (!space.IsObjectToDelete(row))
            {
                SecurityDataRules.MarkCleanup(space, row, type);
                space.Delete(row);
            }
    }

    internal async ValueTask<string> HashAsync(ISpoObjectSpace space, SpoUser? user, string password, bool async, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(password);
        if (realm.Passwords is not { } hasher || !await PasswordAllowedAsync(space, user, async, cancellationToken).ConfigureAwait(false))
            throw SpoSecurityException.PasswordModeDenied();
        var policy = await ReadPolicyAsync(space, async, cancellationToken).ConfigureAwait(false);
        if (!policy.CheckPolicy(password))
            throw SpoSecurityException.PolicyDenied();
        var operation = hasher.HashAsync(password, cancellationToken);
        var result = async ? await operation.ConfigureAwait(false) : operation.AsTask().GetAwaiter().GetResult();
        return result.Status switch
        {
            PasswordHashStatus.Succeeded => result.Phc!,
            PasswordHashStatus.Busy => throw SpoSecurityException.PasswordBusy(),
            _ => throw SpoSecurityException.PolicyDenied(),
        };
    }

    internal async ValueTask<SpoPasswordPolicy> ReadPolicyAsync(ISpoObjectSpace space, bool async, CancellationToken cancellationToken)
    {
        if (realm.PasswordPolicy is not { } floor)
            throw SpoSecurityException.PasswordModeDenied();
        var tenant = SecurityVersions.TenantKey(space.Context);
        using var elevated = PackageReads.Elevate(space);
        var settings = (await RuleData.ListAsync(space.Query<SpoSecuritySettings>().Where(row => row.Tenant == tenant)
            .Select(row => new PasswordSettings.StoredPolicy(row.PasswordMinimumLength, row.PasswordMaximumLength, row.PasswordRequireUppercase,
                row.PasswordRequireLowercase, row.PasswordRequireDigit, row.PasswordRequireSymbol)), async, cancellationToken).ConfigureAwait(false))
            .FirstOrDefault();
        return PasswordSettings.Apply(floor, settings) ?? throw SpoSecurityException.PolicyBelowFloor();
    }

    private async ValueTask<bool> PasswordAllowedAsync(ISpoObjectSpace space, SpoUser? user, bool async, CancellationToken cancellationToken) =>
        realm.PasswordLoginMode switch
        {
            SpoPasswordLogin.Enabled => true,
            SpoPasswordLogin.DisabledWhenExternalLinked => user is null
                || !await PrimaryFactors.HasExternalAsync(space, user, async, cancellationToken).ConfigureAwait(false),
            _ => false,
        };

    private sealed record LoginMatch(Guid Id, LoginKind Kind, string Provider, string SubjectId);

    private static async ValueTask<SpoUserLogin?> LoginOfAsync(ISpoObjectSpace space, Guid id, bool async, CancellationToken cancellationToken)
    {
        using var elevated = PackageReads.ElevateRows(space);
        return await FirstAsync(space.Query<SpoUserLogin>().Where(existing => existing.Id == id), async, cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask SetLoginAsync(ISpoObjectSpace space, SpoUser user, string provider, string subjectId, bool remove,
        bool async, CancellationToken cancellationToken)
    {
        CheckUser(space, user);
        await SecurityDataRules.RequireAsync(space, user, Guid.Empty, async, cancellationToken).ConfigureAwait(false);
        if (!ExternalLoginKey.TryCreate(provider, subjectId, out var identityKey))
            throw SpoSecurityException.LoginInvalid();

        SpoUserLogin? login;
        using (PackageReads.Elevate(space))
        {
            var staged = space.ModifiedObjects.OfType<SpoUserLogin>().Where(space.IsNewObject).ToArray();
            login = staged.FirstOrDefault(existing => existing.UserId == user.Id && existing.IdentityKey == identityKey);
            var owned = space.Query<SpoUserLogin>().Where(existing => existing.UserId == user.Id && existing.IdentityKey == identityKey);
            var match = login is not null
                ? new LoginMatch(login.Id, login.Kind, login.Provider, login.SubjectId)
                : (await RuleData.ListAsync(owned.Select(existing => new LoginMatch(existing.Id, existing.Kind, existing.Provider, existing.SubjectId)),
                    async, cancellationToken).ConfigureAwait(false)).SingleOrDefault();
            if (match is not null)
            {
                if (match.Kind != LoginKind.External || !string.Equals(match.Provider, provider, StringComparison.Ordinal)
                    || !string.Equals(match.SubjectId, subjectId, StringComparison.Ordinal))
                {
                    if (remove)
                        return;
                    throw SpoSecurityException.LoginInvalid();
                }
                // Only materialize the target user's row; the projection also works when its tracked fields are withheld.
                if (login is null)
                    login = await LoginOfAsync(space, match.Id, async, cancellationToken).ConfigureAwait(false);
                if (login is null)
                {
                    if (remove)
                        return;
                    throw SpoSecurityException.LoginInvalid();
                }
            }
            else if (!remove)
            {
                // Enforce global uniqueness with a scalar query, never tracking a different user's login.
                var duplicates = space.Query<SpoUserLogin>().Where(existing => existing.IdentityKey == identityKey);
                if (staged.Any(existing => existing.IdentityKey == identityKey)
                    || (async ? await duplicates.AnyAsync(cancellationToken).ConfigureAwait(false) : duplicates.Any()))
                    throw SpoSecurityException.LoginInvalid();
            }
        }
        if (login is not null)
        {
            if (remove && !space.IsObjectToDelete(login))
                space.Delete(login);
            else if (!remove && space.IsObjectToDelete(login))
                throw SpoSecurityException.LoginInvalid();
            return;
        }
        if (remove)
            return;

        var removePassword = realm.PasswordLoginMode == SpoPasswordLogin.DisabledWhenExternalLinked
            && await PrimaryFactors.PasswordOfAsync(space, user, async, cancellationToken).ConfigureAwait(false) is not null;
        cancellationToken.ThrowIfCancellationRequested();
        login = space.CreateObject<SpoUserLogin>();
        login.User = user;
        login.Kind = LoginKind.External;
        login.Provider = provider;
        login.SubjectId = subjectId;
        login.IdentityKey = identityKey;
        if (removePassword)
            PrimaryFactors.Prepare(user, null, null);
    }

    private async ValueTask SetAccessAsync(ISpoObjectSpace space, SpoUser user, UserAccess access, bool async, CancellationToken cancellationToken)
    {
        CheckUser(space, user);
        await SecurityDataRules.RequireAsync(space, user, Guid.Empty, async, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        switch (access)
        {
            case UserAccess.Lock:
                SecurityVersions.PrepareLock(user, true);
                break;
            case UserAccess.Unlock when user.IsLocked == true:
                SecurityVersions.PrepareLock(user, null);
                break;
            case UserAccess.Deactivate:
            case UserAccess.Activate:
                user.IsActive = access == UserAccess.Activate;
                break;
        }
    }

    private async ValueTask SetRoleAsync(ISpoObjectSpace space, SpoUser user, string roleName, Guid company, bool remove, bool async,
        CancellationToken cancellationToken)
    {
        var local = CheckUser(space, user);
        CheckCompany(local, company);
        // The caller is authorized before any elevated read, so a denied caller never makes the target role tracked.
        await SecurityDataRules.RequireAsync(space, user, company, async, cancellationToken).ConfigureAwait(false);
        SpoRole? role = null;
        if (!string.IsNullOrWhiteSpace(roleName) && roleName.Length <= 250)
        {
            using var elevated = PackageReads.Elevate(space);
            var candidates = await RuleData.ListAsync(space.Query<SpoRole>().Where(row => row.Name == roleName), async, cancellationToken).ConfigureAwait(false);
            role = candidates.Find(row => string.Equals(row.Name, roleName, StringComparison.Ordinal));
        }
        await SecurityDataRules.RequireAsync(space, role, company, async, cancellationToken, assigns: true).ConfigureAwait(false);
        if (role is null || space.IsObjectToDelete(role))
            throw SpoSecurityException.InvalidIdentity(nameof(roleName));
        SpoUserRole? link;
        using (PackageReads.Elevate(space))
        {
            link = space.ModifiedObjects.OfType<SpoUserRole>().FirstOrDefault(row => space.IsNewObject(row)
                && row.UserId == user.Id && row.RoleId == role.Id && row.Company == company);
            if (link is null && !space.IsNewObject(user) && !space.IsNewObject(role))
                link = await FirstAsync(space.Query<SpoUserRole>().Where(row => row.UserId == user.Id && row.RoleId == role.Id && row.Company == company),
                    async, cancellationToken).ConfigureAwait(false);
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (remove)
        {
            if (link is not null && !space.IsObjectToDelete(link))
                space.Delete(link);
        }
        else if (link is null)
        {
            link = space.CreateObject<SpoUserRole>();
            link.User = user;
            link.Role = role;
            link.Company = company;
        }
        else if (space.IsObjectToDelete(link))
            throw SpoSecurityException.UserServiceSpace();
    }

    private async ValueTask SetCompanyAsync(ISpoObjectSpace space, SpoUser user, Guid company, bool remove, bool async, CancellationToken cancellationToken)
    {
        var local = CheckUser(space, user);
        CheckCompany(local, company);
        await SecurityDataRules.RequireAsync(space, user, company, async, cancellationToken).ConfigureAwait(false);
        var link = space.ModifiedObjects.OfType<SpoUserCompany>().FirstOrDefault(row => row.UserId == user.Id && row.Company == company);
        if (link is null && !space.IsNewObject(user))
        {
            using var elevated = PackageReads.Elevate(space);
            link = await FirstAsync(space.Query<SpoUserCompany>().Where(row => row.UserId == user.Id && row.Company == company), async,
                cancellationToken).ConfigureAwait(false);
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (remove)
        {
            if (link is not null && !space.IsObjectToDelete(link))
                space.Delete(link);
        }
        else if (link is null)
        {
            link = space.CreateObject<SpoUserCompany>();
            link.User = user;
            link.Company = company;
        }
        else if (space.IsObjectToDelete(link))
            throw SpoSecurityException.UserServiceSpace();
    }

    private static void CheckCompany(SpoObjectSpace space, Guid company)
    {
        if (company != Guid.Empty && !space.Model.CompanyMode)
            throw SpoSecurityException.WrongCompanyMode();
    }

    private static async ValueTask<T?> FirstAsync<T>(IQueryable<T> query, bool async, CancellationToken cancellationToken) where T : class =>
        (await RuleData.ListAsync(query.Take(1), async, cancellationToken).ConfigureAwait(false)).FirstOrDefault();
}
