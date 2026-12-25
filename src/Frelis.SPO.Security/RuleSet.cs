using Frelis.SPO.Abstractions.Query;

namespace Frelis.SPO.Security;

/// <summary>
/// The readable rules of the roles a context holds (card P1.F14.4), as data. It answers what the rules grant, class by class and field by field; card
/// P1.F14.5 compiles, merges and caches it and cards P1.F14.6 and P1.F14.7 enforce it. Rules that cannot be read are left out (they grant nothing).
/// </summary>
internal sealed class RuleSet
{
    private readonly RuleModel model;
    private readonly Dictionary<SpoFilter, (string Role, string Type, string Path)> pathRules = new(ReferenceEqualityComparer.Instance);
    private readonly List<(Guid EntityId, SpoOperations Operations, SpoFilter? Criteria)> rules = [];
    private readonly List<(Guid EntityId, int FieldNumber, SpoOperations Access)> grants = [];
    private readonly HashSet<(Guid EntityId, int FieldNumber)> protectedFields = [];
    private readonly HashSet<string> operations = new(StringComparer.Ordinal);

    private RuleSet(RuleModel model, bool administrative)
    {
        this.model = model;
        Administrative = administrative;
    }

    internal IReadOnlyList<(Guid EntityId, SpoOperations Operations, SpoFilter? Criteria)> Rules => rules;

    /// <summary>The criteria among <see cref="Rules"/> that read through a reference, with what to say about them.</summary>
    internal IReadOnlyDictionary<SpoFilter, (string Role, string Type, string Path)> PathRules => pathRules;

    internal IReadOnlyList<(Guid EntityId, int FieldNumber, SpoOperations Access)> Grants => grants;

    internal IReadOnlyCollection<(Guid EntityId, int FieldNumber)> ProtectedFields => protectedFields;

    internal IReadOnlyCollection<string> NamedOperations => operations;

    /// <summary>Whether a held role is administrative: every operation, field and named operation of the tenant.</summary>
    internal bool Administrative { get; }

    /// <summary>The rules of the roles in <paramref name="held"/> that can be read; protected fields are role-independent and all count.</summary>
    internal static RuleSet Create(RuleData data, RuleModel model, ResolvedRoles held)
    {
        var set = new RuleSet(model, held.HoldsAdministrative);
        var checker = new RuleChecker(model);
        var names = data.Roles.ToDictionary(r => r.Id, r => r.Name);
        foreach (var rule in data.AccessRules)
            if (held.RoleIds.Contains(rule.RoleId) && checker.Check(rule, names.GetValueOrDefault(rule.RoleId), out var criteria) is null)
            {
                set.rules.Add((rule.EntityId, (SpoOperations)rule.Operations, criteria));
                // A rule stored before such criteria were refused: it keeps its class closed, and says why when the class is asked for.
                if (criteria is not null && model.ReferencePathIn(rule.EntityId, criteria) is { } path)
                    set.pathRules[criteria] = (data.Roles.First(r => r.Id == rule.RoleId).Name, model.ClrTypeOf(rule.EntityId)!.Name, path);
            }
        foreach (var grant in data.MemberGrants)
            if (held.RoleIds.Contains(grant.RoleId) && checker.Check(grant) is null)
                set.grants.Add((grant.EntityId, grant.FieldNumber, (SpoOperations)grant.Operations));
        foreach (var field in data.ProtectedFields)
            if (checker.Check(field) is null)
                set.protectedFields.Add((field.EntityId, field.FieldNumber));
        foreach (var field in model.CodeProtectedFields)
            set.protectedFields.Add(field);
        foreach (var operation in data.Operations)
            if (held.RoleIds.Contains(operation.RoleId) && RuleChecker.Check(operation) is null)
                set.operations.Add(operation.Operation);
        return set;
    }

    /// <summary>Whether every operation in <paramref name="requested"/> is granted for the class by some readable rule (of the class or a base type of it), whatever its criteria.</summary>
    /// <remarks>This is the "may I at all" of a class; the criteria narrow the rows and are read with <see cref="CriteriaOf"/>.</remarks>
    internal bool Allows(Guid entityId, SpoOperations requested)
    {
        if (requested == SpoOperations.None)
            return false;
        if (Administrative)
            return true;
        var chain = model.AncestorsOrSelf(entityId).ToHashSet();
        var granted = SpoOperations.None;
        foreach (var rule in rules)
            if (chain.Contains(rule.EntityId))
                granted |= rule.Operations;
        return (granted & requested) == requested;
    }

    /// <summary>The criteria of the readable rules that grant <paramref name="operation"/> on the class; a null entry means every row.</summary>
    internal IReadOnlyList<SpoFilter?> CriteriaOf(Guid entityId, SpoOperations operation)
    {
        if (Administrative)
            return [null];
        var chain = model.AncestorsOrSelf(entityId).ToHashSet();
        return [.. rules.Where(r => chain.Contains(r.EntityId) && (r.Operations & operation) == operation).Select(r => r.Criteria)];
    }

    /// <summary>
    /// Whether the context may read or write the field: a field is granted with its type unless it is protected (a row, or confidential), and a protected field
    /// needs a member grant for the whole class.
    /// </summary>
    internal bool FieldAllowed(Guid entityId, int fieldNumber, SpoOperations access)
    {
        if (Administrative)
            return true;
        var chain = model.AncestorsOrSelf(entityId).ToHashSet();
        var isProtected = RuleModel.IsConfidential(entityId, fieldNumber) || protectedFields.Any(p => p.FieldNumber == fieldNumber && chain.Contains(p.EntityId));
        if (!isProtected)
            return true;
        var granted = SpoOperations.None;
        foreach (var grant in grants)
            if (grant.FieldNumber == fieldNumber && chain.Contains(grant.EntityId))
                granted |= grant.Access;
        return access != SpoOperations.None && (granted & access) == access;
    }

    /// <summary>Whether the context holds the named operation; an administrative role holds every valid name.</summary>
    internal bool HasOperation(string name) =>
        OperationNames.IsValid(name) && (Administrative || operations.Contains(name));
}
