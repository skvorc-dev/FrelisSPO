using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;

namespace Frelis.SPO.Security;

/// <summary>An edge of the implied-role graph: holding <see cref="Role"/> also holds <see cref="ImpliedRole"/> (table <c>spo_role_implies</c>, card P1.F14.1).</summary>
/// <remarks>
/// <para>Experimental (D-64). Security data. An edge appears once. A role never implies itself, and an edge that would close a cycle is refused
/// (<see cref="SpoSecurityException.RoleCycle"/>): the check runs on the server inside the commit's transaction after the tenant's version row is
/// locked, so two concurrent edges that together form a cycle cannot both be written. The graph the check reads holds the edges of the table with
/// this commit's own changes on top. The edges of a code-defined role belong to the code.</para>
/// <para>Every change of an edge raises the tenant's security version in the same commit.</para>
/// </remarks>
[SpoEntity("fbee39c7-8cec-4833-bbcf-2a33d3c889fb", Table = "spo_role_implies"), SpoSoftDelete(false), SpoSecurityRelevant]
[SpoIndex(nameof(Role), nameof(ImpliedRole), Unique = true)]
internal partial class SpoRoleImplies : SPOBaseObject
{
    /// <summary>The role that holds the other one.</summary>
    [SpoField(1), SpoAssociation("SpoRoleImplies-Role")] public partial SpoRole Role { get; set; }

    /// <summary>The stored key of <see cref="Role"/>.</summary>
    [SpoKeyOf(nameof(Role))] public partial Guid RoleId { get; }

    /// <summary>The role that comes with <see cref="Role"/>.</summary>
    [SpoField(2), SpoAssociation("SpoRoleImplies-ImpliedRole")] public partial SpoRole ImpliedRole { get; set; }

    /// <summary>The stored key of <see cref="ImpliedRole"/>.</summary>
    [SpoKeyOf(nameof(ImpliedRole))] public partial Guid ImpliedRoleId { get; }

    /// <inheritdoc />
    protected override void OnSaving(SpoSavingContext save)
    {
        ArgumentNullException.ThrowIfNull(save);
        if (!SecurityDataRules.Admits(save, this))
            return;
        if (!save.IsNew)
        {
            save.Space.Load(this, e => e.Role);
            save.Space.Load(this, e => e.ImpliedRole);
        }
        RoleRules.CheckEdge(save, this);
        SecurityVersions.Raise(save.Space, save.ExecutionContext);
    }

    /// <inheritdoc />
    protected override async ValueTask OnSavingAsync(SpoSavingContext save)
    {
        ArgumentNullException.ThrowIfNull(save);
        if (!await SecurityDataRules.AdmitsAsync(save, this).ConfigureAwait(false))
            return;
        if (!save.IsNew)
        {
            await save.Space.LoadAsync(this, e => e.Role, save.CancellationToken).ConfigureAwait(false);
            await save.Space.LoadAsync(this, e => e.ImpliedRole, save.CancellationToken).ConfigureAwait(false);
        }
        RoleRules.CheckEdge(save, this);
        await SecurityVersions.RaiseAsync(save.Space, save.ExecutionContext, save.CancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    protected override void OnSavingServer(SpoSavingContext save)
    {
        ArgumentNullException.ThrowIfNull(save);
        if (!SecurityDataRules.Admits(save, this))
            return;
        // The version row is locked by now (SpoSecurityVersion asks for it), so this read sees every edge a concurrent commit wrote.
        // Card P1.F14.6b: read without the context's own filters, like every read the package judges a context by.
        RoleGraph graph;
        using (PackageReads.Elevate(save.Space))
            graph = RoleGraph.Overlay(RoleGraph.Load(save.Space), save.Space);
        RoleRules.CheckEdgeRepoint(save, this);
        Check(save, graph);
        SecurityDataRules.OnSaving(save, this);
    }

    /// <inheritdoc />
    protected override async ValueTask OnSavingServerAsync(SpoSavingContext save)
    {
        ArgumentNullException.ThrowIfNull(save);
        if (!await SecurityDataRules.AdmitsAsync(save, this).ConfigureAwait(false))
            return;
        RoleGraph graph;
        using (PackageReads.Elevate(save.Space))
            graph = RoleGraph.Overlay(await RoleGraph.LoadAsync(save.Space, save.CancellationToken).ConfigureAwait(false), save.Space);
        RoleRules.CheckEdgeRepoint(save, this);
        Check(save, graph);
        await SecurityDataRules.OnSavingAsync(save, this).ConfigureAwait(false);
    }

    private void Check(SpoSavingContext save, RoleGraph graph)
    {
        if (Role is { } from && ImpliedRole is { } to && !ReferenceEquals(from, to) && graph.ClosesCycle(from.Id, to.Id))
            save.Reject(SpoSecurityException.RoleCycle, Resources.SecurityMessages.RoleCycle, nameof(ImpliedRole));
    }

    /// <inheritdoc />
    protected override void OnDeleting(SpoDeletingContext delete)
    {
        ArgumentNullException.ThrowIfNull(delete);
        if (!SecurityDataRules.Admits(delete, this))
            return;
        delete.Space.Load(this, e => e.Role);
        delete.Space.Load(this, e => e.ImpliedRole);
        RoleRules.CheckEdgeDelete(delete, this);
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
        await delete.Space.LoadAsync(this, e => e.ImpliedRole, delete.CancellationToken).ConfigureAwait(false);
        await RoleRules.CheckEdgeDeleteAsync(delete, this).ConfigureAwait(false);
        await SecurityVersions.RaiseAsync(delete.Space, delete.ExecutionContext, delete.CancellationToken).ConfigureAwait(false);
        await SecurityDataRules.OnDeletingAsync(delete, this).ConfigureAwait(false);
    }
}
