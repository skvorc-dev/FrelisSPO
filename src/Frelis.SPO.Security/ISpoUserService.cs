using Frelis.SPO.Abstractions.ObjectSpace;

namespace Frelis.SPO.Security;

/// <summary>Administers built-in users in a local ObjectSpace. Experimental (D-64).</summary>
/// <remarks>The supplied ObjectSpace owns all changes. The caller commits or rolls them back.
/// The tenant comes from that space. Each call requires either the administrative role or
/// <c>security.manage</c> in the relevant scope. Administrative roles carry additional protections.</remarks>
public interface ISpoUserService
{
    /// <summary>Creates an active user in the supplied ObjectSpace. When a password is omitted, link a primary factor before committing.</summary>
    TUser CreateUser<TUser>(ISpoObjectSpace space, string userName, string? password = null, bool mustChangePassword = false) where TUser : SpoUser;

    /// <summary>Asynchronous form of <c>CreateUser</c>.</summary>
    Task<TUser> CreateUserAsync<TUser>(ISpoObjectSpace space, string userName, string? password = null, bool mustChangePassword = false, CancellationToken cancellationToken = default) where TUser : SpoUser;

    /// <summary>Sets a user's password after applying the tenant policy.</summary>
    /// <remarks>Passkeys and the second factor stay. For a compromised account call <c>RemovePasskeys</c> and <c>ResetSecondFactor</c> too.</remarks>
    void SetPassword(ISpoObjectSpace space, SpoUser user, string password, bool mustChangePassword = false);

    /// <summary>Asynchronous form of <c>SetPassword</c>.</summary>
    Task SetPasswordAsync(ISpoObjectSpace space, SpoUser user, string password, bool mustChangePassword = false, CancellationToken cancellationToken = default);

    /// <summary>For authorized user administration, verifies the active and unlocked user's current password and replaces it with a password that meets the tenant policy.</summary>
    /// <remarks>This privileged management operation does not count interactive sign-in failures; apply management-endpoint limits in the host.
    /// A new password equal to the current one is refused with <c>SPO1376</c>.</remarks>
    void ChangePassword(ISpoObjectSpace space, SpoUser user, string currentPassword, string newPassword);

    /// <summary>Asynchronous form of <c>ChangePassword</c>.</summary>
    Task ChangePasswordAsync(ISpoObjectSpace space, SpoUser user, string currentPassword, string newPassword, CancellationToken cancellationToken = default);

    /// <summary>Removes every passkey of the user and gives the user a new security stamp.</summary>
    /// <remarks>The commit requires a remaining primary factor: give a user who has passkeys only a password (or an external login) first.</remarks>
    void RemovePasskeys(ISpoObjectSpace space, SpoUser user);

    /// <summary>Asynchronous form of <c>RemovePasskeys</c>.</summary>
    Task RemovePasskeysAsync(ISpoObjectSpace space, SpoUser user, CancellationToken cancellationToken = default);

    /// <summary>Removes the user's authenticator enrollment and recovery codes and gives the user a new security stamp.</summary>
    /// <remarks>Passkeys stay. A policy that requires a second factor asks the user to enroll again at the next sign-in.</remarks>
    void ResetSecondFactor(ISpoObjectSpace space, SpoUser user);

    /// <summary>Asynchronous form of <c>ResetSecondFactor</c>.</summary>
    Task ResetSecondFactorAsync(ISpoObjectSpace space, SpoUser user, CancellationToken cancellationToken = default);

    /// <summary>Links the provider and subject verified by the application. Linking the same identity to the same user again makes no change.</summary>
    void AddExternalLogin(ISpoObjectSpace space, SpoUser user, string provider, string subjectId);

    /// <summary>Asynchronous form of <c>AddExternalLogin</c>.</summary>
    Task AddExternalLoginAsync(ISpoObjectSpace space, SpoUser user, string provider, string subjectId, CancellationToken cancellationToken = default);

    /// <summary>Removes the matching external login if present. The commit requires a remaining primary factor.</summary>
    void RemoveLogin(ISpoObjectSpace space, SpoUser user, string provider, string subjectId);

    /// <summary>Asynchronous form of <c>RemoveLogin</c>.</summary>
    Task RemoveLoginAsync(ISpoObjectSpace space, SpoUser user, string provider, string subjectId, CancellationToken cancellationToken = default);

    /// <summary>Locks access for this user until an authorized caller unlocks it.</summary>
    void Lock(ISpoObjectSpace space, SpoUser user);

    /// <summary>Asynchronous form of <c>Lock</c>.</summary>
    Task LockAsync(ISpoObjectSpace space, SpoUser user, CancellationToken cancellationToken = default);

    /// <summary>Clears the administrator lock on this user.</summary>
    void Unlock(ISpoObjectSpace space, SpoUser user);

    /// <summary>Asynchronous form of <c>Unlock</c>.</summary>
    Task UnlockAsync(ISpoObjectSpace space, SpoUser user, CancellationToken cancellationToken = default);

    /// <summary>Deactivates this user.</summary>
    void Deactivate(ISpoObjectSpace space, SpoUser user);

    /// <summary>Asynchronous form of <c>Deactivate</c>.</summary>
    Task DeactivateAsync(ISpoObjectSpace space, SpoUser user, CancellationToken cancellationToken = default);

    /// <summary>Reactivates this user without clearing an administrator lock.</summary>
    void Activate(ISpoObjectSpace space, SpoUser user);

    /// <inheritdoc cref="Activate"/>
    Task ActivateAsync(ISpoObjectSpace space, SpoUser user, CancellationToken cancellationToken = default);

    /// <summary>Assigns the role with the exact name to the user for the specified company.</summary>
    void AssignRole(ISpoObjectSpace space, SpoUser user, string roleName, Guid company);

    /// <summary>Asynchronous form of <c>AssignRole</c>.</summary>
    Task AssignRoleAsync(ISpoObjectSpace space, SpoUser user, string roleName, Guid company, CancellationToken cancellationToken = default);

    /// <summary>Removes the assignment of the named role to the user for the specified company.</summary>
    void RemoveRole(ISpoObjectSpace space, SpoUser user, string roleName, Guid company);

    /// <summary>Asynchronous form of <c>RemoveRole</c>.</summary>
    Task RemoveRoleAsync(ISpoObjectSpace space, SpoUser user, string roleName, Guid company, CancellationToken cancellationToken = default);

    /// <summary>Allows this user to access the specified company.</summary>
    void AllowCompany(ISpoObjectSpace space, SpoUser user, Guid company);

    /// <summary>Asynchronous form of <c>AllowCompany</c>.</summary>
    Task AllowCompanyAsync(ISpoObjectSpace space, SpoUser user, Guid company, CancellationToken cancellationToken = default);

    /// <summary>Removes the user's access to the specified company if present.</summary>
    void RemoveCompany(ISpoObjectSpace space, SpoUser user, Guid company);

    /// <inheritdoc cref="RemoveCompany"/>
    Task RemoveCompanyAsync(ISpoObjectSpace space, SpoUser user, Guid company, CancellationToken cancellationToken = default);
}
