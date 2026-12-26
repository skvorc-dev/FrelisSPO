using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;

namespace Frelis.SPO.Security;

/// <summary>A company a built-in user may use (table <c>spo_user_company</c>, card P1.F14.1).</summary>
/// <remarks>
/// <para>Experimental (D-64). Security data, built-in mode only. Without company mode every company value is <see cref="Guid.Empty"/>
/// and any other value is rejected at save with <see cref="SpoSecurityException.CompanyWithoutCompanyMode"/>.</para>
/// <para>The check reads the execution context: a context without a current company belongs to a model without company mode, because
/// company mode needs one (D-88). The write gate of card P1.F14.4 replaces it with a check against the model itself.</para>
/// </remarks>
[SpoEntity("a71b0a29-bd6b-41c3-929c-be3ecf912dd7", Table = "spo_user_company"), SpoSoftDelete(false), SpoSecurityRelevant]
[SpoIndex(nameof(User), nameof(Company), Unique = true)]
internal partial class SpoUserCompany : SPOBaseObject
{
    /// <summary>The user.</summary>
    [SpoField(1), SpoAssociation("SpoUserCompany-User")] public partial SpoUser User { get; set; }

    /// <summary>The stored key of <see cref="User"/>.</summary>
    [SpoKeyOf(nameof(User))] public partial Guid UserId { get; }

    /// <summary>The company's key.</summary>
    [SpoField(2)] public Guid Company { get => field; set => SetPropertyValue(nameof(Company), ref field, value); }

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
        if (await SecurityDataRules.OnDeletingAsync(delete, this).ConfigureAwait(false))
            await SecurityVersions.TouchOriginalUserAsync(delete.Space, this, User, nameof(UserId), delete.CancellationToken).ConfigureAwait(false);
    }
}
