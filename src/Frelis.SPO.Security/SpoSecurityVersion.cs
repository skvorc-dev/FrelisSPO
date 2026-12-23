using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;

namespace Frelis.SPO.Security;

/// <summary>The security version of one tenant, raised whenever roles, implied roles or settings change (table <c>spo_security_version</c>, card P1.F14.1).</summary>
/// <remarks>
/// Experimental (D-64). Security data. One row per tenant: <see cref="Tenant"/> is the tenant's key, <see cref="Guid.Empty"/> without tenant
/// mode, and a unique index keeps it to one row per value. A cache of compiled permissions is valid for the version it was made at
/// (card P1.F14.5).
/// The row is made by the first change of a role, an implied role or the settings of the tenant (or by the role seeder), and its <see cref="Tenant"/> must be
/// the tenant of the execution context (<see cref="SpoSecurityException.TenantMismatch"/>). A commit that writes it locks its row first, on the server,
/// so every change of the role graph of a tenant is serialized.
/// </remarks>
[SpoIndex(nameof(Tenant), Unique = true)]
[SpoEntity("c92796e5-0dec-4fb8-8de2-ea789a0e6d48", Table = "spo_security_version"), SpoSoftDelete(false), SpoSecurityRelevant]
internal partial class SpoSecurityVersion : SPOBaseObject
{
    /// <summary>The tenant's key, or <see cref="Guid.Empty"/> without tenant mode.</summary>
    [SpoField(1)] public Guid Tenant { get => field; set => SetPropertyValue(nameof(Tenant), ref field, value); }

    /// <summary>The counter; it only grows.</summary>
    [SpoField(2)] public long Counter { get => field; set => SetPropertyValue(nameof(Counter), ref field, value); }

    /// <inheritdoc />
    protected override void OnSaving(SpoSavingContext save)
    {
        ArgumentNullException.ThrowIfNull(save);
        if (SecurityDataRules.Admits(save, this))
            CheckRow(save);
    }

    private void CheckRow(SpoSavingContext save)
    {
        RoleRules.CheckTenantRow(save, Tenant, nameof(Tenant));
        if (save.IsNew)
        {
            if (Counter < 1)
                save.Reject(SpoSecurityException.SecurityVersionInvalid, Resources.SecurityMessages.SecurityVersionInvalid, nameof(Counter));
        }
        else if (Counter < save.Original<long>(nameof(Counter)))
            save.Reject(SpoSecurityException.SecurityVersionInvalid, Resources.SecurityMessages.SecurityVersionInvalid, nameof(Counter));
    }

    /// <inheritdoc />
    protected override async ValueTask OnSavingAsync(SpoSavingContext save)
    {
        ArgumentNullException.ThrowIfNull(save);
        if (await SecurityDataRules.AdmitsAsync(save, this).ConfigureAwait(false))
            CheckRow(save);
    }

    /// <summary>Asks the commit for the row lock; the checks that need the lock are in the hooks of the rows that raise the version. Changing the row directly is security data too.</summary>
    /// <inheritdoc />
    [SpoHook(SpoHookSide.Server, Lock = SpoLockMode.Exclusive)]
    protected override void OnSavingServer(SpoSavingContext save) => SecurityDataRules.OnSaving(save, this);

    /// <inheritdoc />
    protected override async ValueTask OnSavingServerAsync(SpoSavingContext save) => await SecurityDataRules.OnSavingAsync(save, this).ConfigureAwait(false);

    /// <inheritdoc />
    protected override void OnDeleting(SpoDeletingContext delete)
    {
        ArgumentNullException.ThrowIfNull(delete);
        if (!SecurityDataRules.Admits(delete, this))
            return;
        delete.Reject(SpoSecurityException.SecurityVersionInvalid, Resources.SecurityMessages.SecurityVersionInvalid);
        SecurityDataRules.OnDeleting(delete, this);
    }

    /// <inheritdoc />
    protected override async ValueTask OnDeletingAsync(SpoDeletingContext delete)
    {
        ArgumentNullException.ThrowIfNull(delete);
        if (!await SecurityDataRules.AdmitsAsync(delete, this).ConfigureAwait(false))
            return;
        delete.Reject(SpoSecurityException.SecurityVersionInvalid, Resources.SecurityMessages.SecurityVersionInvalid);
        await SecurityDataRules.OnDeletingAsync(delete, this).ConfigureAwait(false);
    }
}
