using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;

namespace Frelis.SPO.Security;

/// <summary>Administers the roles and field protections of a tenant in either identity mode.</summary>
/// <remarks>Requires a local root ObjectSpace and security management rights. The caller commits or rolls back staged changes.</remarks>
public interface ISpoRoleService
{
    /// <summary>Reads the roles of the ObjectSpace's tenant.</summary>
    /// <param name="space">The local root ObjectSpace for the tenant whose roles or field protections are being administered.</param>
    IReadOnlyList<SpoRoleData> GetRoles(ISpoObjectSpace space);

    /// <inheritdoc cref="GetRoles" path="/summary|/remarks|/returns|/exception"/>
    /// <param name="space">The local root ObjectSpace for the tenant whose roles or field protections are being administered.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    Task<IReadOnlyList<SpoRoleData>> GetRolesAsync(ISpoObjectSpace space, CancellationToken cancellationToken = default);

    /// <summary>Reads the role with the exact name, or returns null if it does not exist.</summary>
    /// <param name="space">The local root ObjectSpace for the tenant whose roles or field protections are being administered.</param>
    /// <param name="name">The role name, matched exactly.</param>
    SpoRoleData? GetRole(ISpoObjectSpace space, string name);

    /// <inheritdoc cref="GetRole" path="/summary|/remarks|/returns|/exception"/>
    /// <param name="space">The local root ObjectSpace for the tenant whose roles or field protections are being administered.</param>
    /// <param name="name">The role name, matched exactly.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    Task<SpoRoleData?> GetRoleAsync(ISpoObjectSpace space, string name, CancellationToken cancellationToken = default);

    /// <summary>Stages a new or changed data role and returns its key. Problem rows are preserved unless explicitly removed.</summary>
    /// <param name="space">The local root ObjectSpace for the tenant whose roles or field protections are being administered.</param>
    /// <param name="role">The role data to stage, including its rules, grants and implied roles.</param>
    /// <param name="removeProblems">True removes existing rule or grant rows that could not be read as valid role data.</param>
    Guid SaveRole(ISpoObjectSpace space, SpoRoleData role, bool removeProblems = false);

    /// <inheritdoc cref="SaveRole" path="/summary|/remarks|/returns|/exception"/>
    /// <param name="space">The local root ObjectSpace for the tenant whose roles or field protections are being administered.</param>
    /// <param name="role">The role data to stage, including its rules, grants and implied roles.</param>
    /// <param name="removeProblems">True removes existing rule or grant rows that could not be read as valid role data.</param>
    /// <param name="cancellationToken">Cancels the role administration call.</param>
    Task<Guid> SaveRoleAsync(ISpoObjectSpace space, SpoRoleData role, bool removeProblems = false, CancellationToken cancellationToken = default);

    /// <summary>Stages deletion of the role with the exact name, including its grants, implied edges and assignments.</summary>
    /// <param name="space">The local root ObjectSpace for the tenant whose roles or field protections are being administered.</param>
    /// <param name="name">The role name, matched exactly.</param>
    void DeleteRole(ISpoObjectSpace space, string name);

    /// <inheritdoc cref="DeleteRole" path="/summary|/remarks|/returns|/exception"/>
    /// <param name="space">The local root ObjectSpace for the tenant whose roles or field protections are being administered.</param>
    /// <param name="name">The role name, matched exactly.</param>
    /// <param name="cancellationToken">Cancels the role administration call.</param>
    Task DeleteRoleAsync(ISpoObjectSpace space, string name, CancellationToken cancellationToken = default);

    /// <summary>Reads the stored field protections of the ObjectSpace's tenant.</summary>
    /// <param name="space">The local root ObjectSpace for the tenant whose roles or field protections are being administered.</param>
    IReadOnlyList<SpoProtectedFieldInfo> GetProtectedFields(ISpoObjectSpace space);

    /// <inheritdoc cref="GetProtectedFields" path="/summary|/remarks|/returns|/exception"/>
    /// <param name="space">The local root ObjectSpace for the tenant whose roles or field protections are being administered.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    Task<IReadOnlyList<SpoProtectedFieldInfo>> GetProtectedFieldsAsync(ISpoObjectSpace space, CancellationToken cancellationToken = default);

    /// <summary>Stages adding or removing a stored field protection. It does not change protections declared in code.</summary>
    /// <param name="space">The local root ObjectSpace for the tenant whose roles or field protections are being administered.</param>
    /// <param name="entity">The ID of the entity that declares or inherits the field.</param>
    /// <param name="field">The model field name to protect or unprotect.</param>
    /// <param name="isProtected">True adds the stored protection. False removes it.</param>
    void SetFieldProtected(ISpoObjectSpace space, EntityId entity, string field, bool isProtected);

    /// <inheritdoc cref="SetFieldProtected" path="/summary|/remarks|/returns|/exception"/>
    /// <param name="space">The local root ObjectSpace for the tenant whose roles or field protections are being administered.</param>
    /// <param name="entity">The ID of the entity that declares or inherits the field.</param>
    /// <param name="field">The model field name to protect or unprotect.</param>
    /// <param name="isProtected">True adds the stored protection. False removes it.</param>
    /// <param name="cancellationToken">Cancels the role administration call.</param>
    Task SetFieldProtectedAsync(ISpoObjectSpace space, EntityId entity, string field, bool isProtected, CancellationToken cancellationToken = default);
}
