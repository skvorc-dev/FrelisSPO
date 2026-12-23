using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Security.Passwords;
using Frelis.SPO.Security.Resources;

namespace Frelis.SPO.Security;

/// <summary>The security settings of one tenant: one row per tenant, or one row without tenant mode (table <c>spo_security_settings</c>, card P1.F14.1).</summary>
/// <remarks>
/// <para>Experimental (D-64). Security data. <see cref="Tenant"/> is the tenant the row belongs to, and <see cref="Guid.Empty"/> without
/// tenant mode; a unique index keeps it to one row per tenant value.</para>
/// <para>Password policy settings inherit the model's policy where unset. The tenant can only strengthen the model's rules.</para>
/// <para>The row's <see cref="Tenant"/> must be the tenant of the execution context (<see cref="SpoSecurityException.TenantMismatch"/>), and a change
/// of the row raises the tenant's security version in the same commit.</para>
/// </remarks>
[SpoIndex(nameof(Tenant), Unique = true)]
[SpoEntity("3d31fed0-b814-4d63-8bac-c13566a8d8b5", Table = "spo_security_settings"), SpoSoftDelete(false), SpoSecurityRelevant]
internal partial class SpoSecuritySettings : SPOBaseObject
{
    /// <summary>The tenant's key, or <see cref="Guid.Empty"/> without tenant mode.</summary>
    /// <remarks>Checked at save: it equals the tenant of the execution context and never changes.</remarks>
    [SpoField(1)] public Guid Tenant { get => field; set => SetPropertyValue(nameof(Tenant), ref field, value); }

    [SpoField(2)] public int? PasswordMinimumLength { get => field; set => SetPropertyValue(nameof(PasswordMinimumLength), ref field, value); }

    [SpoField(3)] public int? PasswordMaximumLength { get => field; set => SetPropertyValue(nameof(PasswordMaximumLength), ref field, value); }

    [SpoField(4)] public bool? PasswordRequireUppercase { get => field; set => SetPropertyValue(nameof(PasswordRequireUppercase), ref field, value); }

    [SpoField(5)] public bool? PasswordRequireLowercase { get => field; set => SetPropertyValue(nameof(PasswordRequireLowercase), ref field, value); }

    [SpoField(6)] public bool? PasswordRequireDigit { get => field; set => SetPropertyValue(nameof(PasswordRequireDigit), ref field, value); }

    [SpoField(7)] public bool? PasswordRequireSymbol { get => field; set => SetPropertyValue(nameof(PasswordRequireSymbol), ref field, value); }

    [SpoField(8)] public SpoMfaRequirement? MfaRequirement { get => field; set => SetPropertyValue(nameof(MfaRequirement), ref field, value); }

    [SpoField(9)] public bool? ExternalLoginSatisfiesMfa { get => field; set => SetPropertyValue(nameof(ExternalLoginSatisfiesMfa), ref field, value); }

    private bool CheckMfa(SpoSavingContext save)
    {
        if (PasswordSettings.RealmOf(save.Space) is not { } realm)
            return true;
        var configured = MfaRequirement ?? realm.MfaRequirement;
        if (!Enum.IsDefined(configured) || configured < realm.MfaRequirement
            || (ExternalLoginSatisfiesMfa == true && realm.ExternalMfaMode == SpoExternalLoginMfa.Never)
            || (realm.IsExternal && (MfaRequirement is not null || ExternalLoginSatisfiesMfa is not null)))
        {
            save.Reject(SpoSecurityException.MfaConfigurationInvalid, SecurityMessages.MfaConfigurationInvalid);
            return false;
        }
        if (configured != SpoMfaRequirement.Off && save.Space is not Frelis.SPO.Core.ObjectSpace.SpoObjectSpace { TenantKeyChain: not null })
        {
            save.Reject(SpoSecurityException.MfaKeysRequired, SecurityMessages.MfaKeysRequired);
            return false;
        }
        return true;
    }

    private bool CheckPasswordPolicy(SpoSavingContext save)
    {
        var floor = PasswordSettings.RealmOf(save.Space)?.PasswordPolicy ?? SpoPasswordPolicy.Default;
        if (PasswordSettings.Apply(floor, this) is not null)
            return true;
        save.Reject(SpoSecurityException.PasswordPolicyBelowFloor, SecurityMessages.PasswordPolicyBelowFloor, null);
        return false;
    }

    /// <inheritdoc />
    protected override void OnSaving(SpoSavingContext save)
    {
        ArgumentNullException.ThrowIfNull(save);
        if (!SecurityDataRules.Admits(save, this))
            return;
        RoleRules.CheckTenantRow(save, Tenant, nameof(Tenant));
        if (CheckPasswordPolicy(save) & CheckMfa(save))
            SecurityVersions.Raise(save.Space, save.ExecutionContext);
    }

    /// <inheritdoc />
    protected override async ValueTask OnSavingAsync(SpoSavingContext save)
    {
        ArgumentNullException.ThrowIfNull(save);
        if (!await SecurityDataRules.AdmitsAsync(save, this).ConfigureAwait(false))
            return;
        RoleRules.CheckTenantRow(save, Tenant, nameof(Tenant));
        if (CheckPasswordPolicy(save) & CheckMfa(save))
            await SecurityVersions.RaiseAsync(save.Space, save.ExecutionContext, save.CancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    protected override void OnSavingServer(SpoSavingContext save)
    {
        SecurityDataRules.OnSaving(save, this);
        save.Space.Audit.StageSecurityEvent(SpoAuditKind.SettingsChanged, this);
    }

    /// <inheritdoc />
    protected override async ValueTask OnSavingServerAsync(SpoSavingContext save)
    {
        await SecurityDataRules.OnSavingAsync(save, this).ConfigureAwait(false);
        save.Space.Audit.StageSecurityEvent(SpoAuditKind.SettingsChanged, this);
    }

    /// <inheritdoc />
    protected override void OnDeleting(SpoDeletingContext delete)
    {
        ArgumentNullException.ThrowIfNull(delete);
        if (!SecurityDataRules.Admits(delete, this))
            return;
        SecurityVersions.Raise(delete.Space, delete.ExecutionContext);
        SecurityDataRules.OnDeleting(delete, this);
        if (!delete.Space.IsNested && !delete.Space.IsNonPersistent)
            delete.Space.Audit.StageSecurityEvent(SpoAuditKind.SettingsChanged, this);
    }

    /// <inheritdoc />
    protected override async ValueTask OnDeletingAsync(SpoDeletingContext delete)
    {
        ArgumentNullException.ThrowIfNull(delete);
        if (!await SecurityDataRules.AdmitsAsync(delete, this).ConfigureAwait(false))
            return;
        await SecurityVersions.RaiseAsync(delete.Space, delete.ExecutionContext, delete.CancellationToken).ConfigureAwait(false);
        await SecurityDataRules.OnDeletingAsync(delete, this).ConfigureAwait(false);
        if (!delete.Space.IsNested && !delete.Space.IsNonPersistent)
            delete.Space.Audit.StageSecurityEvent(SpoAuditKind.SettingsChanged, this);
    }
}
