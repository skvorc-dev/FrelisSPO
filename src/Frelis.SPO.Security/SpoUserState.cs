using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;

namespace Frelis.SPO.Security;

// Per-user sign-in state. The audit trail records outcomes, not the changing counter and timestamps.
[SpoEntity("2fab2752-3234-4a46-8896-d409e0bb81d6", Table = "spo_user_state"), SpoSoftDelete(false), SpoSecurityRelevant, SpoAudit(SpoAuditLevel.Basic)]
[SpoIndex(nameof(User), Unique = true)]
internal sealed partial class SpoUserState : SPOBaseObject
{
    [SpoField(1), SpoAssociation("SpoUserState-User")]
    public partial SpoUser User { get; set; }
    [SpoKeyOf(nameof(User))]
    public partial Guid UserId { get; }

    [SpoField(2)]
    public int FailedAttempts { get => field; set => SetPropertyValue(nameof(FailedAttempts), ref field, value); }

    [SpoField(3)]
    public DateTime? LockedUntilUtc { get => field; set => SetPropertyValue(nameof(LockedUntilUtc), ref field, value); }

    [SpoField(4)]
    public DateTime? LastSignInUtc { get => field; set => SetPropertyValue(nameof(LastSignInUtc), ref field, value); }
}
