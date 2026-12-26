using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Security.Resources;

namespace Frelis.SPO.Security;

/// <summary>What a role may do with a class of rows, with optional criteria (table <c>spo_access_rule</c>, card P1.F14.1).</summary>
/// <remarks>
/// <para>Experimental (D-64). Security data. A rule only grants; there are no deny rules, and no rule means nothing is allowed. <see cref="Operations"/> is a bit set of
/// <see cref="SpoOperations"/>; a rule on a base class applies to its derived classes. <see cref="Criteria"/> is the versioned JSON form of a filter: a rule whose criteria
/// do not parse, name an unknown field, type or context value, or exceed depth 32 or 256 nodes grants nothing and is listed by <see cref="ISpoSecurity.CheckRulesAsync"/>.</para>
/// <para>The rows of a role defined in code belong to the code (<see cref="SpoSecurityException.CodeRoleLocked"/>); a change raises the tenant's security version.
/// Who may change a rule is decided by the security-data check (card P1.F14.4); evaluating rules comes with cards P1.F14.5 to P1.F14.7.</para>
/// </remarks>
[SpoEntity("1e449008-33f7-430a-add5-de49487f349d", Table = "spo_access_rule"), SpoSoftDelete(false), SpoSecurityRelevant]
internal partial class SpoAccessRule : SPOBaseObject
{
    /// <summary>The role the rule belongs to.</summary>
    [SpoField(1), SpoAssociation("SpoAccessRule-Role")] public partial SpoRole Role { get; set; }

    /// <summary>The stored key of <see cref="Role"/>.</summary>
    [SpoKeyOf(nameof(Role))] public partial Guid RoleId { get; }

    /// <summary>The entity ID of the class the rule is about; a rule on a base class applies to its derived classes.</summary>
    [SpoField(2)] public Guid EntityId { get => field; set => SetPropertyValue(nameof(EntityId), ref field, value); }

    /// <summary>The operations the rule grants, as a bit set.</summary>
    [SpoField(3)] public int Operations { get => field; set => SetPropertyValue(nameof(Operations), ref field, value); }

    /// <summary>The criteria in the stored JSON form of a filter, or null for every row.</summary>
    [SpoField(4)] public string? Criteria { get => field; set => SetPropertyValue(nameof(Criteria), ref field, value); }

    /// <inheritdoc />
    protected override void OnSaving(SpoSavingContext save)
    {
        ArgumentNullException.ThrowIfNull(save);
        if (!SecurityDataRules.Admits(save, this))
            return;
        if (!RuleChecker.OperationsValid(Operations))
            save.Reject(SpoSecurityException.RuleOperationsInvalid, SecurityMessages.RuleOperationsRejected, nameof(Operations));
        if (!save.IsNew)
            save.Space.Load(this, e => e.Role);
        RuleRows.CheckOwner(save, this, Role, nameof(RoleId));
        RuleRows.CheckCriteria(save, EntityId, Criteria);
        RuleRows.CheckView(save, EntityId, Operations);
        SecurityVersions.Raise(save.Space, save.ExecutionContext);
    }

    /// <inheritdoc />
    protected override async ValueTask OnSavingAsync(SpoSavingContext save)
    {
        ArgumentNullException.ThrowIfNull(save);
        if (!await SecurityDataRules.AdmitsAsync(save, this).ConfigureAwait(false))
            return;
        if (!RuleChecker.OperationsValid(Operations))
            save.Reject(SpoSecurityException.RuleOperationsInvalid, SecurityMessages.RuleOperationsRejected, nameof(Operations));
        if (!save.IsNew)
            await save.Space.LoadAsync(this, e => e.Role, save.CancellationToken).ConfigureAwait(false);
        await RuleRows.CheckOwnerAsync(save, this, Role, nameof(RoleId)).ConfigureAwait(false);
        RuleRows.CheckCriteria(save, EntityId, Criteria);
        RuleRows.CheckView(save, EntityId, Operations);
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
