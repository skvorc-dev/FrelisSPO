using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;

namespace Frelis.SPO.Security;

internal enum LoginKind
{
    External = 1,
}

/// <summary>A login linked to a built-in user. The association and identity are fixed at creation.</summary>
[SpoEntity("ec65939f-7c5c-4767-8465-70bac6dbbf4b", Table = "spo_user_login"), SpoSoftDelete(false), SpoSecurityRelevant]
[SpoIndex(nameof(IdentityKey), Unique = true)]
internal sealed partial class SpoUserLogin : SPOBaseObject
{
    [SpoField(1), SpoAssociation("SpoUserLogin-User")]
    public partial SpoUser User { get; set; }
    [SpoKeyOf(nameof(User))]
    public partial Guid UserId { get; }

    [SpoField(2)]
    public LoginKind Kind { get => field; set => SetPropertyValue(nameof(Kind), ref field, value); }

    [SpoField(3), SpoMaxLength(128), SpoAuditExclude, SpoExportExclude, SpoSecret]
    public string Provider { get => GetPropertyValue(nameof(Provider), ref field); set => SetPropertyValue(nameof(Provider), ref field, value); } = "";

    [SpoField(4), SpoMaxLength(256), SpoAuditExclude, SpoExportExclude, SpoSecret]
    public string SubjectId { get => GetPropertyValue(nameof(SubjectId), ref field); set => SetPropertyValue(nameof(SubjectId), ref field, value); } = "";

    [SpoField(5), SpoMaxLength(64), SpoAuditExclude, SpoExportExclude]
    public string IdentityKey { get => GetPropertyValue(nameof(IdentityKey), ref field); set => SetPropertyValue(nameof(IdentityKey), ref field, value); } = "";

    protected override void OnSaving(SpoSavingContext save) =>
        CheckNew(save);

    protected override ValueTask OnSavingAsync(SpoSavingContext save)
    {
        CheckNew(save);
        return ValueTask.CompletedTask;
    }

    private void CheckNew(SpoSavingContext save)
    {
        if (!save.IsNew || UserId == Guid.Empty || Kind != LoginKind.External || !ExternalLoginKey.TryCreate(Provider, SubjectId, out var key)
            || !string.Equals(key, IdentityKey, StringComparison.Ordinal))
            save.Reject(SpoSecurityException.ExternalLoginInvalid, Resources.SecurityMessages.ExternalLoginInvalid);
        else
            SecurityVersions.TouchUser(save.Space, User);
    }

    protected override void OnSavingServer(SpoSavingContext save)
    {
        if (!SecurityDataRules.OnSaving(save, this))
            return;
        if (User is { } user)
        {
            PrimaryFactors.CheckLinked(save, user, async: false).GetAwaiter().GetResult();
            save.Space.Audit.StageSecurityEvent(SpoAuditKind.LoginAdded, this, user);
        }
    }

    protected override async ValueTask OnSavingServerAsync(SpoSavingContext save)
    {
        if (!await SecurityDataRules.OnSavingAsync(save, this).ConfigureAwait(false))
            return;
        if (User is { } user)
        {
            await PrimaryFactors.CheckLinked(save, user, async: true).ConfigureAwait(false);
            save.Space.Audit.StageSecurityEvent(SpoAuditKind.LoginAdded, this, user);
        }
    }

    protected override void OnDeleting(SpoDeletingContext delete)
    {
        if (!SecurityDataRules.Admits(delete, this))
            return;
        if (!SecurityDataRules.OnDeleting(delete, this))
            return;
        delete.Space.Load(this, login => login.User);
        if (User is { } user)
        {
            PrimaryFactors.CheckRemoval(delete, user, async: false).GetAwaiter().GetResult();
            SecurityVersions.TouchUser(delete.Space, user);
            if (!delete.Space.IsNested && !delete.Space.IsNonPersistent)
                delete.Space.Audit.StageSecurityEvent(SpoAuditKind.LoginRemoved, this, user);
        }
    }

    protected override async ValueTask OnDeletingAsync(SpoDeletingContext delete)
    {
        if (!await SecurityDataRules.AdmitsAsync(delete, this).ConfigureAwait(false))
            return;
        if (!await SecurityDataRules.OnDeletingAsync(delete, this).ConfigureAwait(false))
            return;
        await delete.Space.LoadAsync(this, login => login.User, delete.CancellationToken).ConfigureAwait(false);
        if (User is { } user)
        {
            await PrimaryFactors.CheckRemoval(delete, user, async: true).ConfigureAwait(false);
            SecurityVersions.TouchUser(delete.Space, user);
            if (!delete.Space.IsNested && !delete.Space.IsNonPersistent)
                delete.Space.Audit.StageSecurityEvent(SpoAuditKind.LoginRemoved, this, user);
        }
    }
}
