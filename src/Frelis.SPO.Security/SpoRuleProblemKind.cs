namespace Frelis.SPO.Security;

/// <summary>Why a stored rule grants nothing (card P1.F14.4): what <see cref="ISpoSecurity.CheckRulesAsync"/> reports.</summary>
/// <remarks>Experimental (D-64). A rule that cannot be read is skipped, never widened: the reason is for the administrator.</remarks>
public enum SpoRuleProblemKind
{
    /// <summary>An access rule names a class the model does not have.</summary>
    UnknownType = 0,

    /// <summary>The criteria of an access rule do not parse: broken JSON, an unknown field or context value, or more than 32 levels or 256 nodes.</summary>
    CriteriaInvalid = 1,

    /// <summary>The operations of an access rule or member grant are none, or contain a bit that is no operation, or (for a member grant) more than read and write.</summary>
    OperationsInvalid = 2,

    /// <summary>A protected field or a member grant names a field its class does not have.</summary>
    UnknownField = 3,

    /// <summary>A named operation breaks the grammar of operation names.</summary>
    OperationNameInvalid = 4,

    /// <summary>
    /// The criteria of an access rule read a field through a reference. Such a rule is not saved any more; a stored one keeps its class unreadable
    /// for the role's users (SPO1649) until it is changed.
    /// </summary>
    CriteriaReferencePath = 5,

    /// <summary>
    /// An access rule or a member grant asks for something a view does not allow: anything but reading it, a member grant, a
    /// <c>[SpoViewUnrestricted]</c> view outside a role of the code, or an existing view that declares no rule of its own.
    /// </summary>
    ViewRuleNotAllowed = 6,
}
