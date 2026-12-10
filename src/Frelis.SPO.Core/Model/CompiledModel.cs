using System.Collections.ObjectModel;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Resources;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Core.Model;

/// <summary>The validated model: generated metadata that passed activation against a provider.</summary>
/// <remarks>Building it is activation (D-33): every check runs here, once, and fails closed. It does not build a schema.</remarks>
internal sealed class CompiledModel
{
    private CompiledModel(IReadOnlyList<EntityMetadata> entities, int maxIdentifierLength, int maxParameters)
    {
        Entities = entities;
        MaxIdentifierLength = maxIdentifierLength;
        MaxParameters = maxParameters;
    }

    /// <summary>The provider's identifier length limit, checked for every name (D-60).</summary>
    public int MaxIdentifierLength { get; }

    /// <summary>The provider's parameters-per-command limit; a table needs one parameter per column to insert a row (D-60).</summary>
    public int MaxParameters { get; }

    public IReadOnlyList<EntityMetadata> Entities { get; }

    internal string ProviderName { get; private init; } = string.Empty;

    /// <summary>The path to the data subject of each personal-data field, per class and field number (D-93); empty for a model without one.</summary>
    public IReadOnlyDictionary<(EntityId Entity, int Field), IReadOnlyList<int>> SubjectPaths { get; private init; } =
        ReadOnlyDictionary<(EntityId Entity, int Field), IReadOnlyList<int>>.Empty;

    /// <summary>Whether a class of the model has a protected property: such a model has the key table (D-93).</summary>
    public bool HasProtectedProperties => Entities.Any(static entity => FirstProtected(entity) is not null);

    public static CompiledModel Build(
        IEnumerable<EntityMetadata> entities, ISpoProvider provider, IReadOnlySet<SpoCapability> required)
    {
        ArgumentNullException.ThrowIfNull(entities);
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(required);

        foreach (var capability in required.Order())
            if (!provider.Capabilities.Contains(capability))
                throw new SpoCapabilityMissingException(capability, provider.Name);

        var list = entities.ToArray();
        var ids = new HashSet<EntityId>();
        foreach (var entity in list)
        {
            if (!ids.Add(entity.Id))
                throw new SpoModelException(
                    SpoModelException.DuplicateEntityId, CoreMessages.ModelDuplicateEntityId(entity.Id.Value));

            RequireIdentifier(entity.ClrName[(entity.ClrName.LastIndexOf('.') + 1)..], provider.MaxIdentifierLength);
            if (entity.TableName is not null)
                RequireIdentifier(entity.TableName, provider.MaxIdentifierLength);
            foreach (var property in entity.Properties)
            {
                RequireIdentifier(property.ClrName, provider.MaxIdentifierLength);
                if (property.ColumnDefault is { } declared)
                    ColumnDefaultSql.ValidateModel(entity, property, declared, provider.Name);
                if (property.ValueType?.Members.Any(static member => member.ColumnDefault is not null) == true)
                    throw new SpoModelException(SpoModelException.ColumnDefaultInvalid,
                        CoreMessages.ModelColumnDefaultInvalid(entity.ClrName, property.ClrName, provider.Name, missing: false));
            }
        }

        RejectBrokenHierarchies(list);
        RejectUnpairedAssociations(list, ids);
        RejectRequiredReferenceCycles(list);
        RejectMisplacedContentProtection(list);
        RejectProtectedGeneratedKeys(list);
        RejectProtectedInHierarchies(list);
        RetentionDescriptionRules.Validate(list);
        RejectUnsupportedDelayed(list);
        RejectInvalidAliases(list);
        RetentionDescriptionRules.Validate(list);
        return new CompiledModel(new ReadOnlyCollection<EntityMetadata>(list), provider.MaxIdentifierLength, provider.MaxParameters)
        {
            SubjectPaths = SubjectPathResolver.Resolve(list),
            ProviderName = provider.Name,
        };
    }

    /// <summary>
    /// Refuses a model with a protected property when the data layer has no tenant key provider (SPO1333, card P1.F16.3c): fail closed, since
    /// nothing could encrypt its values.
    /// </summary>
    /// <param name="hasProvider">Whether the data layer has a tenant key provider.</param>
    public void RejectMissingTenantKeys(bool hasProvider)
    {
        if (hasProvider)
            return;
        foreach (var entity in Entities)
            if (FirstProtected(entity) is { } property)
                throw new SpoModelException(SpoModelException.TenantKeysMissing, CoreMessages.ModelTenantKeysMissing(entity.ClrName, property));
    }

    // The name of a protected property of the class, or of a protected member of a complex value type (which only hand-written metadata
    // can declare; the generator refuses it with SPO0111): either would be a column in plain text.
    private static string? FirstProtected(EntityMetadata entity)
    {
        foreach (var property in entity.Properties)
        {
            if (property.IsProtected)
                return property.ClrName;
            if (property.ValueType?.Members.FirstOrDefault(static m => m.IsProtected) is { } member)
                return property.ClrName + "." + member.ClrName;
        }
        // Card P1.F5d.11: a file property whose file's content is encrypted needs the keys just like a protected column.
        return entity.Associations.FirstOrDefault(static a => a.ContentProtection is not null)?.Name;
    }

    // Card P1.F5d.11: content protection (which only hand-written metadata can misplace; the generator refuses it with SPO0109) stands on a
    // reference to a file, and declares nothing a file's content cannot honour: a search hash or a retention of its own.
    private static void RejectMisplacedContentProtection(EntityMetadata[] list)
    {
        foreach (var entity in list)
            foreach (var association in entity.Associations)
                if (association.ContentProtection is { } protection
                    && (!Files.FileOwnership.IsFileReference(association) || association.ForeignKeyFieldNumbers.Count != 1 || protection.Searchable
                        || protection.Purpose is not null || protection.Retention is not null || protection.RetentionFrom is not null))
                    throw Files.FileErrors.Registration(SpoModelException.FileDeclarationMisplaced, entity.ClrName + "." + association.Name);
    }

    // D-93, card P1.F16.4: protected fields are written and read on the boxed way of a class with one table; a class of an inheritance hierarchy has
    // several tables and a dispatched read, which this card does not cover, so it is refused instead of stored in an untested way.
    private static void RejectProtectedInHierarchies(EntityMetadata[] list)
    {
        if (!Array.Exists(list, static e => e.Hierarchy is not null))
            return;
        var inHierarchy = new HashSet<EntityId>();
        foreach (var entity in list)
            if (entity.Hierarchy is { } hierarchy)
            {
                inHierarchy.Add(entity.Id);
                inHierarchy.Add(hierarchy.ParentId);
                inHierarchy.Add(hierarchy.RootId);
            }
        foreach (var entity in list)
            if (inHierarchy.Contains(entity.Id) && FirstProtected(entity) is { } property)
                throw new SpoModelException(SpoModelException.ProtectedInHierarchy, CoreMessages.ModelProtectedInHierarchy(entity.ClrName, property));
    }

    // D-76, card P1.F5e.1: a delayed property is loaded by the getter the generator writes. Card P1.F5e.5: a class of an inheritance hierarchy may have one; the
    // one case its reads cannot keep apart (a column name two classes share) is refused when the model binds its tables (SpoModel, SPO1452).
    // Card P1.F5e.2a: the generator checks an alias, hand-written metadata is checked here. The inputs must be plain stored columns, so a query never has to calculate on the client.
    private static void RejectInvalidAliases(EntityMetadata[] list)
    {
        Dictionary<EntityId, EntityMetadata>? byId = null;
        foreach (var entity in list)
        {
            var names = new HashSet<string>(entity.Properties.Select(static p => p.ClrName), StringComparer.Ordinal);
            foreach (var alias in entity.Aliases)
            {
                if (!names.Add(alias.Name))
                    throw new SpoModelException(SpoModelException.AliasNameClash, CoreMessages.ModelAliasNameClash(entity.ClrName, alias.Name));
                System.Linq.Expressions.LambdaExpression? tree;
                try
                {
                    tree = alias.Create();
                }
#pragma warning disable CA1031 // Any failure of the factory means the declaration is broken; the model is refused with one code.
                catch (Exception)
#pragma warning restore CA1031
                {
                    tree = null;
                }
                if (tree is null || tree.Parameters.Count != 1 || tree.ReturnType != alias.Type)
                    throw new SpoModelException(SpoModelException.AliasInvalid, CoreMessages.ModelAliasInvalid(entity.ClrName, alias.Name));
                foreach (var input in alias.Inputs)
                    if (entity.Properties.FirstOrDefault(p => p.ClrName == input) is not { IsDelayed: false, IsProtected: false, ReferencedType: null, ValueType: null }
                        && !entity.Associations.Any(a => a.Kind == AssociationKind.Collection && a.Name == input))
                        throw new SpoModelException(SpoModelException.AliasInputNotStored, CoreMessages.ModelAliasInputNotStored(entity.ClrName, alias.Name, input));
            }
            // Card P1.F5e.5: a query over a derived class sees the aliases of the classes above it, so a name is one alias or one property along the chain.
            if (entity.Hierarchy is null)
                continue;
            if (byId is null)
            {
                byId = [];
                foreach (var other in list)
                    byId.TryAdd(other.Id, other);
            }
            for (var above = entity.Hierarchy; above is not null && byId.TryGetValue(above.ParentId, out var parent); above = parent.Hierarchy)
                foreach (var alias in parent.Aliases)
                    if (!names.Add(alias.Name))
                        throw new SpoModelException(SpoModelException.AliasNameClash, CoreMessages.ModelAliasNameClash(entity.ClrName, alias.Name));
        }
    }

    private static void RejectUnsupportedDelayed(EntityMetadata[] list)
    {
        // An inherited property's getter is its parent's, checked on the parent (a hierarchy is complete in a model, SPO1185).
        foreach (var entity in list)
            if (entity.Properties.FirstOrDefault(p => p.IsDelayed && !p.GuardsReads && entity.Hierarchy?.ParentFieldNumbers.Contains(p.Number) != true) is { } delayed)
                throw new SpoModelException(SpoModelException.DelayedNotGuarded, CoreMessages.ModelDelayedNotGuarded(entity.ClrName, delayed.ClrName));
    }

    // D-93, card P1.F16.1: a protected value is bound to its row's key, which a database-generated key does not give before the insert.
    private static void RejectProtectedGeneratedKeys(EntityMetadata[] list)
    {
        foreach (var entity in list)
            if (entity.KeyGeneratedByDatabase && FirstProtected(entity) is not null)
                throw new SpoModelException(SpoModelException.ProtectedGeneratedKey, CoreMessages.ModelProtectedGeneratedKey(entity.ClrName));
    }

    /// <summary>
    /// D-84, card P1.F2b.2: a derived class needs its parent and its root in the model (SPO1185), and its parent must be the version the derived
    /// class was generated against: the slot end and the field numbers it recorded equal the loaded parent's (SPO1184). Card P1.F2b.10: a
    /// class is company-owned exactly when its root is (SPO1192).
    /// </summary>
    private static void RejectBrokenHierarchies(EntityMetadata[] list)
    {
        if (!Array.Exists(list, static e => e.Hierarchy is not null))
            return;
        var byId = list.ToDictionary(static e => e.Id);
        foreach (var entity in list)
        {
            if (entity.Hierarchy is not { } hierarchy)
                continue;
            if (!byId.TryGetValue(hierarchy.ParentId, out var parent))
                throw new SpoModelException(SpoModelException.HierarchyIncomplete, CoreMessages.ModelHierarchyIncomplete(entity.ClrName, "its parent class"));
            if (!byId.TryGetValue(hierarchy.RootId, out var root) || root.Hierarchy is not null)
                throw new SpoModelException(SpoModelException.HierarchyIncomplete, CoreMessages.ModelHierarchyIncomplete(entity.ClrName, "its root class"));
            if (!byId.TryGetValue(hierarchy.TableId, out var holder) || (holder.Hierarchy is { Mode: SpoInheritance.ParentTable }))
                throw new SpoModelException(SpoModelException.HierarchyIncomplete, CoreMessages.ModelHierarchyIncomplete(entity.ClrName, "the class that holds its table"));
            // Card P1.F2b.10: the root decides whether the classes of its hierarchy are company-owned; their tables share its rows.
            if (entity.CompanyOwned != root.CompanyOwned)
                throw new SpoModelException(SpoModelException.HierarchyCompanyOwnedDiffers, CoreMessages.ModelHierarchyCompanyOwnedDiffers(entity.ClrName, root.ClrName));
            // The parent as loaded: its field numbers and, when it has generated row access, its slot end (the first slot after its fields).
            var numbers = parent.Properties.Select(static p => p.Number).ToHashSet();
            // A complex value type takes one slot per member (card P1.F2b.11), so the end is the last property's first slot plus its width.
            var slotEnd = parent.Rows is { } rows && rows.Slots.Count > 0
                ? rows.Slots.Count == parent.Properties.Count ? Enumerable.Range(0, rows.Slots.Count).Max(i => rows.Slots[i] + (parent.Properties[i].ValueType?.Members.Count ?? 1)) : rows.Slots.Max() + 1
                : -1;
            if (!numbers.SetEquals(hierarchy.ParentFieldNumbers) || (slotEnd >= 0 && slotEnd != hierarchy.ParentSlotEnd))
                throw new SpoModelException(SpoModelException.HierarchyParentChanged,
                    CoreMessages.ModelHierarchyParentChanged(entity.ClrName, parent.ClrName));
        }
    }

    /// <summary>The checks that need no provider: duplicate entity IDs, association pairs and cycles of required references (D-113).</summary>
    /// <remarks>Run by <c>SpoModelBuilder.Define</c>; <see cref="Build"/> runs them again when a definition is bound.</remarks>
    public static void ValidateGraph(EntityMetadata[] list)
    {
        ArgumentNullException.ThrowIfNull(list);
        var ids = new HashSet<EntityId>();
        foreach (var entity in list)
            if (!ids.Add(entity.Id))
                throw new SpoModelException(
                    SpoModelException.DuplicateEntityId, CoreMessages.ModelDuplicateEntityId(entity.Id.Value));
        RejectBrokenHierarchies(list);
        RejectUnpairedAssociations(list, ids);
        RejectRequiredReferenceCycles(list);
    }

    // D-83: the generator pairs the ends of an association inside one project; across projects only the model sees both. An association name
    // is unique in the model and has at most two ends, and each end points at the class of the other. A reference may stand alone; a
    // collection needs its other end on its target class: the reference that stores its link, or a collection (many-to-many).
    private static void RejectUnpairedAssociations(EntityMetadata[] list, HashSet<EntityId> ids)
    {
        var ends = new Dictionary<string, List<(EntityMetadata Entity, AssociationMetadata End)>>(StringComparer.Ordinal);
        var byId = new Dictionary<EntityId, EntityMetadata>();
        foreach (var entity in list)
            byId.TryAdd(entity.Id, entity);
        foreach (var entity in list)
            foreach (var end in entity.Associations)
            {
                // An end a derived class has from its parent is the parent's end (D-84).
                if (HierarchyEnds.IsInherited(entity, end, byId))
                    continue;
                if (!ends.TryGetValue(end.AssociationName, out var group))
                    ends[end.AssociationName] = group = [];
                group.Add((entity, end));
            }

        foreach (var (name, group) in ends)
        {
            var valid = group.Count switch
            {
                // A lone collection is left alone only when its target class is not in the model at all (it cannot be loaded then, as a
                // reference to such a class declares nothing); with the target present, its other end is missing.
                1 => group[0].End.Kind == AssociationKind.Reference || !ids.Contains(group[0].End.TargetEntityId),
                2 => PointAtEachOther(group[0], group[1]),
                _ => false,
            };
            if (!valid)
                throw new SpoModelException(SpoModelException.AssociationNotPaired, CoreMessages.ModelAssociationNotPaired(
                    name, string.Join(", ", group.Select(e => e.Entity.ClrName[(e.Entity.ClrName.LastIndexOf('.') + 1)..] + "." + e.End.Name))));
        }

        static bool PointAtEachOther((EntityMetadata Entity, AssociationMetadata End) a, (EntityMetadata Entity, AssociationMetadata End) b)
        {
            if (a.End.TargetEntityId != b.Entity.Id || b.End.TargetEntityId != a.Entity.Id)
                return false;
            // A collection names the field of the reference it is the other end of; a stale build of one project would name another.
            return LinkMatches(a.End, b.End) && LinkMatches(b.End, a.End);
        }

        static bool LinkMatches(AssociationMetadata collection, AssociationMetadata other) =>
            collection.Kind != AssociationKind.Collection
            || (other.Kind == AssociationKind.Collection
                ? collection.ForeignKeyFieldNumbers.Count == 0
                : collection.ForeignKeyFieldNumbers.SequenceEqual(other.ForeignKeyFieldNumbers));
    }

    // A reference whose foreign key cannot be null needs its target to exist first, so a cycle of such references has no insert order (D-63).
    // A cycle that passes through a nullable foreign key is allowed: the row with that key is saved after the others.
    private static void RejectRequiredReferenceCycles(EntityMetadata[] list)
    {
        var byId = list.ToDictionary(e => e.Id);
        IEnumerable<EntityMetadata> RequiredTargets(EntityMetadata entity) =>
            entity.Associations
                .Where(a => a.Kind == AssociationKind.Reference
                    && a.ForeignKeyFieldNumbers.All(n => entity.Properties.FirstOrDefault(p => p.Number == n) is { IsNullable: false }))
                .Select(a => byId.GetValueOrDefault(a.TargetEntityId))
                .OfType<EntityMetadata>();

        var done = new HashSet<EntityId>();
        var path = new List<EntityMetadata>();
        void Visit(EntityMetadata entity)
        {
            var at = path.FindIndex(e => e.Id == entity.Id);
            if (at >= 0)
            {
                var names = path.Skip(at).Append(entity).Select(e => e.ClrName[(e.ClrName.LastIndexOf('.') + 1)..]);
                throw new SpoModelException(SpoModelException.RequiredReferenceCycle, CoreMessages.ModelRequiredReferenceCycle(string.Join(" -> ", names)));
            }
            if (!done.Add(entity.Id))
                return;
            path.Add(entity);
            foreach (var target in RequiredTargets(entity))
                Visit(target);
            path.RemoveAt(path.Count - 1);
        }
        foreach (var entity in list)
            Visit(entity);
    }

    private static void RequireIdentifier(string name, int maxLength)
    {
        try
        {
            _ = new SqlIdentifier(name, maxLength);
        }
        catch (ArgumentException)
        {
            throw new SpoModelException(SpoModelException.InvalidName, CoreMessages.ModelInvalidName(name));
        }
    }
}
