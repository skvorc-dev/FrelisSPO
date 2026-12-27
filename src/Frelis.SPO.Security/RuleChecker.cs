using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Query;

namespace Frelis.SPO.Security;

/// <summary>
/// Decides whether a stored rule can be read (card P1.F14.4). A rule that cannot be read grants nothing and is reported; it is never widened.
/// Cards P1.F14.5 to P1.F14.7 compile the readable rules.
/// </summary>
internal sealed class RuleChecker(RuleModel model)
{
    /// <summary>The limits of stored criteria: nesting depth 32, 256 nodes, and a text of at most 64 KiB as UTF-8.</summary>
    internal static readonly SpoFilterOptions CriteriaLimits = new() { MaxDepth = 32, MaxTerms = 256, MaxInputLength = 64 * 1024, AllowContextValues = true,
        RefuseEmptyLists = true };

    private const SpoOperations MemberOperations = SpoOperations.Read | SpoOperations.Write;

    internal static bool OperationsValid(int operations) => operations != 0 && (operations & ~(int)SpoOperations.All) == 0;

    internal static bool MemberOperationsValid(int operations) => operations != 0 && (operations & ~(int)MemberOperations) == 0;

    /// <summary>
    /// The reason an access rule is unusable, or null when it is usable; <paramref name="criteria"/> is its parsed criteria (null for every row) and
    /// <paramref name="roleName"/> the name of its role.
    /// </summary>
    internal SpoRuleProblemKind? Check(AccessRuleRow rule, string? roleName, out SpoFilter? criteria)
    {
        criteria = null;
        if (!OperationsValid(rule.Operations))
            return SpoRuleProblemKind.OperationsInvalid;
        if (!model.Knows(rule.EntityId))
            return SpoRuleProblemKind.UnknownType;
        if (model.ViewOf(rule.EntityId) is { } view && !model.AllowsViewRule(view, rule.Operations, rule.Criteria, roleName))
            return SpoRuleProblemKind.ViewRuleNotAllowed;
        if (rule.Criteria is null)
            return null;
        if (model.ClrTypeOf(rule.EntityId) is not { } type)
            return SpoRuleProblemKind.CriteriaInvalid;
        try
        {
            criteria = SpoFilter.FromJson(type, rule.Criteria, CriteriaLimits);
            return null;
        }
#pragma warning disable CA1031 // Criteria are stored data of any shape: whatever the reader throws, the rule fails closed and is reported.
        catch (Exception error) when (error is not OutOfMemoryException)
#pragma warning restore CA1031
        {
            return SpoRuleProblemKind.CriteriaInvalid;
        }
    }

    internal SpoRuleProblemKind? Check(MemberGrantRow grant)
    {
        if (!MemberOperationsValid(grant.Operations))
            return SpoRuleProblemKind.OperationsInvalid;
        if (model.ViewOf(grant.EntityId) is not null)
            return SpoRuleProblemKind.ViewRuleNotAllowed;
        return model.HasField(grant.EntityId, grant.FieldNumber) ? null : SpoRuleProblemKind.UnknownField;
    }

    internal SpoRuleProblemKind? Check(ProtectedFieldRow field) =>
        model.HasField(field.EntityId, field.FieldNumber) ? null : SpoRuleProblemKind.UnknownField;

    internal static SpoRuleProblemKind? Check(OperationGrantRow operation) =>
        OperationNames.IsValid(operation.Operation) ? null : SpoRuleProblemKind.OperationNameInvalid;

    /// <summary>Every rule of the tenant that grants nothing, with the reason; the rows are read as stored.</summary>
    internal List<SpoRuleProblem> Problems(RuleData data)
    {
        var names = data.Roles.ToDictionary(r => r.Id, r => r.Name);
        string? Name(Guid role) => names.GetValueOrDefault(role);
        var problems = new List<SpoRuleProblem>();
        foreach (var rule in data.AccessRules)
            if (Check(rule, Name(rule.RoleId), out var criteria) is { } kind)
                problems.Add(new SpoRuleProblem(kind, "spo_access_rule", rule.Id, Name(rule.RoleId)));
            else if (criteria is not null && model.ReferencePathIn(rule.EntityId, criteria) is not null)
                problems.Add(new SpoRuleProblem(SpoRuleProblemKind.CriteriaReferencePath, "spo_access_rule", rule.Id, Name(rule.RoleId)));
        foreach (var grant in data.MemberGrants)
            if (Check(grant) is { } kind)
                problems.Add(new SpoRuleProblem(kind, "spo_member_grant", grant.Id, Name(grant.RoleId)));
        foreach (var field in data.ProtectedFields)
            if (Check(field) is { } kind)
                problems.Add(new SpoRuleProblem(kind, "spo_protected_field", field.Id, null));
        foreach (var operation in data.Operations)
            if (Check(operation) is { } kind)
                problems.Add(new SpoRuleProblem(kind, "spo_operation_grant", operation.Id, Name(operation.RoleId)));
        return problems;
    }
}
