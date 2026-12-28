using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Security.Passwords;

namespace Frelis.SPO.Security;

/// <summary>A built-in user of one tenant (table <c>spo_user</c>, D-89, card P1.F14.1). The application extends it by inheritance.</summary>
/// <remarks>
/// <para>Experimental (D-64). Security data. The table exists only with <c>UseSecurity</c> in built-in mode; with
/// <c>ExternalIdentity()</c> the application's own sign-in names the user and there is no user table (D-149).</para>
/// <para>An application adds its own columns with a derived class that it lists in one of its modules and names in
/// <c>UserType&lt;T&gt;()</c>; the derived class's field numbers start at 1000, the numbers below are this class's (D-84, step F2b). The
/// columns come with the application's own migration stream.</para>
/// <para>The save keeps <see cref="NormalizedUserName"/> in step with <see cref="UserName"/> (a blank name is refused, <see cref="SpoSecurityException.NameBlank"/>),
/// gives a new user a stamp and gives a user a new <see cref="SecurityStamp"/> when <see cref="IsActive"/> changes; adding, changing or removing a company or
/// a role assignment of the user does the same from the assignment's own hook. A derived class that overrides <c>OnSaving</c> must call the base
/// method; the same holds for <c>OnSavingServer</c> and <c>OnDeleting</c>, which carry the check of who may change security data (card P1.F14.4).</para>
/// <para>The security package can store a password hash for the user and mark it for replacement.</para>
/// </remarks>
[SpoEntity("86140b7f-bab3-417c-b1c0-4ade3ce838ca", Table = "spo_user"), SpoSoftDelete(false), SpoSecurityRelevant]
[SpoIndex(nameof(NormalizedUserName), Unique = true)]
public partial class SpoUser : SPOBaseObject
{
    /// <summary>The name the user signs in with, as the application wrote it. At most 250 characters.</summary>
    [SpoField(1), SpoMaxLength(250)] public string UserName { get => field; set => SetPropertyValue(nameof(UserName), ref field, value); } = "";

    /// <summary>The name in its comparison form (Unicode form C, upper-cased with the invariant rules); unique per tenant. The save maintains it from <see cref="UserName"/>; do not set it.</summary>
    [SpoField(2), SpoMaxLength(250)] public string NormalizedUserName { get => field; protected internal set => SetPropertyValue(nameof(NormalizedUserName), ref field, value); } = "";

    /// <summary>The name shown to people, or null. At most 250 characters.</summary>
    [SpoField(3), SpoMaxLength(250)] public string? DisplayName { get => field; set => SetPropertyValue(nameof(DisplayName), ref field, value); }

    /// <summary>Whether the user may be given a context; false ends the user's access.</summary>
    [SpoField(4)] public bool IsActive { get => field; set => SetPropertyValue(nameof(IsActive), ref field, value); }

    /// <summary>A value that changes whenever something about the user's access changes, so a context issued earlier can be told stale.</summary>
    [SpoField(5), SpoExportExclude, SpoAuditExclude] public Guid SecurityStamp { get => GetPropertyValue(nameof(SecurityStamp), ref field); set => SetPropertyValue(nameof(SecurityStamp), ref field, value); }

    /// <summary>The stored, encoded credential. Reads require a system ObjectSpace.</summary>
    [SpoField(6), SpoMaxLength(120), SpoAuditExclude, SpoExportExclude]
    protected internal string? PasswordHash { get => GetPropertyValue(nameof(PasswordHash), ref field); set => SetPropertyValue(nameof(PasswordHash), ref field, value); }

    /// <summary>Whether the credential needs replacement. A null value means no replacement is required.</summary>
    [SpoField(7)]
    protected internal bool? MustChangePassword { get => field; set => SetPropertyValue(nameof(MustChangePassword), ref field, value); }

    /// <summary>Whether access was locked by a security administrator. Null means unlocked.</summary>
    [SpoField(8)]
    protected internal bool? IsLocked { get => GetPropertyValue(nameof(IsLocked), ref field); set => SetPropertyValue(nameof(IsLocked), ref field, value); }

    /// <summary>The comparison form of a user name: Unicode form C, then upper case with the invariant rules (D-89).</summary>
    /// <param name="userName">The name as the application wrote it.</param>
    /// <returns>The form the unique index of the table compares.</returns>
    internal static string Normalize(string userName) =>
        userName.Normalize(System.Text.NormalizationForm.FormC).ToUpperInvariant();

    /// <inheritdoc />
    protected override void OnSaving(SpoSavingContext save)
    {
        ArgumentNullException.ThrowIfNull(save);
        if (string.IsNullOrWhiteSpace(UserName))
            save.Reject(SpoSecurityException.NameBlank, Resources.SecurityMessages.NameBlank, nameof(UserName));
        else
            NormalizedUserName = Normalize(UserName);
        var credentialChanged = PrimaryFactors.ChangesCredential(save);
        var passwordChanged = credentialChanged && !PrimaryFactors.IsPreparedRehash(save.Space, this);
        var lockChanged = false;
        foreach (var changed in save.ChangedProperties)
            lockChanged |= changed == nameof(IsLocked);
        if (credentialChanged && !PasswordSettings.CheckCredential(save, this))
            return;

        if (save.IsNew)
        {
            if (SecurityStamp == Guid.Empty)
                SecurityStamp = SpoGuid.NewVersion7();
        }
        else
        {
            if (SecurityVersions.TryReadStamp(this, out var current) && current == Guid.Empty)
                SecurityStamp = SpoGuid.NewVersion7();
            if (passwordChanged || save.Original<bool>(nameof(IsActive)) != IsActive || lockChanged)
                SecurityVersions.TouchUser(save.Space, this);
        }
    }

    /// <inheritdoc />
    protected override void OnSavingServer(SpoSavingContext save)
    {
        ArgumentNullException.ThrowIfNull(save);
        if (!PrepareServerCredential(save))
            return;
        if (!SecurityDataRules.OnSaving(save, this))
            return;
        PrimaryFactors.CheckSaved(save, this, async: false).GetAwaiter().GetResult();
        StageAccessEvents(save);
    }

    /// <inheritdoc />
    protected override async ValueTask OnSavingServerAsync(SpoSavingContext save)
    {
        ArgumentNullException.ThrowIfNull(save);
        if (!PrepareServerCredential(save))
            return;
        if (!await SecurityDataRules.OnSavingAsync(save, this).ConfigureAwait(false))
            return;
        await PrimaryFactors.CheckSaved(save, this, async: true).ConfigureAwait(false);
        StageAccessEvents(save);
    }

    private void StageAccessEvents(SpoSavingContext save)
    {
        if (save.IsNew || save.Space.IsNested || save.Space.IsNonPersistent)
            return;
        var audit = save.Space.Audit;
        foreach (var name in save.ChangedProperties)
        {
            if (name == nameof(IsLocked) && (save.Original<bool?>(nameof(IsLocked)) == true) != (IsLocked == true))
                audit.StageSecurityEvent(IsLocked == true ? SpoAuditKind.UserLocked : SpoAuditKind.UserUnlocked, this);
            if (name == nameof(IsActive) && !IsActive && save.Original<bool>(nameof(IsActive)))
                audit.StageSecurityEvent(SpoAuditKind.UserDeactivated, this);
        }
    }

    private bool PrepareServerCredential(SpoSavingContext save)
    {
        if (!PrimaryFactors.ChangesCredential(save))
            return true;
        if (!PasswordSettings.CheckCredential(save, this))
            return false;
        if (!save.IsNew && !PrimaryFactors.IsPreparedRehash(save.Space, this))
            SecurityVersions.TouchUser(save.Space, this);
        return true;
    }

    /// <inheritdoc />
    protected override void OnDeleting(SpoDeletingContext delete)
    {
        if (SecurityDataRules.OnDeleting(delete, this))
            SecurityDataRules.DeleteSignInRowsAsync(delete.Space, this, false, default).AsTask().GetAwaiter().GetResult();
    }

    /// <inheritdoc />
    protected override async ValueTask OnDeletingAsync(SpoDeletingContext delete)
    {
        if (await SecurityDataRules.OnDeletingAsync(delete, this).ConfigureAwait(false))
            await SecurityDataRules.DeleteSignInRowsAsync(delete.Space, this, true, delete.CancellationToken).ConfigureAwait(false);
    }
}
