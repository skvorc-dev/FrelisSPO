using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.ObjectSpace;

namespace Frelis.SPO.Security;

/// <summary>
/// The query filter of the security package (card P1.F14.6, D-88, D-89, D-149): the rows of a class that the compiled permission sets of the ObjectSpace's context
/// grant, as SQL through the one filter pipeline of step F10. Registered by <c>UseSecurity</c>; a system ObjectSpace never asks it.
/// </summary>
/// <remarks>
/// <para><b>Company-owned classes.</b> Every active company of the context has its own set. Companies whose sets give the same rows (the same criteria for the
/// operation, compared by value) form one group, and the filter is <c>(company IN (@g1) AND criteria1) OR (company IN (@g2) AND criteria2) …</c>; a group whose rule
/// has no criteria (every row) is <c>company IN (…)</c> alone. A company without a grant for the operation is left out; no grant at all is constant false. When
/// one group covers every active company its company term is left out, because the company scope of the row pipeline already holds exactly the active companies:
/// the filter is then the criteria alone, or no filter for every row. With the same roles in every company (an external identity without roles per company)
/// the sets are the same, so the active companies always form that one group.</para>
/// <para><b>Other classes.</b> A class that is not company-owned (and every class without company mode) is filtered by the set of the context's current company
/// (without company mode, the one set); a context in company mode without a current company reads none of their rows.</para>
/// <para><b>Operations.</b> Read, update and delete map to the grants <see cref="SpoOperations.Read"/>, <see cref="SpoOperations.Write"/> and
/// <see cref="SpoOperations.Delete"/>. A context that holds no read grant for a class at all (<see cref="GrantsRead"/> false) is refused a direct read of it
/// before any statement (D-178 (1)); a reference or an include of the class gets the filter, constant false, so it loads no object.</para>
/// <para><b>Security data.</b> The package's own classes are read like any class by a context (a rule must grant it), except that a context holding
/// <c>security.manage</c> (or an administrative role) in the deciding set reads them all: managing security data needs to see it. Their updates and deletes are
/// not filtered here: who may change security data is decided by the package's own check (SPO1306, SPO1307) and the bulk gate. That check and the commit's
/// re-check read the tables without this filter (see <see cref="PackageReads"/>).</para>
/// <para><b>Fail closed.</b> No security service made for the model, or an ObjectSpace that has no knowledge of its context's permissions, reads nothing. The
/// public member of <see cref="ISpoQueryFilter"/>, which has no ObjectSpace, answers constant false.</para>
/// <para><b>Inheritance.</b> A class of a hierarchy also gets the filters of the classes above it (the seam's rule), so a rule on a derived class alone does not
/// show its rows when the base class has no grant.</para>
/// </remarks>
internal sealed class SecurityQueryFilter(SecurityRealm realm) : ISpoSpaceQueryFilter
{
    private static readonly Guid UserId = SpoUser.SpoMetadata.Id.Value;

    private static readonly HashSet<Guid> SecurityIds =
        [.. SecurityStreams.RuleEntities().Concat(SecurityStreams.UserEntities()).Select(m => m.Id.Value)];

    /// <summary>Whether <paramref name="type"/> is one of the package's security classes, or an application's user class at any level below the built-in user.</summary>
    internal static bool IsSecurityClass(EntityMetadata type) => SecurityIds.Contains(type.Id.Value) || type.Hierarchy?.RootId.Value == UserId;

    internal static bool IsSignInState(EntityMetadata type) =>
        type.Id == SpoUserState.SpoMetadata.Id || type.Id == SpoSecurityChallenge.SpoMetadata.Id
        || type.Id == SpoLoginState.SpoMetadata.Id || type.Id == SpoRecoveryCode.SpoMetadata.Id || type.Id == SpoPasskey.SpoMetadata.Id;

    /// <inheritdoc />
    /// <remarks>Without the ObjectSpace there is nothing to read the permissions from: constant false.</remarks>
    public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) => SpoFilter.False;

    /// <inheritdoc />
    public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context, ISpoObjectSpace space) =>
        FilterFor(type, operation, context, space, null);

    /// <inheritdoc />
    public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context, ISpoObjectSpace space, SpoWriteOperation? exactWrite)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(space);
        if (context.IsSystem)
            return null;
        var requested = exactWrite switch
        {
            SpoWriteOperation.Restore => SpoOperations.Restore,
            SpoWriteOperation.Purge => SpoOperations.Purge,
            _ => Grant(operation),
        };
        if (requested is not { } grant)
            return SpoFilter.False;
        if (IsSignInState(type))
            return grant == SpoOperations.Delete && SecurityDataRules.IsCleanup(space, type) ? null : SpoFilter.False;
        if (grant != SpoOperations.Read && IsSecurityClass(type))
            return null;
        return RowsGranted(realm, type, grant, context, space);
    }

    /// <summary>
    /// The rows of <paramref name="type"/> the context's sets grant <paramref name="grant"/> on (one operation): null for every row, <see cref="SpoFilter.False"/>
    /// for none or when the ObjectSpace has no knowledge of its context's permissions.
    /// </summary>
    internal static SpoFilter? RowsGranted(SecurityRealm realm, EntityMetadata type, SpoOperations grant, ISpoExecutionContext context, ISpoObjectSpace space)
    {
        if (realm.Runtime is not { } runtime || runtime.KnowledgeOf(space) is not { } knowledge)
            return SpoFilter.False;
        var id = type.Id.Value;
        if (!runtime.CompanyMode || !CompanyScoped(type, space))
        {
            if (knowledge.For(runtime.CompanyMode ? context.CurrentCompanyId : null) is not { } set)
                return SpoFilter.False;
            return grant == SpoOperations.Read ? ReadFilter(type, set, allowManagementRead: true) : Untyped(set.FilterFor(id, grant));
        }

        // A company without a set grants nothing; a set's null answer is every row, so the two must not be folded together.
        return ByCompanyGroups(context.ActiveCompanyIds, company =>
        {
            if (knowledge.For(company) is not { } set)
                return SpoFilter.False;
            return grant == SpoOperations.Read ? ReadFilter(type, set, allowManagementRead: false) : set.FilterFor(id, grant);
        });
    }

    /// <summary>
    /// The filter of a company-owned class from the criteria each active company's set gives (<see cref="SpoFilter.False"/> for no grant): one term per group
    /// of companies with equal criteria, <c>company IN (…) [AND criteria]</c>, ORed; the criteria alone when one group covers every active company; constant
    /// false when no company grants the operation.
    /// </summary>
    internal static SpoFilter? ByCompanyGroups(IEnumerable<Guid> activeCompanies, Func<Guid, SpoFilter?> criteriaOf)
    {
        // One group per distinct answer, in the order of the sorted companies, so the statement's shape and parameters do not depend on a set's order.
        var active = activeCompanies.Order().ToList();
        var groups = new List<(SpoFilter? Criteria, List<Guid> Companies)>();
        foreach (var company in active)
        {
            var criteria = criteriaOf(company);
            if (SpoFilter.False.Equals(criteria))
                continue;
            var at = groups.FindIndex(g => Equals(g.Criteria, criteria));
            if (at < 0)
                groups.Add((criteria, [company]));
            else
                groups[at].Companies.Add(company);
        }
        if (groups.Count == 0)
            return SpoFilter.False;
        if (groups.Count == 1 && groups[0].Companies.Count == active.Count)
            return Untyped(groups[0].Criteria);
        SpoFilterNode? root = null;
        foreach (var (criteria, companies) in groups)
        {
            SpoFilterNode term = new SpoFilterCompanyIn(companies);
            if (criteria is not null)
                term = new SpoFilterAnd(term, criteria.Root);
            root = root is null ? term : new SpoFilterOr(root, term);
        }
        return new SpoFilter(null, root!); // Safe: groups is not empty, so the loop set root.
    }

    /// <inheritdoc />
    public bool GrantsRead(EntityMetadata type, ISpoExecutionContext context, ISpoObjectSpace space)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(space);
        if (context.IsSystem)
            return true;
        if (realm.Runtime is not { } runtime || runtime.KnowledgeOf(space) is not { } knowledge)
            return false;
        if (!runtime.CompanyMode || !CompanyScoped(type, space))
            return knowledge.For(runtime.CompanyMode ? context.CurrentCompanyId : null) is { } set
                && AllowsRead(type, set, allowManagementRead: true);
        foreach (var company in context.ActiveCompanyIds)
            if (knowledge.For(company) is { } companySet && AllowsRead(type, companySet, allowManagementRead: false))
                return true;
        return false;
    }

    internal static bool AllowsRead(EntityMetadata type, EffectivePermissions set, bool allowManagementRead) =>
        !IsSignInState(type) && (CanReadSecurityData(type, set, allowManagementRead) || set.Allows(type.Id.Value, SpoOperations.Read));

    internal static SpoFilter? ReadFilter(EntityMetadata type, EffectivePermissions set, bool allowManagementRead)
    {
        if (IsSignInState(type))
            return SpoFilter.False;
        return CanReadSecurityData(type, set, allowManagementRead) ? null : Untyped(set.FilterFor(type.Id.Value, SpoOperations.Read));
    }

    private static bool CanReadSecurityData(EntityMetadata type, EffectivePermissions set, bool allowManagementRead) =>
        allowManagementRead && IsSecurityClass(type) && set.CanManageSecurity;

    // Whether the rows belong to companies, so a grant counts in the company it is held in: a company-owned class, and a view whose rows
    // carry the company of its main source.
    private static bool CompanyScoped(EntityMetadata type, ISpoObjectSpace space) =>
        type.CompanyOwned
        || (space is SpoObjectSpace own && own.Model.FindEntity(type.Id.Value) is { IsView: true, Table.CompanyColumn: not null });

    // The single grant of a filtered operation; null for one a query filter is never asked for.
    private static SpoOperations? Grant(SpoOperation operation) => operation switch
    {
        SpoOperation.Read => SpoOperations.Read,
        SpoOperation.Update => SpoOperations.Write,
        SpoOperation.Delete => SpoOperations.Delete,
        _ => null,
    };

    // A rule may be declared on a base class of the class asked about (it covers the classes below it): the criteria are made untyped, so they fit the asked
    // class, whose view has the base class's fields under the same names.
    internal static SpoFilter? Untyped(SpoFilter? criteria) => criteria is null || criteria.EntityType is null ? criteria : new SpoFilter(null, criteria.Root);
}
