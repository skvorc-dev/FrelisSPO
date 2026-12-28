using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Security.Resources;

namespace Frelis.SPO.Security;

/// <summary>The roles a sealed context holds once the tenant's data is read (card P1.F14.3): the closure over the implied roles, resolved from names or assignments.</summary>
/// <param name="RoleIds">The keys of every role held, implied ones included.</param>
/// <param name="Names">Their names.</param>
/// <param name="HoldsAdministrative">Whether any role held is administrative.</param>
/// <param name="UnknownNames">Names the context supplied that match no role of the tenant (external mode only); they grant nothing.</param>
internal sealed record ResolvedRoles(IReadOnlySet<Guid> RoleIds, IReadOnlySet<string> Names, bool HoldsAdministrative, IReadOnlyList<string> UnknownNames);

/// <summary>One stored role assignment of a built-in user: the role key and the company it is held in (<see cref="Guid.Empty"/> = tenant-wide).</summary>
internal sealed record UserRoleAssignment(Guid RoleId, Guid Company);

/// <summary>
/// Turns what a sealed context carries into the roles it holds (card P1.F14.3, D-89, D-149). External identity: each role name is matched
/// <b>ordinally</b> to a role of the tenant, a data role or a seeded code role; a name that matches none grants nothing and is traced by its name, never an
/// error. Built-in users: the user's assignments for the company (the empty company counts for every company). Both then follow the implied roles.
/// </summary>
/// <remarks>The supplied roles apply to every allowed company of the context: an external identity has no per-company assignments.</remarks>
internal sealed class RoleResolver(SecurityRealm realm, ISpoObjectSpaceFactory factory, ISpoTrace? trace)
{
    private const string Reason = "security roles";
    private const int MaxTracedNameLength = 250;

    internal async Task<ResolvedRoles> ResolveAsync(SpoSecurityContext context, Guid? companyId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!realm.Admits(context))
            throw SpoSecurityException.ContextDenied();
        var scope = context.TenantId is { } tenant ? SpoTenantScope.ForTenant(tenant) : default;
        await using var space = factory.CreateSystemObjectSpace(Reason, scope);
        var resolved = await ResolveInAsync(space, context, companyId, cancellationToken).ConfigureAwait(false);
        foreach (var name in resolved.UnknownNames)
            TraceUnknown(trace, name);
        return resolved;
    }

    /// <summary>The roles a context holds, read through <paramref name="space"/>: an external identity's names matched ordinally, or a built-in user's assignments for the company, then the implied closure.</summary>
    internal static async Task<ResolvedRoles> ResolveInAsync(ISpoObjectSpace space, SpoSecurityContext context, Guid? companyId, CancellationToken cancellationToken)
    {
        var roles = await space.Query<SpoRole>().Select(r => new RoleRow(r.Id, r.Name, r.IsAdministrative)).ToListAsync(cancellationToken).ConfigureAwait(false);
        var edges = await RoleGraph.LoadAsync(space, cancellationToken).ConfigureAwait(false);
        var assigned = context.Handle.Realm.IsExternal
            ? []
            : await AssignedAsync(space, context, companyId ?? context.CurrentCompanyId, cancellationToken).ConfigureAwait(false);
        return Combine(roles, edges, context, assigned, companyId ?? context.CurrentCompanyId);
    }

    /// <summary>The synchronous form of <see cref="ResolveInAsync"/>, for the hooks of a sync commit.</summary>
    internal static ResolvedRoles ResolveIn(ISpoObjectSpace space, SpoSecurityContext context, Guid? companyId)
    {
        var roles = space.Query<SpoRole>().Select(r => new RoleRow(r.Id, r.Name, r.IsAdministrative)).ToList();
        var edges = RoleGraph.Load(space);
        var assigned = context.Handle.Realm.IsExternal ? [] : Assigned(space, context, companyId ?? context.CurrentCompanyId);
        return Combine(roles, edges, context, assigned, companyId ?? context.CurrentCompanyId);
    }

    internal static ResolvedRoles Combine(List<RoleRow> roles, List<RoleEdge> edges, SpoSecurityContext context, List<Guid> assigned, Guid? company)
    {
        var unknown = new List<string>();
        List<Guid> start;
        if (context.Handle.Realm.IsExternal)
        {
            var byName = roles.ToDictionary(r => r.Name, StringComparer.Ordinal);
            start = [];
            foreach (var name in context.Handle.ExternalRolesFor(company).Order(StringComparer.Ordinal))
                if (byName.TryGetValue(name, out var role))
                    start.Add(role.Id);
                else
                    unknown.Add(name);
        }
        else
            start = assigned;
        var held = new RoleGraph(edges).Closure(start);
        var heldRows = roles.Where(r => held.Contains(r.Id)).ToList();
        return new ResolvedRoles(heldRows.Select(r => r.Id).ToHashSet(), heldRows.Select(r => r.Name).ToHashSet(StringComparer.Ordinal),
            heldRows.Any(r => r.IsAdministrative), unknown);
    }

    internal static async Task<List<Guid>> AssignedAsync(ISpoObjectSpace space, SpoSecurityContext context, Guid? company, CancellationToken cancellationToken)
    {
        if (context.UserKey is not { } user)
            return [];
        var current = company ?? Guid.Empty;
        // The empty company is every company the user may use, so it counts whichever company is asked for.
        return await space.Query<SpoUserRole>().Where(a => a.User.Id == user && (a.Company == Guid.Empty || a.Company == current))
            .Select(a => a.Role.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    internal static List<Guid> Assigned(ISpoObjectSpace space, SpoSecurityContext context, Guid? company)
    {
        if (context.UserKey is not { } user)
            return [];
        var current = company ?? Guid.Empty;
        return [.. space.Query<SpoUserRole>().Where(a => a.User.Id == user && (a.Company == Guid.Empty || a.Company == current)).Select(a => a.Role.Id)];
    }

    /// <summary>All stored role assignments of a built-in user across companies, so callers checking several target companies query once (D-182).</summary>
    internal static async Task<List<UserRoleAssignment>> AssignedAllAsync(ISpoObjectSpace space, SpoSecurityContext context, CancellationToken cancellationToken)
    {
        if (context.UserKey is not { } user)
            return [];
        return await space.Query<SpoUserRole>().Where(a => a.User.Id == user)
            .Select(a => new UserRoleAssignment(a.Role.Id, a.Company)).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The synchronous form of <see cref="AssignedAllAsync"/>.</summary>
    internal static List<UserRoleAssignment> AssignedAll(ISpoObjectSpace space, SpoSecurityContext context)
    {
        if (context.UserKey is not { } user)
            return [];
        return [.. space.Query<SpoUserRole>().Where(a => a.User.Id == user).Select(a => new UserRoleAssignment(a.Role.Id, a.Company))];
    }

    /// <summary>The role keys held for <paramref name="company"/>: tenant-wide assignments (<see cref="Guid.Empty"/>) always count; company-scoped assignments count only for their own company (D-182).</summary>
    internal static List<Guid> ForCompany(IEnumerable<UserRoleAssignment> assigned, Guid? company)
    {
        var target = company ?? Guid.Empty;
        return [.. assigned.Where(a => a.Company == Guid.Empty || a.Company == target).Select(a => a.RoleId)];
    }

    // The name goes into logs: control characters are removed so it cannot forge a line, and it is cut short. A trace that throws changes nothing.
    internal static void TraceUnknown(ISpoTrace? trace, string name)
    {
        if (trace is not { } sink)
            return;
        var clean = string.Concat(name.Where(static c => !char.IsControl(c)));
        if (clean.Length > MaxTracedNameLength)
            clean = clean[..MaxTracedNameLength];
        try
        {
            if (sink.IsActive)
                sink.Message(SpoTraceEvent.SecurityRoleUnknown, SecurityMessages.TraceRoleUnknown(clean));
        }
#pragma warning disable CA1031 // a trace never changes what a call returns (see ISpoTrace)
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }
}
