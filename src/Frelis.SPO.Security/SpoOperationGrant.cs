using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Security.Resources;

namespace Frelis.SPO.Security;

/// <summary>The grant of a named operation, such as <c>invoices.post</c>, to a role (table <c>spo_operation_grant</c>, card P1.F14.1).</summary>
/// <remarks>
/// <para>Experimental (D-64). Security data. The name has at most 128 characters from <c>a-z 0-9 . _ -</c> (<see cref="SpoSecurityException.OperationNameInvalid"/> otherwise); the name
/// <c>security.manage</c> lets a role change security data, and granting it needs an administrative role.</para>
/// <para>The rows of a role defined in code belong to the code; a change raises the tenant's security version.</para>
/// </remarks>
[SpoEntity("4f4ca85d-aee1-49e3-a8de-4b9050a7cde6", Table = "spo_operation_grant"), SpoSoftDelete(false), SpoSecurityRelevant]
[SpoIndex(nameof(Role), nameof(Operation), Unique = true)]
internal partial class SpoOperationGrant : SPOBaseObject
{
    /// <summary>The role that holds the operation.</summary>
    [SpoField(1), SpoAssociation("SpoOperationGrant-Role")] public partial SpoRole Role { get; set; }

    /// <summary>The stored key of <see cref="Role"/>.</summary>
    [SpoKeyOf(nameof(Role))] public partial Guid RoleId { get; }

    /// <summary>The name of the operation.</summary>
    [SpoField(2), SpoMaxLength(128)] public string Operation { get => field; set => SetPropertyValue(nameof(Operation), ref field, value); } = "";

    /// <inheritdoc />
    protected override void OnSaving(SpoSavingContext save)
    {
        ArgumentNullException.ThrowIfNull(save);
        if (!SecurityDataRules.Admits(save, this))
            return;
        if (!OperationNames.IsValid(Operation))
            save.Reject(SpoSecurityException.OperationNameInvalid, SecurityMessages.OperationGrantNameInvalid, nameof(Operation));
        if (!save.IsNew)
            save.Space.Load(this, e => e.Role);
        RuleRows.CheckOwner(save, this, Role, nameof(RoleId));
        SecurityVersions.Raise(save.Space, save.ExecutionContext);
    }

    /// <inheritdoc />
    protected override async ValueTask OnSavingAsync(SpoSavingContext save)
    {
        ArgumentNullException.ThrowIfNull(save);
        if (!await SecurityDataRules.AdmitsAsync(save, this).ConfigureAwait(false))
            return;
        if (!OperationNames.IsValid(Operation))
            save.Reject(SpoSecurityException.OperationNameInvalid, SecurityMessages.OperationGrantNameInvalid, nameof(Operation));
        if (!save.IsNew)
            await save.Space.LoadAsync(this, e => e.Role, save.CancellationToken).ConfigureAwait(false);
        await RuleRows.CheckOwnerAsync(save, this, Role, nameof(RoleId)).ConfigureAwait(false);
        await SecurityVersions.RaiseAsync(save.Space, save.ExecutionContext, save.CancellationToken).ConfigureAwait(false);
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
        delete.Space.Load(this, e => e.Role);
        RuleRows.CheckOwnerDelete(delete, this, Role, nameof(RoleId));
        SecurityVersions.Raise(delete.Space, delete.ExecutionContext);
        SecurityDataRules.OnDeleting(delete, this);
    }

    /// <inheritdoc />
    protected override async ValueTask OnDeletingAsync(SpoDeletingContext delete)
    {
        ArgumentNullException.ThrowIfNull(delete);
        if (!await SecurityDataRules.AdmitsAsync(delete, this).ConfigureAwait(false))
            return;
        await delete.Space.LoadAsync(this, e => e.Role, delete.CancellationToken).ConfigureAwait(false);
        await RuleRows.CheckOwnerDeleteAsync(delete, this, Role, nameof(RoleId)).ConfigureAwait(false);
        await SecurityVersions.RaiseAsync(delete.Space, delete.ExecutionContext, delete.CancellationToken).ConfigureAwait(false);
        await SecurityDataRules.OnDeletingAsync(delete, this).ConfigureAwait(false);
    }
}
