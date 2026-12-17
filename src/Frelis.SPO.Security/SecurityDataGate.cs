using Frelis.SPO.Abstractions.ObjectSpace;

namespace Frelis.SPO.Security;

/// <summary>
/// The package's own write gate (card P1.F14.4, D-89): it closes the one way into the security tables that the hooks of their classes cannot see, a bulk
/// update or delete (<c>ExecuteUpdate</c>, <c>ExecuteDelete</c>), and tells the commit that security data is the package's to judge.
/// </summary>
/// <remarks>
/// <para>The decision "who may change security data" for single rows is made by <see cref="SecurityDataRules"/> in the server and delete hooks of the security
/// classes, inside the commit's transaction and before any gate runs: the rule needs the roles of the tenant, which a gate (it must not call the ObjectSpace)
/// cannot read. This gate therefore allows single changes and refuses every bulk change of a security class for a context that is not a system
/// ObjectSpace (a system ObjectSpace does not ask this permission gate), because a bulk statement skips the hooks.</para>
/// <para>It is registered by <c>UseSecurity</c> ahead of the gates of later cards, so that a type grant is never asked for a change this gate would refuse.</para>
/// </remarks>
internal sealed class SecurityDataGate : ISpoWriteGate, ISpoBulkWriteGate
{
    internal const string BulkReason = "spo.security.bulk";

    private static readonly Guid UserId = SpoUser.SpoMetadata.Id.Value;

    private static readonly HashSet<Guid> SecurityIds =
        [.. SecurityStreams.RuleEntities().Concat(SecurityStreams.UserEntities()).Select(m => m.Id.Value)];

    /// <inheritdoc />
    public SpoGateResult Check(SpoChangeEntry change, ISpoExecutionContext context) => SpoGateResult.Allow;

    /// <inheritdoc />
    public SpoBulkGateResult CheckBulk(SpoBulkChange change, ISpoExecutionContext context)
    {
        ArgumentNullException.ThrowIfNull(change);
        var type = change.Type;
        return SecurityIds.Contains(type.Id.Value) || type.Hierarchy?.ParentId.Value == UserId
            ? SpoBulkGateResult.Deny(BulkReason)
            : SpoBulkGateResult.Allow;
    }
}
