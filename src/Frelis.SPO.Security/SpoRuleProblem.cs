namespace Frelis.SPO.Security;

/// <summary>One stored rule that grants nothing, with the reason (card P1.F14.4).</summary>
/// <param name="Kind">Why the rule grants nothing.</param>
/// <param name="Table">The table of the rule: <c>spo_access_rule</c>, <c>spo_member_grant</c>, <c>spo_protected_field</c> or <c>spo_operation_grant</c>.</param>
/// <param name="RowId">The key of the rule's row.</param>
/// <param name="RoleName">The role the rule belongs to; null for a protected field, which belongs to no role.</param>
/// <remarks>Experimental (D-64). It never holds the criteria text or any other value of the rule.</remarks>
public sealed record SpoRuleProblem(SpoRuleProblemKind Kind, string Table, Guid RowId, string? RoleName);
