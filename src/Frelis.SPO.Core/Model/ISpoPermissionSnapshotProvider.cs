using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Remote;

namespace Frelis.SPO.Core.Model;

/// <summary>
/// Internal seam implemented by the security realm so the middle tier can answer <c>/v1/permissions</c> and stamp the tenant's security version
/// header without taking a reference to the security package (D-178 (3), card P1.F14.16).
/// </summary>
internal interface ISpoPermissionSnapshotProvider
{
    /// <summary>
    /// Computes the caller's permission snapshot for the given exposed classes and access masks (matching <c>SpoRemoteAccess</c> bits:
    /// 1 = Read, 2 = Create, 4 = Update, 8 = Delete, 16 = Search). Refuses a context not sealed by this realm with <c>SPO1295</c>.
    /// </summary>
    ValueTask<SpoRemotePermissions> GetPermissionsAsync(ISpoExecutionContext context, IReadOnlyList<(Guid EntityId, int AccessMask)> exposed,
        CancellationToken cancellationToken);

    /// <summary>
    /// The latest security version this process has observed for <paramref name="context"/>'s tenant, or null when none has been observed yet.
    /// Never hits the database; used to stamp the <c>Spo-Security-Version</c> response header on every middle-tier answer.
    /// </summary>
    long? ObservedSecurityVersion(ISpoExecutionContext context);
}
