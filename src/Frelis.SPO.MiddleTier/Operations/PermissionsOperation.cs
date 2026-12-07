using Microsoft.AspNetCore.Http;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Remote;
using Frelis.SPO.MiddleTier.Pipeline;

namespace Frelis.SPO.MiddleTier.Operations;

/// <summary>
/// Answers <c>POST {base}/v1/permissions</c> (D-178 (3), card P1.F14.16): the caller's own permissions on exposed classes, named operations, and
/// protected fields for the selected company. Never reveals unexposed classes, other users' data, role names, or rule criteria.
/// </summary>
internal sealed class PermissionsOperation(RemoteAllowlist allowlist, SpoModelDefinition definition)
{
    public void Register(RemoteOperations operations) => operations.Set(RemoteRoute.Permissions, HandleAsync);

    private async ValueTask<byte[]> HandleAsync(RemoteRequest request, CancellationToken cancellationToken)
    {
        SpoRemotePermissions snapshot;
        if (definition.Options.ContextAdmission is ISpoPermissionSnapshotProvider provider)
        {
            snapshot = await provider.GetPermissionsAsync(request.Context, allowlist.Exposed, cancellationToken).ConfigureAwait(false);
        }
        else if (definition.Options.ContextAdmission is not null)
        {
            // Fail closed: security is on, but the admission object cannot serve a verified snapshot.
            throw RemoteError.Of(StatusCodes.Status403Forbidden, SpoExecutionContextException.NotSealedCode);
        }
        else
        {
            snapshot = AllowlistOnly();
        }
        return SpoWireJson.Write(snapshot, SpoWireJsonContext.Default.SpoRemotePermissions);
    }

    private SpoRemotePermissions AllowlistOnly()
    {
        var entities = new List<SpoRemoteEntityPermissions>(allowlist.Exposed.Count);
        foreach (var (entityId, mask) in allowlist.Exposed)
        {
            var access = (SpoRemoteAccess)mask;
            entities.Add(new SpoRemoteEntityPermissions
            {
                Entity = entityId,
                Read = access.HasFlag(SpoRemoteAccess.Read) ? SpoRemoteGrant.AllRows : SpoRemoteGrant.Denied,
                Create = access.HasFlag(SpoRemoteAccess.Create) ? SpoRemoteGrant.AllRows : SpoRemoteGrant.Denied,
                Update = access.HasFlag(SpoRemoteAccess.Update) ? SpoRemoteGrant.AllRows : SpoRemoteGrant.Denied,
                Delete = access.HasFlag(SpoRemoteAccess.Delete) ? SpoRemoteGrant.AllRows : SpoRemoteGrant.Denied,
                Search = access.HasFlag(SpoRemoteAccess.Read) && access.HasFlag(SpoRemoteAccess.Search) ? SpoRemoteGrant.AllRows : SpoRemoteGrant.Denied,
                ProtectedFields = [],
            });
        }
        return new SpoRemotePermissions
        {
            SecurityVersion = 0,
            Administrative = false,
            Entities = entities,
            Operations = [],
        };
    }
}
