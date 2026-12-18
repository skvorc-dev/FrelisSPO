using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;

namespace Frelis.SPO.Security;

[SpoEntity("159198e2-696a-4b79-b032-bc40076b7164", Table = "spo_recovery_code"), SpoSoftDelete(false), SpoSecurityRelevant, SpoAudit(SpoAuditLevel.Basic)]
internal sealed partial class SpoRecoveryCode : SPOBaseObject
{
    [SpoField(1), SpoAssociation("SpoRecoveryCode-User")]
    public partial SpoUser User { get; set; }
    [SpoKeyOf(nameof(User))]
    public partial Guid UserId { get; }

    [SpoField(2), SpoAuditExclude, SpoExportExclude]
    public Guid KeyId { get => GetPropertyValue(nameof(KeyId), ref field); set => SetPropertyValue(nameof(KeyId), ref field, value); }

    [SpoField(3), SpoAuditExclude, SpoExportExclude, SpoSecret]
    public byte[] Digest { get => GetPropertyValue(nameof(Digest), ref field); set => SetPropertyValue(nameof(Digest), ref field, value); } = [];

    [SpoField(4)]
    public DateTime? UsedUtc { get => field; set => SetPropertyValue(nameof(UsedUtc), ref field, value); }
}
