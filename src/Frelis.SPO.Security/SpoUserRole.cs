using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;

namespace Frelis.SPO.Security;

/// <summary>A role given to a built-in user for one company (table <c>spo_user_role</c>, card P1.F14.1).</summary>
/// <remarks>
/// <para>Experimental (D-64). Security data, built-in mode only. <see cref="Company"/> is <see cref="Guid.Empty"/> for every company the
/// user may use. Without company mode it is always <see cref="Guid.Empty"/>; any other value is rejected at save with
/// <see cref="SpoSecurityException.CompanyWithoutCompanyMode"/> (see <see cref="SpoUserCompany"/> for how the check works).</para>
/// </remarks>
[SpoEntity("2f7c9a14-5b3e-4d68-9e10-7a4c1d8b6e32", Table = "spo_user_role"), SpoSoftDelete(false), SpoSecurityRelevant]
[SpoIndex(nameof(User), nameof(Role), nameof(Company), Unique = true)]
internal partial class SpoUserRole : SPOBaseObject
{
    /// <summary>The user.</summary>
    [SpoField(1), SpoAssociation("SpoUserRole-User")] public partial SpoUser User { get; set; }

    /// <summary>The stored key of <see cref="User"/>.</summary>
    [SpoKeyOf(nameof(User))] public partial Guid UserId { get; }

    /// <summary>The role.</summary>
    [SpoField(2), SpoAssociation("SpoUserRole-Role")] public partial SpoRole Role { get; set; }

    /// <summary>The stored key of <see cref="Role"/>.</summary>
    [SpoKeyOf(nameof(Role))] public partial Guid RoleId { get; }

    /// <summary>The company's key, or <see cref="Guid.Empty"/> for every company the user may use.</summary>
    [SpoField(3)] public Guid Company { get => field; set => SetPropertyValue(nameof(Company), ref field, value); }

    /// <inheritdoc />
    protected override void OnSaving(SpoSavingContext save)
    {
        ArgumentNullException.ThrowIfNull(save);
        if (!SecurityDataRules.Admits(save, this))
            return;
        CompanyRule.Check(save, Company);
        if (!save.IsNew)
        {
            save.Space.Load(this, r => r.User);
            save.Space.Load(this, r => r.Role);
            CheckUserUnchanged(save);
        }
        SecurityVersions.TouchUser(save.Space, User);
    }

    /// <inheritdoc />
    protected override async ValueTask OnSavingAsync(SpoSavingContext save)
    {
        ArgumentNullException.ThrowIfNull(save);
        if (!await SecurityDataRules.AdmitsAsync(save, this).ConfigureAwait(false))
            return;
        CompanyRule.Check(save, Company);
        if (!save.IsNew)
        {
            await save.Space.LoadAsync(this, r => r.User, save.CancellationToken).ConfigureAwait(false);
            await save.Space.LoadAsync(this, r => r.Role, save.CancellationToken).ConfigureAwait(false);
            CheckUserUnchanged(save);
        }
        SecurityVersions.TouchUser(save.Space, User);
    }

    private void CheckUserUnchanged(SpoSavingContext save)
    {
        var origUser = save.Space.GetOriginalValue(this, nameof(UserId)) is Guid id ? id : Guid.Empty;
        if (origUser != Guid.Empty && origUser != (User?.Id ?? UserId))
            save.Reject(SpoSecurityException.AssignmentUserImmutable, Resources.SecurityMessages.AssignmentUserImmutable, nameof(User));
    }

    /// <inheritdoc />
    protected override void OnSavingServer(SpoSavingContext save) => SecurityDataRules.OnSaving(save, this);

    /// <inheritdoc />
    protected override async ValueTask OnSavingServerAsync(SpoSavingContext save) => await SecurityDataRules.OnSavingAsync(save, this).ConfigureAwait(false);

    /// <inheritdoc />
    protected override void OnDeleting(SpoDeletingContext delete)
    {
        ArgumentNullException.ThrowIfNull(delete);
        if (!SecurityDataRules.Admits(delete, this))
            return;
        delete.Space.Load(this, r => r.User);
        delete.Space.Load(this, r => r.Role);
        if (SecurityDataRules.OnDeleting(delete, this))
            SecurityVersions.TouchOriginalUser(delete.Space, this, User, nameof(UserId));
    }

    /// <inheritdoc />
    protected override async ValueTask OnDeletingAsync(SpoDeletingContext delete)
    {
        ArgumentNullException.ThrowIfNull(delete);
        if (!await SecurityDataRules.AdmitsAsync(delete, this).ConfigureAwait(false))
            return;
        await delete.Space.LoadAsync(this, r => r.User, delete.CancellationToken).ConfigureAwait(false);
        await delete.Space.LoadAsync(this, r => r.Role, delete.CancellationToken).ConfigureAwait(false);
        if (await SecurityDataRules.OnDeletingAsync(delete, this).ConfigureAwait(false))
            await SecurityVersions.TouchOriginalUserAsync(delete.Space, this, User, nameof(UserId), delete.CancellationToken).ConfigureAwait(false);
    }
}
