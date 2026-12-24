using Frelis.SPO.Abstractions.Query;
using System.Collections.Frozen;
using Frelis.SPO.Abstractions.Metadata;

namespace Frelis.SPO.Security;

/// <summary>
/// What the rules need to know about the model: entity ids and their classes, the base types of a class and its fields by number (card P1.F14.4).
/// Built once from the model's definition; it holds no state of a tenant.
/// </summary>
internal sealed class RuleModel
{
    private readonly Dictionary<Guid, EntityMetadata> byId = [];
    private readonly Dictionary<string, Guid> byName = new(StringComparer.Ordinal);
    private readonly Dictionary<Guid, List<Guid>> children = [];
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, Type?> types = new();
    private FrozenSet<(Guid EntityId, int FieldNumber)> codeProtectedFields = FrozenSet<(Guid, int)>.Empty;

    internal RuleModel(IEnumerable<EntityMetadata> entities)
    {
        foreach (var entity in entities)
        {
            byId[entity.Id.Value] = entity;
            byName[entity.ClrName] = entity.Id.Value;
        }
        foreach (var entity in byId.Values)
            if (entity.Hierarchy is { } hierarchy)
            {
                if (!children.TryGetValue(hierarchy.ParentId.Value, out var list))
                    children[hierarchy.ParentId.Value] = list = [];
                list.Add(entity.Id.Value);
            }
    }

    internal bool Knows(Guid entityId) => byId.ContainsKey(entityId);

    /// <summary>Every entity id of the model.</summary>
    internal IEnumerable<Guid> EntityIds => byId.Keys;

    /// <summary>The fields protected in code, resolved once through <see cref="CodeRules.FieldOf"/> so protections fail closed without seeding (card P1.F14.24).</summary>
    internal IReadOnlyCollection<(Guid EntityId, int FieldNumber)> CodeProtectedFields => codeProtectedFields;

    internal void SetCodeProtectedFields(IEnumerable<CodeProtectedField> fields)
    {
        var set = new HashSet<(Guid EntityId, int FieldNumber)>();
        foreach (var field in fields)
            set.Add(CodeRules.FieldOf(this, field.EntityType, field.FieldName, null));
        codeProtectedFields = set.ToFrozenSet();
    }

    /// <summary>Whether <paramref name="fieldNumber"/> on <paramref name="entityId"/> or any ancestor is protected in code.</summary>
    internal bool IsCodeProtected(Guid entityId, int fieldNumber)
    {
        if (codeProtectedFields.Count == 0)
            return false;
        foreach (var id in AncestorsOrSelf(entityId))
            if (codeProtectedFields.Contains((id, fieldNumber)))
                return true;
        return false;
    }

    /// <summary>The first field the criteria read through a reference of the class, or null: a rule may use only fields of its own class.</summary>
    internal string? ReferencePathIn(Guid entityId, SpoFilter criteria) =>
        byId.TryGetValue(entityId, out var entity)
            ? criteria.FieldsOf().FirstOrDefault(field => field.IndexOf('.', StringComparison.Ordinal) is > 0 and var dot
                && entity.Associations.Any(a => a.Kind == AssociationKind.Reference && string.Equals(a.Name, field[..dot], StringComparison.Ordinal)))
            : null;

    /// <summary>The same for criteria as stored; null too for criteria that cannot be read, which grant nothing anyway.</summary>
    internal string? ReferencePathIn(Guid entityId, string criteria)
    {
        var rule = new AccessRuleRow(Guid.Empty, Guid.Empty, entityId, (int)SpoOperations.Read, criteria);
        return new RuleChecker(this).Check(rule, out var parsed) is null && parsed is not null ? ReferencePathIn(entityId, parsed) : null;
    }

    /// <summary>The entity id of a class, or null when the model does not have it.</summary>
    internal Guid? IdOf(Type type) =>
        type.FullName is { } name && byName.TryGetValue(name.Replace('+', '.'), out var id) ? id : null;

    /// <summary>The class itself, then its base types up to the root of its hierarchy.</summary>
    internal IEnumerable<Guid> AncestorsOrSelf(Guid entityId)
    {
        var seen = new HashSet<Guid>();
        Guid? current = entityId;
        while (current is { } id && byId.TryGetValue(id, out var entity) && seen.Add(id))
        {
            yield return id;
            current = entity.Hierarchy?.ParentId.Value;
        }
    }

    /// <summary>The class that declares a persistent property (the class itself or a base type of it) and the property's number, or null.</summary>
    internal (Guid EntityId, int Number)? FindField(Guid entityId, string clrName)
    {
        foreach (var id in AncestorsOrSelf(entityId))
            foreach (var property in byId[id].Properties)
                if (string.Equals(property.ClrName, clrName, StringComparison.Ordinal))
                    return (id, property.Number);
        return null;
    }

    /// <summary>
    /// Whether the field is confidential and so protected without a row of its own. The marker attribute <c>[SpoPrivacy]</c> belongs to step F15 and does
    /// not exist yet, so nothing is confidential today; this is the one place that step switches on.
    /// </summary>
    internal static bool IsConfidential(Guid entityId, int fieldNumber) => false;

    /// <summary>Whether a class or one of its base types has a persistent property with this number.</summary>
    internal bool HasField(Guid entityId, int number)
    {
        foreach (var id in AncestorsOrSelf(entityId))
            if (byId[id].Properties.Any(p => p.Number == number))
                return true;
        return false;
    }

    /// <summary>Every persistent field number declared on <paramref name="entityId"/> or its base types.</summary>
    internal IEnumerable<int> FieldNumbersOf(Guid entityId)
    {
        var seen = new HashSet<int>();
        foreach (var id in AncestorsOrSelf(entityId))
            foreach (var property in byId[id].Properties)
                if (seen.Add(property.Number))
                    yield return property.Number;
    }

    /// <summary>
    /// The CLR class of an entity, found without scanning assemblies: a concrete class makes an instance, and an abstract one is reached from the
    /// class of a concrete class below it by its base types. Null when no concrete class below it exists.
    /// </summary>
    internal Type? ClrTypeOf(Guid entityId)
    {
        if (types.TryGetValue(entityId, out var cached))
            return cached;
        Type? found = null;
        if (byId.TryGetValue(entityId, out var entity))
        {
            if (entity.CreateInstance is { } create)
                found = create().GetType();
            else
            {
                var name = entity.ClrName;
                foreach (var below in Below(entityId))
                    if (byId[below].CreateInstance is { } make)
                    {
                        for (var type = make().GetType(); type is not null && found is null; type = type.BaseType)
                            if (string.Equals(type.FullName?.Replace('+', '.'), name, StringComparison.Ordinal))
                                found = type;
                        if (found is not null)
                            break;
                    }
            }
        }
        types[entityId] = found;
        return found;
    }

    private IEnumerable<Guid> Below(Guid entityId)
    {
        var pending = new Queue<Guid>();
        pending.Enqueue(entityId);
        var seen = new HashSet<Guid> { entityId };
        while (pending.Count > 0)
            if (children.TryGetValue(pending.Dequeue(), out var list))
                foreach (var child in list)
                    if (seen.Add(child))
                    {
                        pending.Enqueue(child);
                        yield return child;
                    }
    }
}
