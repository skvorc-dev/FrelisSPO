using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Security.Resources;

namespace Frelis.SPO.Security;

/// <summary>
/// Who may change security data (card P1.F14.4, D-89): the check every security class runs in its server hook and its delete hook, before any type grant
/// of the write gate of card P1.F14.7 is asked. A change needs an administrative role or the named operation <c>security.manage</c>; assigning or implying an
/// administrative role (directly or through other roles), making a role administrative, granting <c>security.manage</c> and assigning or implying a role
/// that carries it (directly or through other roles) need an administrative role.
/// </summary>
/// <remarks>
/// <para>A system ObjectSpace passes (onboarding, the seeder; audited as in step F10). A context the security service did not seal is refused: fail closed.
/// The roles are read through the commit's own ObjectSpace inside its transaction, so the answer is the one of the data the commit writes into; no cache
/// is involved (card P1.F14.5 brings the compiled set and re-checks inside the commit).</para>
/// <para>What it reads is the stored state of the actor's roles, never the changes of the commit itself: a commit cannot give itself the right it needs.</para>
/// <para><b>Order.</b> A hook that rejects on, loads or compares with stored data asks <see cref="Admits(SpoSavingContext, SPOLiteObject)"/> first, so a caller
/// without the right gets <see cref="SpoSecurityException.SecurityDataDenied"/> alone, whatever the data is. That early question only refuses: the server and
/// delete hooks still decide with <see cref="OnSaving"/> and <see cref="OnDeleting"/>.</para>
/// </remarks>
internal static class SecurityDataRules
{
    private enum Verdict
    {
        Allowed,
        NeedsManage,
        NeedsAdministrator,
    }

    private sealed record Facts(List<RoleRow> Roles, List<RoleEdge> Edges, List<UserRoleAssignment> Assigned, List<OperationGrantRow> Operations,
        List<Guid> TargetUserRoles);

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ISpoObjectSpace, HashSet<SPOLiteObject>> Verified = new();

    // The actor's facts once per hook context (one per commit and phase), for the early question only.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, Facts> Asked = new();

    /// <summary>
    /// Whether the caller may change <paramref name="target"/> at all, asked before a check that reads or compares stored data; rejects with
    /// <see cref="SpoSecurityException.SecurityDataDenied"/> if not. It marks nothing as verified.
    /// </summary>
    internal static bool Admits(SpoSavingContext save, SPOLiteObject target)
    {
        if (!Asks(save.Space, save.ExecutionContext))
            return true;
        if (!Asked.TryGetValue(save, out var facts))
            Asked.Add(save, facts = Load(save.Space, save.ExecutionContext, null));
        return Admit(save, target, facts);
    }

    /// <inheritdoc cref="Admits(SpoSavingContext, SPOLiteObject)"/>
    internal static async ValueTask<bool> AdmitsAsync(SpoSavingContext save, SPOLiteObject target)
    {
        if (!Asks(save.Space, save.ExecutionContext))
            return true;
        if (!Asked.TryGetValue(save, out var facts))
            Asked.Add(save, facts = await LoadAsync(save.Space, save.ExecutionContext, null, save.CancellationToken).ConfigureAwait(false));
        return Admit(save, target, facts);
    }

    /// <inheritdoc cref="Admits(SpoSavingContext, SPOLiteObject)"/>
    internal static bool Admits(SpoDeletingContext delete, SPOLiteObject target)
    {
        if (!Asks(delete.Space, delete.ExecutionContext))
            return true;
        if (!Asked.TryGetValue(delete, out var facts))
            Asked.Add(delete, facts = Load(delete.Space, delete.ExecutionContext, null));
        return Admit(delete, target, facts);
    }

    /// <inheritdoc cref="Admits(SpoSavingContext, SPOLiteObject)"/>
    internal static async ValueTask<bool> AdmitsAsync(SpoDeletingContext delete, SPOLiteObject target)
    {
        if (!Asks(delete.Space, delete.ExecutionContext))
            return true;
        if (!Asked.TryGetValue(delete, out var facts))
            Asked.Add(delete, facts = await LoadAsync(delete.Space, delete.ExecutionContext, null, delete.CancellationToken).ConfigureAwait(false));
        return Admit(delete, target, facts);
    }

    // A remote client's ObjectSpace holds no security tables to ask: its server runs the hooks again.
    private static bool Asks(ISpoObjectSpace space, ISpoExecutionContext context) =>
        Applies(context) && space is not Frelis.SPO.Core.ObjectSpace.SpoObjectSpace { IsRemote: true };

    private static bool Admit(SpoSavingContext save, SPOLiteObject target, Facts facts)
    {
        if (MayManage(save.ExecutionContext, TargetCompanies(save.Space, target), facts, out _))
            return true;
        Report(save, Verdict.NeedsManage);
        return false;
    }

    private static bool Admit(SpoDeletingContext delete, SPOLiteObject target, Facts facts)
    {
        if (MayManage(delete.ExecutionContext, TargetCompanies(delete.Space, target), facts, out _))
            return true;
        Report(delete, Verdict.NeedsManage);
        return false;
    }

    // Returns false only when the caller may not manage this row: the hook then runs no further check.
    internal static bool OnSaving(SpoSavingContext save, SPOLiteObject target)
    {
        if (!Applies(save.ExecutionContext))
            return true;
        if (target is SpoUser user && !save.IsNew && SecurityVersions.ConsumeStampOnlyTouch(save, user)
            && HasAllowedLinkChangeAsync(save.Space, save.ExecutionContext, user, async: false, save.CancellationToken).GetAwaiter().GetResult()) // Safe: completes synchronously with async: false
        {
            MarkVerified(save.Space, target);
            return true;
        }
        var facts = Load(save.Space, save.ExecutionContext, target);
        var verdict = Decide(save.Space, save.ExecutionContext, target, isDeleting: false, facts);
        if (verdict == Verdict.Allowed)
            MarkVerified(save.Space, target);
        Report(save, verdict);
        return verdict != Verdict.NeedsManage;
    }

    internal static async ValueTask<bool> OnSavingAsync(SpoSavingContext save, SPOLiteObject target)
    {
        if (!Applies(save.ExecutionContext))
            return true;
        if (target is SpoUser user && !save.IsNew && SecurityVersions.ConsumeStampOnlyTouch(save, user)
            && await HasAllowedLinkChangeAsync(save.Space, save.ExecutionContext, user, async: true, save.CancellationToken).ConfigureAwait(false))
        {
            MarkVerified(save.Space, target);
            return true;
        }
        var facts = await LoadAsync(save.Space, save.ExecutionContext, target, save.CancellationToken).ConfigureAwait(false);
        var verdict = Decide(save.Space, save.ExecutionContext, target, isDeleting: false, facts);
        if (verdict == Verdict.Allowed)
            MarkVerified(save.Space, target);
        Report(save, verdict);
        return verdict != Verdict.NeedsManage;
    }

    // A new stamp needs no right of its own only as the effect of another change of the user in the same commit that the caller may make. A stamp
    // left over from a refused commit has no such change and is decided like any change of the user.
    private static async ValueTask<bool> HasAllowedLinkChangeAsync(ISpoObjectSpace space, ISpoExecutionContext context, SpoUser user, bool async, CancellationToken cancellationToken)
    {
        foreach (var link in space.ModifiedObjects.Where(o => o is SpoUserRole or SpoUserCompany or SpoUserLogin or SpoPasskey or SpoLoginState).ToList())
        {
            if (TargetUser(space, link) != user.Id)
                continue;
            var facts = async ? await LoadAsync(space, context, link, cancellationToken).ConfigureAwait(false) : Load(space, context, link);
            if (Decide(space, context, link, isDeleting: space.IsObjectToDelete(link), facts) == Verdict.Allowed)
                return true;
        }
        return false;
    }

    // Returns whether the deletion stands: a denied one must not go on to stage dependent deletions.
    internal static bool OnDeleting(SpoDeletingContext delete, SPOLiteObject target)
    {
        if (!Applies(delete.ExecutionContext))
            return true;
        var facts = Load(delete.Space, delete.ExecutionContext, target);
        var verdict = Decide(delete.Space, delete.ExecutionContext, target, isDeleting: true, facts);
        if (verdict == Verdict.Allowed)
            MarkVerified(delete.Space, target);
        Report(delete, verdict);
        return verdict == Verdict.Allowed;
    }

    internal static async ValueTask<bool> OnDeletingAsync(SpoDeletingContext delete, SPOLiteObject target)
    {
        if (!Applies(delete.ExecutionContext))
            return true;
        var facts = await LoadAsync(delete.Space, delete.ExecutionContext, target, delete.CancellationToken).ConfigureAwait(false);
        var verdict = Decide(delete.Space, delete.ExecutionContext, target, isDeleting: true, facts);
        if (verdict == Verdict.Allowed)
            MarkVerified(delete.Space, target);
        Report(delete, verdict);
        return verdict == Verdict.Allowed;
    }

    // The sign-in state and the continuations of a user belong to the user and no administrator sees them: they go in the same commit,
    // so the reference guard still stops a delete that other, application rows refer to.
    internal static async ValueTask DeleteSignInRowsAsync(ISpoObjectSpace space, SpoUser user, bool async, CancellationToken cancellationToken)
    {
        var userId = user.Id;
        List<SpoUserState> states;
        List<SpoSecurityChallenge> challenges;
        using (PackageReads.ElevateRows(space))
        {
            states = await RuleData.ListAsync(space.Query<SpoUserState>().Where(row => row.UserId == userId), async, cancellationToken).ConfigureAwait(false);
            challenges = await RuleData.ListAsync(space.Query<SpoSecurityChallenge>().Where(row => row.UserId == userId), async, cancellationToken).ConfigureAwait(false);
        }
        // Only the user's own rows and only here: the caller was verified for deleting the user, so the write gate takes these rows as verified
        // (the same mark the hooks of the other security classes set). A caller's direct write to this state has no such mark and stays denied.
        foreach (var row in states)
            if (!space.IsObjectToDelete(row))
            {
                MarkCleanup(space, row, SpoUserState.SpoMetadata);
                space.Delete(row);
            }
        foreach (var row in challenges)
            if (!space.IsObjectToDelete(row))
            {
                MarkCleanup(space, row, SpoSecurityChallenge.SpoMetadata);
                space.Delete(row);
            }
    }

    // Deletion staging runs before the transaction. Re-evaluate the authorized rows after the commit has pinned the tenant's version.
    internal static async ValueTask RecheckDeletionsAsync(ISpoObjectSpace space, bool async, CancellationToken cancellationToken)
    {
        if (!Applies(space.Context) || !Verified.TryGetValue(space, out var verified))
            return;
        foreach (var target in space.ModifiedObjects.Where(target => space.IsObjectToDelete(target) && verified.Contains(target)))
        {
            var facts = async ? await LoadAsync(space, space.Context, target, cancellationToken).ConfigureAwait(false) : Load(space, space.Context, target);
            var verdict = Decide(space, space.Context, target, isDeleting: true, facts);
            if (verdict == Verdict.NeedsManage)
                throw SpoSecurityException.ManagementDenied();
            if (verdict == Verdict.NeedsAdministrator)
                throw SpoSecurityException.NeedAdministrator();
        }
    }

    private static void MarkVerified(ISpoObjectSpace space, SPOLiteObject target) =>
        Verified.GetOrCreateValue(space).Add(target);

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ISpoObjectSpace, HashSet<Guid>> Cleanups = new();

    /// <summary>Whether this commit removes rows of the sign-in class <paramref name="type"/> as part of deleting their user (the write gate still asks each row).</summary>
    internal static bool IsCleanup(ISpoObjectSpace space, Frelis.SPO.Abstractions.Metadata.EntityMetadata type) =>
        Cleanups.TryGetValue(space, out var types) && types.Contains(type.Id.Value);

    internal static void MarkCleanup(ISpoObjectSpace space, SPOLiteObject row, Frelis.SPO.Abstractions.Metadata.EntityMetadata type)
    {
        MarkVerified(space, row);
        Cleanups.GetOrCreateValue(space).Add(type.Id.Value);
    }

    /// <summary>Consumes and returns whether <see cref="SecurityDataRules"/> verified and allowed <paramref name="target"/> in this commit.</summary>
    internal static bool ConsumeVerified(ISpoObjectSpace space, SPOLiteObject target) =>
        Verified.TryGetValue(space, out var set) && set.Remove(target);

    private static bool Applies(ISpoExecutionContext context) => !context.IsSystem;

    private static Facts Load(ISpoObjectSpace space, ISpoExecutionContext context, SPOLiteObject? target)
    {
        // Card P1.F14.6: the roles are read without the context's own query filters, which must never hide what the context is judged by.
        using var elevated = PackageReads.Elevate(space);
        var roles = space.Query<SpoRole>().Select(r => new RoleRow(r.Id, r.Name, r.IsAdministrative)).ToList();
        var edges = RoleGraph.Load(space);
        var operations = space.Query<SpoOperationGrant>().Select(o => new OperationGrantRow(o.Id, o.Role.Id, o.Operation)).ToList();
        var assigned = context is SpoSecurityContext { Handle.Realm.IsExternal: false } sealedContext ? RoleResolver.AssignedAll(space, sealedContext) : [];
        var targetUser = TargetUser(space, target);
        var targetUserRoles = targetUser != Guid.Empty
            ? space.Query<SpoUserRole>().Where(a => a.User.Id == targetUser).Select(a => a.Role.Id).ToList()
            : [];
        return new Facts(roles, edges, assigned, operations, targetUserRoles);
    }

    private static async Task<Facts> LoadAsync(ISpoObjectSpace space, ISpoExecutionContext context, SPOLiteObject? target, CancellationToken cancellationToken)
    {
        using var elevated = PackageReads.Elevate(space);
        var roles = await space.Query<SpoRole>().Select(r => new RoleRow(r.Id, r.Name, r.IsAdministrative)).ToListAsync(cancellationToken).ConfigureAwait(false);
        var edges = await RoleGraph.LoadAsync(space, cancellationToken).ConfigureAwait(false);
        var operations = await space.Query<SpoOperationGrant>().Select(o => new OperationGrantRow(o.Id, o.Role.Id, o.Operation))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var assigned = context is SpoSecurityContext { Handle.Realm.IsExternal: false } sealedContext
            ? await RoleResolver.AssignedAllAsync(space, sealedContext, cancellationToken).ConfigureAwait(false)
            : [];
        var targetUser = TargetUser(space, target);
        var targetUserRoles = targetUser != Guid.Empty
            ? await space.Query<SpoUserRole>().Where(a => a.User.Id == targetUser).Select(a => a.Role.Id).ToListAsync(cancellationToken).ConfigureAwait(false)
            : [];
        return new Facts(roles, edges, assigned, operations, targetUserRoles);
    }

    internal static async ValueTask RequireAsync(ISpoObjectSpace space, SPOLiteObject? target, Guid company, bool async, CancellationToken cancellationToken,
        bool assigns = false)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var context = space.Context;
        if (!Applies(context))
            return;

        var facts = async ? await LoadAsync(space, context, target, cancellationToken).ConfigureAwait(false) : Load(space, context, target);
        var verdict = Decide(space, context, target, isDeleting: false, facts, company, assigns);
        if (verdict == Verdict.NeedsManage)
            throw SpoSecurityException.ManagementDenied();
        if (verdict == Verdict.NeedsAdministrator)
            throw SpoSecurityException.NeedAdministrator();
    }

    private static Guid TargetUser(ISpoObjectSpace space, SPOLiteObject? target) => target switch
    {
        SpoUser user => user.Id,
        SpoUserLogin login when space.IsNewObject(login) => login.UserId,
        SpoUserLogin login => OriginalKey(space, login, nameof(SpoUserLogin.UserId)),
        SpoUserRole assignment when space.IsNewObject(assignment) => assignment.UserId,
        SpoUserRole assignment => OriginalKey(space, assignment, nameof(SpoUserRole.UserId)),
        SpoUserCompany link when space.IsNewObject(link) => link.UserId,
        SpoUserCompany link => OriginalKey(space, link, nameof(SpoUserCompany.UserId)),
        SpoPasskey passkey => OriginalKey(space, passkey, nameof(SpoPasskey.UserId)),
        SpoLoginState factor => OriginalKey(space, factor, nameof(SpoLoginState.UserId)),
        SpoRecoveryCode code => OriginalKey(space, code, nameof(SpoRecoveryCode.UserId)),
        _ => Guid.Empty,
    };

    private static Verdict Decide(ISpoObjectSpace space, ISpoExecutionContext context, SPOLiteObject? target, bool isDeleting, Facts facts,
        Guid? specifiedCompany = null, bool assigns = false)
    {
        var companies = specifiedCompany is { } companyId ? [companyId] : TargetCompanies(space, target);
        if (!MayManage(context, companies, facts, out var anyMissingAdmin))
            return Verdict.NeedsManage;
        if (!anyMissingAdmin)
            return Verdict.Allowed;
        // assigns: the target is a role that is being given to a user or taken away, not changed.
        return target is not null && (NeedsAdministrator(space, target, isDeleting, facts)
            || (assigns && target is SpoRole assigned && CarriesManage(space, facts, assigned.Id)))
            ? Verdict.NeedsAdministrator : Verdict.Allowed;
    }

    private static bool MayManage(ISpoExecutionContext context, Guid[] companies, Facts facts, out bool anyMissingAdmin)
    {
        anyMissingAdmin = false;
        if (context is not SpoSecurityContext sealedContext)
            return false;
        // Names are compared ordinally, in memory: the column's collation must not decide who may manage.
        var managers = facts.Operations.Where(o => OperationNames.IsManage(o.Operation)).Select(o => o.RoleId).ToHashSet();
        // D-182: delegated management stays inside its company; tenant-wide rows (and empty-company rows) need the right held for Guid.Empty,
        // and moving a row between companies needs the right on both sides.
        foreach (var company in companies)
        {
            var held = RoleResolver.Combine(facts.Roles, facts.Edges, sealedContext, RoleResolver.ForCompany(facts.Assigned, company), company);
            if (held.HoldsAdministrative)
                continue;
            anyMissingAdmin = true;
            if (!held.RoleIds.Overlaps(managers))
                return false;
        }
        return true;
    }

    private static Guid[] TargetCompanies(ISpoObjectSpace space, SPOLiteObject? target)
    {
        switch (target)
        {
            case SpoUserRole assignment:
                return CompaniesOf(space, assignment, assignment.Company, nameof(SpoUserRole.Company));
            case SpoUserCompany link:
                return CompaniesOf(space, link, link.Company, nameof(SpoUserCompany.Company));
            default:
                return [Guid.Empty];
        }
    }

    private static Guid[] CompaniesOf(ISpoObjectSpace space, SPOLiteObject target, Guid current, string propertyName)
    {
        if (space.IsNewObject(target))
            return [current];
        var original = space.GetOriginalValue(target, propertyName) is Guid g ? g : current;
        return original == current ? [current] : [original, current];
    }

    // The changes that could give or take away administrative power, or remove a field protection, in the state before or after the commit.
    private static bool NeedsAdministrator(ISpoObjectSpace space, SPOLiteObject target, bool isDeleting, Facts facts)
    {
        var isNew = space.IsNewObject(target);
        switch (target)
        {
            case SpoRole role:
                return role.IsAdministrative
                    || (!isNew && space.GetOriginalValue(role, nameof(SpoRole.IsAdministrative)) is true)
                    || ReachesAdministrative(space, role.Id, facts)
                    || (!isNew && CarriesManage(space, facts, role.Id));
            case SpoOperationGrant grant:
                return OperationNames.IsManage(grant.Operation)
                    || (!isNew && OperationNames.IsManage(space.GetOriginalValue(grant, nameof(SpoOperationGrant.Operation)) as string));
            case SpoUserRole assignment:
                return AnyReachesAdministrative(space, facts,
                    assignment.Role?.Id ?? assignment.RoleId,
                    !isNew ? OriginalKey(space, assignment, nameof(SpoUserRole.RoleId)) : Guid.Empty)
                    || CarriesManage(space, facts,
                        assignment.Role?.Id ?? assignment.RoleId,
                        !isNew ? OriginalKey(space, assignment, nameof(SpoUserRole.RoleId)) : Guid.Empty)
                    || UserReachesAdministrative(space, TargetUser(space, assignment), facts);
            case SpoUserCompany link:
                return UserReachesAdministrative(space, TargetUser(space, link), facts);
            case SpoRoleImplies edge:
                return AnyReachesAdministrative(space, facts,
                    edge.Role?.Id ?? edge.RoleId,
                    !isNew ? OriginalKey(space, edge, nameof(SpoRoleImplies.RoleId)) : Guid.Empty,
                    edge.ImpliedRole?.Id ?? edge.ImpliedRoleId,
                    !isNew ? OriginalKey(space, edge, nameof(SpoRoleImplies.ImpliedRoleId)) : Guid.Empty)
                    || CarriesManage(space, facts,
                        edge.ImpliedRole?.Id ?? edge.ImpliedRoleId,
                        !isNew ? OriginalKey(space, edge, nameof(SpoRoleImplies.ImpliedRoleId)) : Guid.Empty);
            case SpoUser user:
                return !isNew && UserReachesAdministrative(space, user.Id, facts);
            case SpoUserLogin or SpoPasskey or SpoLoginState or SpoRecoveryCode:
                return UserReachesAdministrative(space, TargetUser(space, target), facts);
            case SpoSecuritySettings:
                return true;
            case SpoProtectedField:
                return isDeleting || !isNew;
            default:
                return false;
        }
    }

    private static bool UserReachesAdministrative(ISpoObjectSpace space, Guid userId, Facts facts)
    {
        foreach (var roleId in facts.TargetUserRoles)
            if (ReachesAdministrative(space, roleId, facts))
                return true;
        foreach (var tracked in space.ModifiedObjects.OfType<SpoUserRole>())
        {
            var isForUser = tracked.UserId == userId
                || (!space.IsNewObject(tracked) && OriginalKey(space, tracked, nameof(SpoUserRole.UserId)) == userId);
            if (!isForUser)
                continue;
            if (AnyReachesAdministrative(space, facts,
                tracked.Role?.Id ?? tracked.RoleId,
                !space.IsNewObject(tracked) ? OriginalKey(space, tracked, nameof(SpoUserRole.RoleId)) : Guid.Empty))
                return true;
        }
        return false;
    }

    private static Guid OriginalKey(ISpoObjectSpace space, SPOLiteObject target, string keyPropertyName) =>
        space.GetOriginalValue(target, keyPropertyName) is Guid id ? id : Guid.Empty;

    private static bool AnyReachesAdministrative(ISpoObjectSpace space, Facts facts, params ReadOnlySpan<Guid> roleIds)
    {
        foreach (var id in roleIds)
            if (id != Guid.Empty && ReachesAdministrative(space, id, facts))
                return true;
        return false;
    }

    // Whether one of the roles holds security.manage itself or through the roles it implies.
    private static bool CarriesManage(ISpoObjectSpace space, Facts facts, params ReadOnlySpan<Guid> roleIds)
    {
        var managers = facts.Operations.Where(o => OperationNames.IsManage(o.Operation)).Select(o => o.RoleId).ToHashSet();
        if (managers.Count == 0)
            return false;
        var graph = RoleGraph.Union(facts.Edges, space);
        foreach (var id in roleIds)
            if (id != Guid.Empty && graph.Closure([id]).Overlaps(managers))
                return true;
        return false;
    }

    private static bool ReachesAdministrative(ISpoObjectSpace space, Guid role, Facts facts)
    {
        if (role == Guid.Empty)
            return false;
        // Flags as stored, overridden by the roles the commit makes or changes (a new administrative role is not in the table yet).
        var administrative = facts.Roles.Where(r => r.IsAdministrative).Select(r => r.Id).ToHashSet();
        foreach (var tracked in space.ModifiedObjects.OfType<SpoRole>())
            if (tracked.IsAdministrative)
                administrative.Add(tracked.Id);
        return RoleGraph.Union(facts.Edges, space).Closure([role]).Overlaps(administrative);
    }

    private static void Report(SpoSavingContext save, Verdict verdict)
    {
        switch (verdict)
        {
            case Verdict.NeedsManage:
                save.Reject(SpoSecurityException.SecurityDataDenied, SecurityMessages.SecurityDataDenied);
                break;
            case Verdict.NeedsAdministrator:
                save.Reject(SpoSecurityException.AdministratorRequired, SecurityMessages.AdministratorRequired);
                break;
        }
    }

    private static void Report(SpoDeletingContext delete, Verdict verdict)
    {
        switch (verdict)
        {
            case Verdict.NeedsManage:
                delete.Reject(SpoSecurityException.SecurityDataDenied, SecurityMessages.SecurityDataDenied);
                break;
            case Verdict.NeedsAdministrator:
                delete.Reject(SpoSecurityException.AdministratorRequired, SecurityMessages.AdministratorRequired);
                break;
        }
    }
}
