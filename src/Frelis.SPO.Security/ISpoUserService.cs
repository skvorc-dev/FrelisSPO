using Frelis.SPO.Abstractions.ObjectSpace;

namespace Frelis.SPO.Security;

/// <summary>Administers built-in users in a local ObjectSpace. Experimental (D-64).</summary>
/// <remarks>The supplied ObjectSpace owns all changes. The caller commits or rolls them back.
/// The tenant comes from that space. Each call requires either the administrative role or
/// <c>security.manage</c> in the relevant scope. Administrative roles carry additional protections.</remarks>
public interface ISpoUserService
{
    /// <summary>Creates an active user in the supplied ObjectSpace. When a password is omitted, link a primary factor before committing.</summary>
    /// <typeparam name="TUser">The registered persistent user type to create.</typeparam>
    /// <param name="space">The local root ObjectSpace for the tenant in which the operation runs.</param>
    /// <param name="userName">The user name to store for the new user.</param>
    /// <param name="password">The initial password, subject to the tenant policy, or null to add a different primary factor before committing.</param>
    /// <param name="mustChangePassword">True requires the user to replace the password at the next sign-in.</param>
    TUser CreateUser<TUser>(ISpoObjectSpace space, string userName, string? password = null, bool mustChangePassword = false) where TUser : SpoUser;

    /// <summary>Asynchronous form of <c>CreateUser</c>.</summary>
    /// <typeparam name="TUser">The registered persistent user type to create.</typeparam>
    /// <param name="space">The local root ObjectSpace for the tenant in which the operation runs.</param>
    /// <param name="userName">The user name to store for the new user.</param>
    /// <param name="password">The initial password, subject to the tenant policy, or null to add a different primary factor before committing.</param>
    /// <param name="mustChangePassword">True requires the user to replace the password at the next sign-in.</param>
    /// <param name="cancellationToken">Cancels the administrative operation.</param>
    Task<TUser> CreateUserAsync<TUser>(ISpoObjectSpace space, string userName, string? password = null, bool mustChangePassword = false, CancellationToken cancellationToken = default) where TUser : SpoUser;

    /// <summary>Sets a user's password after applying the tenant policy.</summary>
    /// <remarks>Passkeys and the second factor stay. For a compromised account call <c>RemovePasskeys</c> and <c>ResetSecondFactor</c> too.</remarks>
    /// <param name="space">The local root ObjectSpace for the tenant in which the operation runs.</param>
    /// <param name="user">The user tracked by the supplied ObjectSpace.</param>
    /// <param name="password">The new password, subject to the tenant policy.</param>
    /// <param name="mustChangePassword">True requires the user to replace the password at the next sign-in.</param>
    void SetPassword(ISpoObjectSpace space, SpoUser user, string password, bool mustChangePassword = false);

    /// <summary>Asynchronous form of <c>SetPassword</c>.</summary>
    /// <param name="space">The local root ObjectSpace for the tenant in which the operation runs.</param>
    /// <param name="user">The user tracked by the supplied ObjectSpace.</param>
    /// <param name="password">The new password, subject to the tenant policy.</param>
    /// <param name="mustChangePassword">True requires the user to replace the password at the next sign-in.</param>
    /// <param name="cancellationToken">Cancels the administrative operation.</param>
    Task SetPasswordAsync(ISpoObjectSpace space, SpoUser user, string password, bool mustChangePassword = false, CancellationToken cancellationToken = default);

    /// <summary>For authorized user administration, verifies the active and unlocked user's current password and replaces it with a password that meets the tenant policy.</summary>
    /// <remarks>This privileged management operation does not count interactive sign-in failures; apply management-endpoint limits in the host.
    /// A new password equal to the current one is refused with <c>SPO1376</c>.</remarks>
    /// <param name="space">The local root ObjectSpace for the tenant in which the operation runs.</param>
    /// <param name="user">The user tracked by the supplied ObjectSpace.</param>
    /// <param name="currentPassword">The user’s current password to verify.</param>
    /// <param name="newPassword">The replacement password, subject to the tenant policy.</param>
    void ChangePassword(ISpoObjectSpace space, SpoUser user, string currentPassword, string newPassword);

    /// <summary>Asynchronous form of <c>ChangePassword</c>.</summary>
    /// <param name="space">The local root ObjectSpace for the tenant in which the operation runs.</param>
    /// <param name="user">The user tracked by the supplied ObjectSpace.</param>
    /// <param name="currentPassword">The user’s current password to verify.</param>
    /// <param name="newPassword">The replacement password, subject to the tenant policy.</param>
    /// <param name="cancellationToken">Cancels the administrative operation.</param>
    Task ChangePasswordAsync(ISpoObjectSpace space, SpoUser user, string currentPassword, string newPassword, CancellationToken cancellationToken = default);

    /// <summary>Removes every passkey of the user and gives the user a new security stamp.</summary>
    /// <remarks>The commit requires a remaining primary factor: give a user who has passkeys only a password (or an external login) first.</remarks>
    /// <param name="space">The local root ObjectSpace for the tenant in which the operation runs.</param>
    /// <param name="user">The user tracked by the supplied ObjectSpace.</param>
    void RemovePasskeys(ISpoObjectSpace space, SpoUser user);

    /// <summary>Asynchronous form of <c>RemovePasskeys</c>.</summary>
    /// <param name="space">The local root ObjectSpace for the tenant in which the operation runs.</param>
    /// <param name="user">The user tracked by the supplied ObjectSpace.</param>
    /// <param name="cancellationToken">Cancels the administrative operation.</param>
    Task RemovePasskeysAsync(ISpoObjectSpace space, SpoUser user, CancellationToken cancellationToken = default);

    /// <summary>Removes the user's authenticator enrollment and recovery codes and gives the user a new security stamp.</summary>
    /// <remarks>Passkeys stay. A policy that requires a second factor asks the user to enroll again at the next sign-in.</remarks>
    /// <param name="space">The local root ObjectSpace for the tenant in which the operation runs.</param>
    /// <param name="user">The user tracked by the supplied ObjectSpace.</param>
    void ResetSecondFactor(ISpoObjectSpace space, SpoUser user);

    /// <summary>Asynchronous form of <c>ResetSecondFactor</c>.</summary>
    /// <param name="space">The local root ObjectSpace for the tenant in which the operation runs.</param>
    /// <param name="user">The user tracked by the supplied ObjectSpace.</param>
    /// <param name="cancellationToken">Cancels the administrative operation.</param>
    Task ResetSecondFactorAsync(ISpoObjectSpace space, SpoUser user, CancellationToken cancellationToken = default);

    /// <summary>Links the provider and subject verified by the application. Linking the same identity to the same user again makes no change.</summary>
    /// <param name="space">The local root ObjectSpace for the tenant in which the operation runs.</param>
    /// <param name="user">The user tracked by the supplied ObjectSpace.</param>
    /// <param name="provider">The identifier of the external identity provider.</param>
    /// <param name="subjectId">The subject identifier issued by that provider.</param>
    void AddExternalLogin(ISpoObjectSpace space, SpoUser user, string provider, string subjectId);

    /// <summary>Asynchronous form of <c>AddExternalLogin</c>.</summary>
    /// <param name="space">The local root ObjectSpace for the tenant in which the operation runs.</param>
    /// <param name="user">The user tracked by the supplied ObjectSpace.</param>
    /// <param name="provider">The identifier of the external identity provider.</param>
    /// <param name="subjectId">The subject identifier issued by that provider.</param>
    /// <param name="cancellationToken">Cancels the administrative operation.</param>
    Task AddExternalLoginAsync(ISpoObjectSpace space, SpoUser user, string provider, string subjectId, CancellationToken cancellationToken = default);

    /// <summary>Removes the matching external login if present. The commit requires a remaining primary factor.</summary>
    /// <param name="space">The local root ObjectSpace for the tenant in which the operation runs.</param>
    /// <param name="user">The user tracked by the supplied ObjectSpace.</param>
    /// <param name="provider">The identifier of the external identity provider.</param>
    /// <param name="subjectId">The subject identifier issued by that provider.</param>
    void RemoveLogin(ISpoObjectSpace space, SpoUser user, string provider, string subjectId);

    /// <summary>Asynchronous form of <c>RemoveLogin</c>.</summary>
    /// <param name="space">The local root ObjectSpace for the tenant in which the operation runs.</param>
    /// <param name="user">The user tracked by the supplied ObjectSpace.</param>
    /// <param name="provider">The identifier of the external identity provider.</param>
    /// <param name="subjectId">The subject identifier issued by that provider.</param>
    /// <param name="cancellationToken">Cancels the administrative operation.</param>
    Task RemoveLoginAsync(ISpoObjectSpace space, SpoUser user, string provider, string subjectId, CancellationToken cancellationToken = default);

    /// <summary>Locks access for this user until an authorized caller unlocks it.</summary>
    /// <param name="space">The local root ObjectSpace for the tenant in which the operation runs.</param>
    /// <param name="user">The user tracked by the supplied ObjectSpace.</param>
    void Lock(ISpoObjectSpace space, SpoUser user);

    /// <summary>Asynchronous form of <c>Lock</c>.</summary>
    /// <param name="space">The local root ObjectSpace for the tenant in which the operation runs.</param>
    /// <param name="user">The user tracked by the supplied ObjectSpace.</param>
    /// <param name="cancellationToken">Cancels the administrative operation.</param>
    Task LockAsync(ISpoObjectSpace space, SpoUser user, CancellationToken cancellationToken = default);

    /// <summary>Clears the administrator lock on this user.</summary>
    /// <param name="space">The local root ObjectSpace for the tenant in which the operation runs.</param>
    /// <param name="user">The user tracked by the supplied ObjectSpace.</param>
    void Unlock(ISpoObjectSpace space, SpoUser user);

    /// <summary>Asynchronous form of <c>Unlock</c>.</summary>
    /// <param name="space">The local root ObjectSpace for the tenant in which the operation runs.</param>
    /// <param name="user">The user tracked by the supplied ObjectSpace.</param>
    /// <param name="cancellationToken">Cancels the administrative operation.</param>
    Task UnlockAsync(ISpoObjectSpace space, SpoUser user, CancellationToken cancellationToken = default);

    /// <summary>Deactivates this user.</summary>
    /// <param name="space">The local root ObjectSpace for the tenant in which the operation runs.</param>
    /// <param name="user">The user tracked by the supplied ObjectSpace.</param>
    void Deactivate(ISpoObjectSpace space, SpoUser user);

    /// <summary>Asynchronous form of <c>Deactivate</c>.</summary>
    /// <param name="space">The local root ObjectSpace for the tenant in which the operation runs.</param>
    /// <param name="user">The user tracked by the supplied ObjectSpace.</param>
    /// <param name="cancellationToken">Cancels the administrative operation.</param>
    Task DeactivateAsync(ISpoObjectSpace space, SpoUser user, CancellationToken cancellationToken = default);

    /// <summary>Reactivates this user without clearing an administrator lock.</summary>
    /// <param name="space">The local root ObjectSpace for the tenant in which the operation runs.</param>
    /// <param name="user">The user tracked by the supplied ObjectSpace.</param>
    void Activate(ISpoObjectSpace space, SpoUser user);

    /// <inheritdoc cref="Activate" path="/summary|/remarks|/returns|/exception"/>
    /// <param name="space">The local root ObjectSpace for the tenant in which the operation runs.</param>
    /// <param name="user">The user tracked by the supplied ObjectSpace.</param>
    /// <param name="cancellationToken">Cancels the administrative operation.</param>
    Task ActivateAsync(ISpoObjectSpace space, SpoUser user, CancellationToken cancellationToken = default);

    /// <summary>Assigns the role with the exact name to the user for the specified company.</summary>
    /// <param name="space">The local root ObjectSpace for the tenant in which the operation runs.</param>
    /// <param name="user">The user tracked by the supplied ObjectSpace.</param>
    /// <param name="roleName">The role name, matched exactly.</param>
    /// <param name="company">The company ID that scopes this assignment, or <see cref="Guid.Empty"/> for all companies the user may access.</param>
    void AssignRole(ISpoObjectSpace space, SpoUser user, string roleName, Guid company);

    /// <summary>Asynchronous form of <c>AssignRole</c>.</summary>
    /// <param name="space">The local root ObjectSpace for the tenant in which the operation runs.</param>
    /// <param name="user">The user tracked by the supplied ObjectSpace.</param>
    /// <param name="roleName">The role name, matched exactly.</param>
    /// <param name="company">The company ID that scopes this assignment, or <see cref="Guid.Empty"/> for all companies the user may access.</param>
    /// <param name="cancellationToken">Cancels the administrative operation.</param>
    Task AssignRoleAsync(ISpoObjectSpace space, SpoUser user, string roleName, Guid company, CancellationToken cancellationToken = default);

    /// <summary>Removes the assignment of the named role to the user for the specified company.</summary>
    /// <param name="space">The local root ObjectSpace for the tenant in which the operation runs.</param>
    /// <param name="user">The user tracked by the supplied ObjectSpace.</param>
    /// <param name="roleName">The role name, matched exactly.</param>
    /// <param name="company">The company ID that scopes this assignment, or <see cref="Guid.Empty"/> for all companies the user may access.</param>
    void RemoveRole(ISpoObjectSpace space, SpoUser user, string roleName, Guid company);

    /// <summary>Asynchronous form of <c>RemoveRole</c>.</summary>
    /// <param name="space">The local root ObjectSpace for the tenant in which the operation runs.</param>
    /// <param name="user">The user tracked by the supplied ObjectSpace.</param>
    /// <param name="roleName">The role name, matched exactly.</param>
    /// <param name="company">The company ID that scopes this assignment, or <see cref="Guid.Empty"/> for all companies the user may access.</param>
    /// <param name="cancellationToken">Cancels the administrative operation.</param>
    Task RemoveRoleAsync(ISpoObjectSpace space, SpoUser user, string roleName, Guid company, CancellationToken cancellationToken = default);

    /// <summary>Allows this user to access the specified company.</summary>
    /// <param name="space">The local root ObjectSpace for the tenant in which the operation runs.</param>
    /// <param name="user">The user tracked by the supplied ObjectSpace.</param>
    /// <param name="company">The company ID for the membership change.</param>
    void AllowCompany(ISpoObjectSpace space, SpoUser user, Guid company);

    /// <summary>Asynchronous form of <c>AllowCompany</c>.</summary>
    /// <param name="space">The local root ObjectSpace for the tenant in which the operation runs.</param>
    /// <param name="user">The user tracked by the supplied ObjectSpace.</param>
    /// <param name="company">The company ID for the membership change.</param>
    /// <param name="cancellationToken">Cancels the administrative operation.</param>
    Task AllowCompanyAsync(ISpoObjectSpace space, SpoUser user, Guid company, CancellationToken cancellationToken = default);

    /// <summary>Removes the user's access to the specified company if present.</summary>
    /// <param name="space">The local root ObjectSpace for the tenant in which the operation runs.</param>
    /// <param name="user">The user tracked by the supplied ObjectSpace.</param>
    /// <param name="company">The company ID for the membership change.</param>
    void RemoveCompany(ISpoObjectSpace space, SpoUser user, Guid company);

    /// <inheritdoc cref="RemoveCompany" path="/summary|/remarks|/returns|/exception"/>
    /// <param name="space">The local root ObjectSpace for the tenant in which the operation runs.</param>
    /// <param name="user">The user tracked by the supplied ObjectSpace.</param>
    /// <param name="company">The company ID for the membership change.</param>
    /// <param name="cancellationToken">Cancels the administrative operation.</param>
    Task RemoveCompanyAsync(ISpoObjectSpace space, SpoUser user, Guid company, CancellationToken cancellationToken = default);
}
