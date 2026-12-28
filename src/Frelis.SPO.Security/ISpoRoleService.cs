using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;

namespace Frelis.SPO.Security;

/// <summary>Administers the roles and field protections of a tenant in either identity mode.</summary>
/// <remarks>Requires a local root ObjectSpace and security management rights. The caller commits or rolls back staged changes.</remarks>
public interface ISpoRoleService
{
    /// <summary>Reads the roles of the ObjectSpace's tenant.</summary>
    IReadOnlyList<SpoRoleData> GetRoles(ISpoObjectSpace space);

    /// <inheritdoc cref="GetRoles"/>
    Task<IReadOnlyList<SpoRoleData>> GetRolesAsync(ISpoObjectSpace space, CancellationToken cancellationToken = default);

    /// <summary>Reads the role with the exact name, or returns null if it does not exist.</summary>
    SpoRoleData? GetRole(ISpoObjectSpace space, string name);

    /// <inheritdoc cref="GetRole"/>
    Task<SpoRoleData?> GetRoleAsync(ISpoObjectSpace space, string name, CancellationToken cancellationToken = default);

    /// <summary>Stages a new or changed data role and returns its key. Problem rows are preserved unless explicitly removed.</summary>
    Guid SaveRole(ISpoObjectSpace space, SpoRoleData role, bool removeProblems = false);

    /// <inheritdoc cref="SaveRole"/>
    Task<Guid> SaveRoleAsync(ISpoObjectSpace space, SpoRoleData role, bool removeProblems = false, CancellationToken cancellationToken = default);

    /// <summary>Stages deletion of the role with the exact name, including its grants, implied edges and assignments.</summary>
    void DeleteRole(ISpoObjectSpace space, string name);

    /// <inheritdoc cref="DeleteRole"/>
    Task DeleteRoleAsync(ISpoObjectSpace space, string name, CancellationToken cancellationToken = default);

    /// <summary>Reads the stored field protections of the ObjectSpace's tenant.</summary>
    IReadOnlyList<SpoProtectedFieldInfo> GetProtectedFields(ISpoObjectSpace space);

    /// <inheritdoc cref="GetProtectedFields"/>
    Task<IReadOnlyList<SpoProtectedFieldInfo>> GetProtectedFieldsAsync(ISpoObjectSpace space, CancellationToken cancellationToken = default);

    /// <summary>Stages adding or removing a stored field protection. It does not change protections declared in code.</summary>
    void SetFieldProtected(ISpoObjectSpace space, EntityId entity, string field, bool isProtected);

    /// <inheritdoc cref="SetFieldProtected"/>
    Task SetFieldProtectedAsync(ISpoObjectSpace space, EntityId entity, string field, bool isProtected, CancellationToken cancellationToken = default);
}
