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

    // Not versioned: the conditional bulk update that guards a use then leaves the version where the tracked row's own update expects it.
    [SpoField(4), SpoNotVersioned]
    public DateTime? UsedUtc { get => field; set => SetPropertyValue(nameof(UsedUtc), ref field, value); }

    // The typed event goes in the transaction of the change it records (rule of the sign-in layer): a failed event write rolls the change back.
    protected override void OnSavingServer(SpoSavingContext save) => Stage(save);

    protected override ValueTask OnSavingServerAsync(SpoSavingContext save)
    {
        Stage(save);
        return ValueTask.CompletedTask;
    }

    private void Stage(SpoSavingContext save)
    {
        ArgumentNullException.ThrowIfNull(save);
        if (User is not { } user)
            return;
        if (!save.IsNew)
        {
            if (UsedUtc is not null && save.Original<DateTime?>(nameof(UsedUtc)) is null)
                save.Space.Audit.StageSecurityEvent(SpoAuditKind.RecoveryCodeUsed, this, user);
            return;
        }
        // A regenerated set is one event: the first new row of the save is its trigger.
        if (save.Space.ModifiedObjects.OfType<SpoRecoveryCode>().First(code => save.Space.IsNewObject(code)) == this)
            save.Space.Audit.StageSecurityEvent(SpoAuditKind.RecoveryCodesRegenerated, this, user);
    }
}
