using System.Security.Claims;
using Frelis.SPO.Abstractions.ObjectSpace;

namespace Frelis.SPO.MiddleTier;

/// <summary>What the handler of a named server action gets besides its arguments (D-164, card P1.F26.11).</summary>
/// <remarks>
/// <para>Experimental (D-64). The handler runs inside one <c>ExecuteInTransactionAsync</c> block of <see cref="ObjectSpace"/>, the request's server
/// ObjectSpace under the caller's context (tenant, companies, roles, row filters and field grants), so it may lock rows with <c>GetForUpdate</c> and
/// write in the same transaction. What it wants saved it commits with <c>CommitChangesAsync</c> inside the block; changes it leaves uncommitted are not
/// saved. When the handler throws, the whole block rolls back and no marker is written.</para>
/// <para>It is valid only while the handler runs; do not keep it.</para>
/// </remarks>
public sealed class SpoActionContext
{
    internal SpoActionContext(ISpoObjectSpace objectSpace, SpoRemoteIdentity identity, ClaimsPrincipal user, string actionName, Guid requestId)
    {
        ObjectSpace = objectSpace;
        Identity = identity;
        User = user;
        ActionName = actionName;
        RequestId = requestId;
    }

    /// <summary>The request's server ObjectSpace, under the caller's context, with the action's transaction open.</summary>
    public ISpoObjectSpace ObjectSpace { get; }

    /// <summary>The caller's identity as <c>MapIdentity</c> built it.</summary>
    public SpoRemoteIdentity Identity { get; }

    /// <summary>The authenticated user of the request.</summary>
    public ClaimsPrincipal User { get; }

    /// <summary>The name the action was mapped with.</summary>
    public string ActionName { get; }

    /// <summary>The request ID (<c>Spo-Request</c>): a repeat with the same ID and body answers from the request log instead of running again.</summary>
    public Guid RequestId { get; }
}
