using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Security.Resources;

namespace Frelis.SPO.Security;

/// <summary>A field that a type grant alone does not cover (table <c>spo_protected_field</c>, card P1.F14.1).</summary>
/// <remarks>
/// <para>Experimental (D-64). Security data. A protected field needs a member grant of its own (<see cref="SpoMemberGrant"/>); a confidential field is protected without a row.
/// It belongs to no role, so a role defined in code does not own it: the code's protections (<see cref="SpoSecurityOptions.ProtectField{T}"/>) are added by the seeder and never removed by it.
/// A row that names a field its class does not have protects nothing and is listed by <see cref="ISpoSecurity.CheckRulesAsync"/>. A change raises the tenant's security version.</para>
/// </remarks>
[SpoEntity("bc723213-b0ae-4b0b-b901-62c248f83ad2", Table = "spo_protected_field"), SpoSoftDelete(false), SpoSecurityRelevant]
[SpoIndex(nameof(EntityId), nameof(FieldNumber), Unique = true)]
internal partial class SpoProtectedField : SPOBaseObject
{
    /// <summary>The entity ID of the class that declares the field.</summary>
    [SpoField(1)] public Guid EntityId { get => field; set => SetPropertyValue(nameof(EntityId), ref field, value); }

    /// <summary>The number of the field in its class (D-37), never its name.</summary>
    [SpoField(2)] public int FieldNumber { get => field; set => SetPropertyValue(nameof(FieldNumber), ref field, value); }

    /// <inheritdoc />
    protected override void OnSaving(SpoSavingContext save)
    {
        ArgumentNullException.ThrowIfNull(save);
        // Before the version row is raised, so the refusal names this row and not that one.
        if (!SecurityDataRules.Admits(save, this))
            return;
        SecurityVersions.Raise(save.Space, save.ExecutionContext);
    }

    /// <inheritdoc />
    protected override async ValueTask OnSavingAsync(SpoSavingContext save)
    {
        ArgumentNullException.ThrowIfNull(save);
        // Before the version row is raised, so the refusal names this row and not that one.
        if (!await SecurityDataRules.AdmitsAsync(save, this).ConfigureAwait(false))
            return;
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
        SecurityVersions.Raise(delete.Space, delete.ExecutionContext);
        SecurityDataRules.OnDeleting(delete, this);
    }

    /// <inheritdoc />
    protected override async ValueTask OnDeletingAsync(SpoDeletingContext delete)
    {
        ArgumentNullException.ThrowIfNull(delete);
        if (!await SecurityDataRules.AdmitsAsync(delete, this).ConfigureAwait(false))
            return;
        await SecurityVersions.RaiseAsync(delete.Space, delete.ExecutionContext, delete.CancellationToken).ConfigureAwait(false);
        await SecurityDataRules.OnDeletingAsync(delete, this).ConfigureAwait(false);
    }
}
