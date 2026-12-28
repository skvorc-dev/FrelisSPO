using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;

namespace Frelis.SPO.Security;

/// <summary>A role of one tenant: a named set of rules (table <c>spo_role</c>, D-89, card P1.F14.1).</summary>
/// <remarks>
/// <para>Experimental (D-64). Security data: a commit that changes a role tells the security-change sinks of the data layer (D-88). The
/// table exists with <c>UseSecurity</c> in both modes, built-in and external identity. The name is unique per tenant.</para>
/// <para>Roles defined in code are seeded into each tenant (<see cref="ISpoSecurity.SeedRolesAsync"/>); code wins: a role flagged as
/// code-defined cannot be changed or deleted through data (<see cref="SpoSecurityException.CodeRoleLocked"/>), only the seeder replaces it.
/// Every change of a role raises the tenant's security version in the same commit. A name that differs from another role's only by case is refused on every provider
/// (<see cref="SpoSecurityException.RoleNameCaseConflict"/>): the unique index follows the column's collation, which differs between providers, so the check does not leave it to the index.
/// Who may change a role is decided by the security-data check (card P1.F14.4): an administrative role or the named operation <c>security.manage</c>, and making a role administrative needs an administrative role.</para>
/// </remarks>
[SpoEntity("60aa6eec-0a8f-47a7-ba7f-c9d1f2908ab0", Table = "spo_role"), SpoSoftDelete(false), SpoSecurityRelevant]
[SpoIndex(nameof(Name), Unique = true)]
internal partial class SpoRole : SPOBaseObject
{
    /// <summary>The role's name, as the application's sign-in or code names it. At most 250 characters.</summary>
    [SpoField(1), SpoMaxLength(250)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    /// <summary>Whether the role holds every operation, field and named operation of its tenant.</summary>
    [SpoField(2)] public bool IsAdministrative { get => field; set => SetPropertyValue(nameof(IsAdministrative), ref field, value); }

    /// <summary>Whether the role is defined in code and seeded into the tenant, so that code wins over a data edit.</summary>
    [SpoField(3)] public bool IsCodeDefined { get => field; set => SetPropertyValue(nameof(IsCodeDefined), ref field, value); }

    /// <summary>The hash of the code definition of a code-defined role. For a role made as data: null, or a new marker for each change of its grants, so that such a change takes part in the concurrency check of the role row.</summary>
    [SpoField(4), SpoMaxLength(64), SpoSecretFieldExemption("Non-secret digest of the code-defined role configuration.")] public string? CodeHash { get => field; set => SetPropertyValue(nameof(CodeHash), ref field, value); }

    /// <inheritdoc />
    protected override void OnSaving(SpoSavingContext save)
    {
        ArgumentNullException.ThrowIfNull(save);
        if (!SecurityDataRules.Admits(save, this))
            return;
        RoleRules.CheckRole(save, this);
        SecurityVersions.Raise(save.Space, save.ExecutionContext);
    }

    /// <inheritdoc />
    protected override async ValueTask OnSavingAsync(SpoSavingContext save)
    {
        ArgumentNullException.ThrowIfNull(save);
        if (!await SecurityDataRules.AdmitsAsync(save, this).ConfigureAwait(false))
            return;
        RoleRules.CheckRole(save, this);
        await SecurityVersions.RaiseAsync(save.Space, save.ExecutionContext, save.CancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    protected override void OnSavingServer(SpoSavingContext save)
    {
        ArgumentNullException.ThrowIfNull(save);
        if (!SecurityDataRules.Admits(save, this))
            return;
        RoleRules.CheckNameCase(save, this);
        SecurityDataRules.OnSaving(save, this);
    }

    /// <inheritdoc />
    protected override async ValueTask OnSavingServerAsync(SpoSavingContext save)
    {
        ArgumentNullException.ThrowIfNull(save);
        if (!await SecurityDataRules.AdmitsAsync(save, this).ConfigureAwait(false))
            return;
        await RoleRules.CheckNameCaseAsync(save, this).ConfigureAwait(false);
        await SecurityDataRules.OnSavingAsync(save, this).ConfigureAwait(false);
    }

    /// <inheritdoc />
    protected override void OnDeleting(SpoDeletingContext delete)
    {
        ArgumentNullException.ThrowIfNull(delete);
        if (!SecurityDataRules.Admits(delete, this))
            return;
        RoleRules.CheckRoleDelete(delete, this);
        SecurityVersions.Raise(delete.Space, delete.ExecutionContext);
        SecurityDataRules.OnDeleting(delete, this);
    }

    /// <inheritdoc />
    protected override async ValueTask OnDeletingAsync(SpoDeletingContext delete)
    {
        ArgumentNullException.ThrowIfNull(delete);
        if (!await SecurityDataRules.AdmitsAsync(delete, this).ConfigureAwait(false))
            return;
        RoleRules.CheckRoleDelete(delete, this);
        await SecurityVersions.RaiseAsync(delete.Space, delete.ExecutionContext, delete.CancellationToken).ConfigureAwait(false);
        await SecurityDataRules.OnDeletingAsync(delete, this).ConfigureAwait(false);
    }
}
