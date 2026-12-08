using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;

namespace Frelis.SPO.Security;

/// <summary>The security settings of one tenant: one row per tenant, or one row without tenant mode (table <c>spo_security_settings</c>, card P1.F14.1).</summary>
/// <remarks>
/// <para>Experimental (D-64). Security data. <see cref="Tenant"/> is the tenant the row belongs to, and <see cref="Guid.Empty"/> without
/// tenant mode; a unique index keeps it to one row per tenant value.</para>
/// <para>It has no setting of its own yet: the cards that add one (the sign-in cards after <c>0.1.0-alpha.5</c>) add its column by an
/// additive migration.</para>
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

    /// <inheritdoc />
    protected override void OnSaving(SpoSavingContext save)
    {
        ArgumentNullException.ThrowIfNull(save);
        RoleRules.CheckTenantRow(save, Tenant, nameof(Tenant));
        SecurityVersions.Raise(save.Space, save.ExecutionContext);
    }

    /// <inheritdoc />
    protected override async ValueTask OnSavingAsync(SpoSavingContext save)
    {
        ArgumentNullException.ThrowIfNull(save);
        RoleRules.CheckTenantRow(save, Tenant, nameof(Tenant));
        await SecurityVersions.RaiseAsync(save.Space, save.ExecutionContext, save.CancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    protected override void OnSavingServer(SpoSavingContext save) => SecurityDataRules.OnSaving(save, this);

    /// <inheritdoc />
    protected override ValueTask OnSavingServerAsync(SpoSavingContext save) => SecurityDataRules.OnSavingAsync(save, this);

    /// <inheritdoc />
    protected override void OnDeleting(SpoDeletingContext delete)
    {
        ArgumentNullException.ThrowIfNull(delete);
        SecurityVersions.Raise(delete.Space, delete.ExecutionContext);
        SecurityDataRules.OnDeleting(delete, this);
    }

    /// <inheritdoc />
    protected override async ValueTask OnDeletingAsync(SpoDeletingContext delete)
    {
        ArgumentNullException.ThrowIfNull(delete);
        await SecurityVersions.RaiseAsync(delete.Space, delete.ExecutionContext, delete.CancellationToken).ConfigureAwait(false);
        await SecurityDataRules.OnDeletingAsync(delete, this).ConfigureAwait(false);
    }
}
