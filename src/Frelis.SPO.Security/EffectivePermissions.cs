using System.Collections.Frozen;
using Frelis.SPO.Abstractions.Query;

namespace Frelis.SPO.Security;

/// <summary>
/// The permission set of one user in one company, compiled and merged (card P1.F14.5, D-89): per class and operation the OR of the criteria of every rule of the
/// roles held (no criteria means every row), the field grants and the named operations. It is immutable and holds nothing of the ObjectSpace that asked, so one
/// instance serves any number of ObjectSpaces and threads, and a held reference never changes when the rules do.
/// </summary>
/// <remarks>
/// A class below a rule's class is covered by it (a base-type rule applies to a derived type). A class no readable rule names grants nothing. The same
/// methods as <see cref="RuleSet"/> answer, from tables made when the set is compiled.
/// </remarks>
internal sealed class EffectivePermissions
{
    private static readonly SpoOperations[] SingleOperations =
        [SpoOperations.Read, SpoOperations.Create, SpoOperations.Write, SpoOperations.Delete, SpoOperations.Restore, SpoOperations.Purge, SpoOperations.Navigate];

    private sealed record TypeGrant(SpoOperations Granted, IReadOnlyDictionary<SpoOperations, SpoFilter?> Criteria);

    private readonly RuleModel model;
    private readonly FrozenDictionary<Guid, TypeGrant> types;
    // Per class, per protected field number: what the roles held grant of it. A class without protected fields has no entry.
    private readonly FrozenDictionary<Guid, FrozenDictionary<int, SpoOperations>> fields;
    private readonly FrozenSet<string> operations;

    private EffectivePermissions(RuleModel model, bool administrative, FrozenDictionary<Guid, TypeGrant> types,
        FrozenDictionary<Guid, FrozenDictionary<int, SpoOperations>> fields, FrozenSet<string> operations, FrozenSet<Guid> roleIds,
        IReadOnlyList<string> roleNames, IReadOnlyList<string> unknownNames)
    {
        this.model = model;
        Administrative = administrative;
        this.types = types;
        this.fields = fields;
        this.operations = operations;
        RoleIds = roleIds;
        RoleNames = roleNames;
        UnknownNames = unknownNames;
    }

    /// <summary>Whether a role held is administrative: every operation, field and named operation of the tenant.</summary>
    internal bool Administrative { get; }

    /// <summary>The keys of the roles the set was compiled from, implied roles included.</summary>
    internal FrozenSet<Guid> RoleIds { get; }

    /// <summary>The matched role names (sorted ordinally) that the set was compiled from, implied roles included.</summary>
    internal IReadOnlyList<string> RoleNames { get; }

    /// <summary>The role names the context supplied that match no role of the tenant (external mode); they grant nothing.</summary>
    internal IReadOnlyList<string> UnknownNames { get; }

    /// <summary>Compiles the readable rules of the roles held into a set; <paramref name="rules"/> has already left out whatever cannot be read.</summary>
    internal static EffectivePermissions Compile(RuleSet rules, RuleModel model, ResolvedRoles held)
    {
        var types = new Dictionary<Guid, TypeGrant>();
        var refused = new Dictionary<(Guid, SpoOperations), (string Role, string Type, string Path)>();
        var fields = new Dictionary<Guid, FrozenDictionary<int, SpoOperations>>();
        foreach (var entity in model.EntityIds)
        {
            var chain = model.AncestorsOrSelf(entity).ToHashSet();
            var covering = rules.Rules.Where(r => chain.Contains(r.EntityId)).ToList();
            if (covering.Count > 0)
            {
                var granted = SpoOperations.None;
                var criteria = new Dictionary<SpoOperations, SpoFilter?>();
                foreach (var operation in SingleOperations)
                {
                    var matching = covering.Where(r => (r.Operations & operation) == operation).ToList();
                    if (matching.Count == 0)
                        continue;
                    granted |= operation;
                    // No criteria on one rule is every row: the OR is then no restriction.
                    if (matching.Any(r => r.Criteria is null))
                    {
                        criteria[operation] = null;
                        continue;
                    }
                    // Only a criterion that is used is refused: with a rule for every row beside it, it decides nothing.
                    foreach (var rule in matching)
                        if (rules.PathRules.TryGetValue(rule.Criteria!, out var broken))
                            refused.TryAdd((entity, operation), broken);
                    criteria[operation] = matching.Select(r => r.Criteria!).Aggregate(static (a, b) => a.Or(b));
                }
                types[entity] = new TypeGrant(granted, criteria.ToFrozenDictionary());
            }
            var protectedHere = rules.ProtectedFields.Where(p => chain.Contains(p.EntityId)).Select(p => p.FieldNumber).Distinct().ToList();
            if (protectedHere.Count > 0)
            {
                var perField = new Dictionary<int, SpoOperations>();
                foreach (var number in protectedHere)
                    perField[number] = rules.Grants.Where(g => g.FieldNumber == number && chain.Contains(g.EntityId)).Aggregate(SpoOperations.None, (all, g) => all | g.Access);
                fields[entity] = perField.ToFrozenDictionary();
            }
        }
        return new EffectivePermissions(model, rules.Administrative, types.ToFrozenDictionary(), fields.ToFrozenDictionary(),
            rules.NamedOperations.ToFrozenSet(StringComparer.Ordinal), held.RoleIds.ToFrozenSet(),
            [.. held.Names.Order(StringComparer.Ordinal)], [.. held.UnknownNames.Order(StringComparer.Ordinal)])
        {
            refused = refused.ToFrozenDictionary(),
        };
    }

    private FrozenDictionary<(Guid, SpoOperations), (string Role, string Type, string Path)> refused =
        FrozenDictionary<(Guid, SpoOperations), (string Role, string Type, string Path)>.Empty;

    /// <summary>A set without type rules or field grants: only the administrative flag and the named operations. For the tests of the cache, which need sets without a database.</summary>
    internal static EffectivePermissions WithoutRules(RuleModel model, bool administrative, IEnumerable<string> operations) =>
        new(model, administrative, FrozenDictionary<Guid, TypeGrant>.Empty, FrozenDictionary<Guid, FrozenDictionary<int, SpoOperations>>.Empty,
            operations.ToFrozenSet(StringComparer.Ordinal), FrozenSet<Guid>.Empty, [], []);

    /// <summary>Whether every operation in <paramref name="requested"/> is granted for the class by some rule, whatever its criteria ("may I at all").</summary>
    internal bool Allows(Guid entityId, SpoOperations requested)
    {
        if (requested == SpoOperations.None)
            return false;
        if (Administrative)
            return true;
        return types.TryGetValue(entityId, out var grant) && (grant.Granted & requested) == requested;
    }

    /// <summary>
    /// The rows of the class one operation is granted on: null for every row, <see cref="SpoFilter.False"/> when it is not granted at all, otherwise the
    /// OR of the criteria of the rules that grant it. <paramref name="operation"/> is one operation, not a combination.
    /// </summary>
    internal SpoFilter? FilterFor(Guid entityId, SpoOperations operation)
    {
        if (Administrative)
            return null;
        if (refused.TryGetValue((entityId, operation), out var broken))
            throw SpoSecurityException.RulePath(broken.Role, broken.Type, broken.Path);
        return types.TryGetValue(entityId, out var grant) && grant.Criteria.TryGetValue(operation, out var criteria) ? criteria : SpoFilter.False;
    }

    /// <summary>Whether the field is protected (declared for the class or a base type of it, in code or in data, or confidential); the same in every set of a tenant, whatever the roles.</summary>
    internal bool IsProtected(Guid entityId, int fieldNumber) =>
        RuleModel.IsConfidential(entityId, fieldNumber) || model.IsCodeProtected(entityId, fieldNumber)
        || (fields.TryGetValue(entityId, out var perField) && perField.ContainsKey(fieldNumber));

    /// <summary>Whether the field is granted: a field comes with its type unless it is protected (declared or confidential), and a protected field needs a member grant.</summary>
    internal bool FieldAllowed(Guid entityId, int fieldNumber, SpoOperations access)
    {
        if (Administrative)
            return true;
        var isProtected = IsProtected(entityId, fieldNumber);
        if (!isProtected)
            return true;
        var granted = fields.TryGetValue(entityId, out var known) && known.TryGetValue(fieldNumber, out var operationsGranted) ? operationsGranted : SpoOperations.None;
        return access != SpoOperations.None && (granted & access) == access;
    }

    /// <summary>Whether the named operation is held; an administrative role holds every valid name.</summary>
    internal bool HasOperation(string name) => OperationNames.IsValid(name) && (Administrative || operations.Contains(name));

    /// <summary>The named operations explicitly granted to the held roles.</summary>
    internal FrozenSet<string> NamedOperations => operations;

    /// <summary>Whether one single operation is denied, granted for rows matching criteria, or granted for every row (card P1.F14.16).</summary>
    internal Core.Remote.SpoRemoteGrant GrantFor(Guid entityId, SpoOperations operation)
    {
        if (!Allows(entityId, operation))
            return Core.Remote.SpoRemoteGrant.Denied;
        var filter = FilterFor(entityId, operation);
        if (filter is null)
            return Core.Remote.SpoRemoteGrant.AllRows;
        return ReferenceEquals(filter, SpoFilter.False) ? Core.Remote.SpoRemoteGrant.Denied : Core.Remote.SpoRemoteGrant.SomeRows;
    }

    /// <summary>Whether the set grants a named operation of the administrative kind (<c>security.manage</c>), for the check of who may change security data.</summary>
    internal bool CanManageSecurity => Administrative || operations.Contains(OperationNames.SecurityManage);

    internal RuleModel Model => model;
}
