using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Security.Resources;

namespace Frelis.SPO.Security;

/// <summary>The grant of a role to read or write one protected field (table <c>spo_member_grant</c>, card P1.F14.1).</summary>
/// <remarks>
/// <para>Experimental (D-64). Security data. It carries no criteria: it is a grant for the whole type. <see cref="Operations"/> is read, write or both (<see cref="SpoOperations"/>).
/// It matters only for a field that is protected (<see cref="SpoProtectedField"/>, or confidential). A grant that names a field its class does not have grants nothing and
/// is listed by <see cref="ISpoSecurity.CheckRulesAsync"/>.</para>
/// <para>The rows of a role defined in code belong to the code; a change raises the tenant's security version.</para>
/// </remarks>
[SpoEntity("20968dfe-0828-4d23-80ac-d8e51fa3491e", Table = "spo_member_grant"), SpoSoftDelete(false), SpoSecurityRelevant]
[SpoIndex(nameof(Role), nameof(EntityId), nameof(FieldNumber), Unique = true)]
internal partial class SpoMemberGrant : SPOBaseObject
{
    /// <summary>The role that holds the grant.</summary>
    [SpoField(1), SpoAssociation("SpoMemberGrant-Role")] public partial SpoRole Role { get; set; }

    /// <summary>The stored key of <see cref="Role"/>.</summary>
    [SpoKeyOf(nameof(Role))] public partial Guid RoleId { get; }

    /// <summary>The entity ID of the class that declares the field.</summary>
    [SpoField(2)] public Guid EntityId { get => field; set => SetPropertyValue(nameof(EntityId), ref field, value); }

    /// <summary>The number of the field in its class (D-37).</summary>
    [SpoField(3)] public int FieldNumber { get => field; set => SetPropertyValue(nameof(FieldNumber), ref field, value); }

    /// <summary>What the grant allows, as a bit set of read and write.</summary>
    [SpoField(4)] public int Operations { get => field; set => SetPropertyValue(nameof(Operations), ref field, value); }

    /// <inheritdoc />
    protected override void OnSaving(SpoSavingContext save)
    {
        ArgumentNullException.ThrowIfNull(save);
        if (!SecurityDataRules.Admits(save, this))
            return;
        if (!RuleChecker.MemberOperationsValid(Operations))
            save.Reject(SpoSecurityException.RuleOperationsInvalid, SecurityMessages.RuleOperationsRejected, nameof(Operations));
        if (!save.IsNew)
            save.Space.Load(this, e => e.Role);
        RuleRows.CheckOwner(save, this, Role, nameof(RoleId));
        RuleRows.CheckView(save, EntityId, null);
        SecurityVersions.Raise(save.Space, save.ExecutionContext);
    }

    /// <inheritdoc />
    protected override async ValueTask OnSavingAsync(SpoSavingContext save)
    {
        ArgumentNullException.ThrowIfNull(save);
        if (!await SecurityDataRules.AdmitsAsync(save, this).ConfigureAwait(false))
            return;
        if (!RuleChecker.MemberOperationsValid(Operations))
            save.Reject(SpoSecurityException.RuleOperationsInvalid, SecurityMessages.RuleOperationsRejected, nameof(Operations));
        if (!save.IsNew)
            await save.Space.LoadAsync(this, e => e.Role, save.CancellationToken).ConfigureAwait(false);
        await RuleRows.CheckOwnerAsync(save, this, Role, nameof(RoleId)).ConfigureAwait(false);
        RuleRows.CheckView(save, EntityId, null);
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
