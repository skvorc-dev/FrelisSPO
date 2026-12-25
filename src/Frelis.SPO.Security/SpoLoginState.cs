using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;

namespace Frelis.SPO.Security;

[SpoEntity("549c8687-f040-4c8b-9f31-c1b89fb425e4", Table = "spo_login_state"), SpoSoftDelete(false), SpoSecurityRelevant, SpoAudit(SpoAuditLevel.Basic)]
[SpoIndex(nameof(User), Unique = true)]
internal sealed partial class SpoLoginState : SPOBaseObject
{
    [SpoField(1), SpoAssociation("SpoLoginState-User")]
    public partial SpoUser User { get; set; }
    [SpoKeyOf(nameof(User))]
    public partial Guid UserId { get; }

    [SpoField(2), SpoAuditExclude, SpoExportExclude]
    public Guid KeyId { get => GetPropertyValue(nameof(KeyId), ref field); set => SetPropertyValue(nameof(KeyId), ref field, value); }

    [SpoField(3), SpoAuditExclude, SpoExportExclude]
    public byte[] EncryptedSecret { get => GetPropertyValue(nameof(EncryptedSecret), ref field); set => SetPropertyValue(nameof(EncryptedSecret), ref field, value); } = [];

    [SpoField(4)]
    public DateTime EnrollmentExpiresUtc { get => field; set => SetPropertyValue(nameof(EnrollmentExpiresUtc), ref field, value); }

    [SpoField(5)]
    public DateTime? ConfirmedUtc { get => field; set => SetPropertyValue(nameof(ConfirmedUtc), ref field, value); }

    [SpoField(6)]
    public long? LastAcceptedStep { get => field; set => SetPropertyValue(nameof(LastAcceptedStep), ref field, value); }

    [SpoField(7), SpoAuditExclude, SpoExportExclude]
    public Guid EnrollmentStamp { get => GetPropertyValue(nameof(EnrollmentStamp), ref field); set => SetPropertyValue(nameof(EnrollmentStamp), ref field, value); }

    protected override void OnDeleting(SpoDeletingContext delete)
    {
        if (!SecurityDataRules.Admits(delete, this) || !SecurityDataRules.OnDeleting(delete, this))
            return;
        delete.Space.Load(this, state => state.User);
        if (User is { } user)
        {
            SecurityVersions.TouchUser(delete.Space, user);
            if (!delete.Space.IsNested && !delete.Space.IsNonPersistent)
                delete.Space.Audit.StageSecurityEvent(SpoAuditKind.SecondFactorReset, this, user);
        }
    }

    protected override async ValueTask OnDeletingAsync(SpoDeletingContext delete)
    {
        if (!await SecurityDataRules.AdmitsAsync(delete, this).ConfigureAwait(false)
            || !await SecurityDataRules.OnDeletingAsync(delete, this).ConfigureAwait(false))
            return;
        await delete.Space.LoadAsync(this, state => state.User, delete.CancellationToken).ConfigureAwait(false);
        if (User is { } user)
        {
            SecurityVersions.TouchUser(delete.Space, user);
            if (!delete.Space.IsNested && !delete.Space.IsNonPersistent)
                delete.Space.Audit.StageSecurityEvent(SpoAuditKind.SecondFactorReset, this, user);
        }
    }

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
        if (ConfirmedUtc is not null && User is { } user && (save.IsNew || save.Original<DateTime?>(nameof(ConfirmedUtc)) is null))
            save.Space.Audit.StageSecurityEvent(SpoAuditKind.MfaEnrolled, this, user);
    }
}
