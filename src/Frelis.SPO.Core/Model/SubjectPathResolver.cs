using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.Model;

/// <summary>Resolves the path to the data subject of every personal-data property against the whole model (D-93, card P1.F16.1).</summary>
/// <remarks>
/// The twin of the generator's search, which sees one compilation: a path through another assembly is resolved only here, and this
/// result, not <see cref="ProtectionMetadata.SubjectPath"/>, is the one to use. The subject is the object itself when its class is a data
/// subject; else the only path of at most three references to a data-subject class, which visits no class twice and starts at the
/// reference <see cref="ProtectionMetadata.SubjectVia"/> names when it is set. Keep the two searches alike.
/// </remarks>
internal static class SubjectPathResolver
{
    private const int MaxLength = 3;

    /// <summary>The field numbers of the references to the data subject, per class and personal-data field number.</summary>
    /// <remarks>
    /// A class that cannot be instantiated and has derived classes in the model is skipped when it has no path: it has no objects
    /// of its own, and each derived class is resolved by itself.
    /// </remarks>
    /// <exception cref="SpoModelException">A personal-data property has no path, several paths, or a <c>SubjectVia</c> that selects none or several (SPO1312).</exception>
    public static IReadOnlyDictionary<(EntityId Entity, int Field), IReadOnlyList<int>> Resolve(IReadOnlyList<EntityMetadata> entities)
    {
        var paths = new Dictionary<(EntityId, int), IReadOnlyList<int>>();
        if (!entities.Any(static e => e.Properties.Any(static p => p.Protection is { IsPersonalData: true })
            || e.Associations.Any(static a => a.ContentProtection is { IsPersonalData: true })))
            return paths;
        var byId = entities.ToDictionary(static e => e.Id);
        var parents = entities.Where(static e => e.Hierarchy is not null).Select(static e => e.Hierarchy!.ParentId).ToHashSet();
        foreach (var entity in entities)
        {
            foreach (var property in entity.Properties)
                if (property.Protection is { IsPersonalData: true } protection)
                    ResolveOne(entity, property.ClrName, property.Number, protection, byId, parents, paths);
            // Card P1.F5d.11: the content of a file property belongs to the subject of its owner; the path is kept under the reference's own
            // field number, which no protected column has (the reference's key is never encrypted).
            foreach (var association in entity.Associations)
                if (association.ContentProtection is { IsPersonalData: true } protection && association.ForeignKeyFieldNumbers.Count == 1)
                    ResolveOne(entity, association.Name, association.ForeignKeyFieldNumbers[0], protection, byId, parents, paths);
        }
        return paths;
    }

    private static void ResolveOne(EntityMetadata entity, string name, int number, ProtectionMetadata protection, Dictionary<EntityId, EntityMetadata> byId,
        HashSet<EntityId> parents, Dictionary<(EntityId, int), IReadOnlyList<int>> paths)
    {
        var via = protection.SubjectVia;
        if (IsSubject(entity, byId))
        {
            if (via is not null)
                throw Broken(CoreMessages.ModelSubjectViaInvalid(entity.ClrName, name, via, entity.ClrName));
            paths[(entity.Id, number)] = [];
            return;
        }

        var search = new Search(byId);
        var first = ReferencesOf(entity).Where(r => via is null || r.Name == via).ToList();
        search.Walk(entity, first, [], [entity.Id]);
        if (search.Found.Count == 1)
        {
            paths[(entity.Id, number)] = [.. search.Found[0].Select(static step => step.End.ForeignKeyFieldNumbers[0])];
            return;
        }
        var found = string.Join("; ", search.Found.Select(Describe));
        if (via is not null)
            throw Broken(CoreMessages.ModelSubjectViaInvalid(entity.ClrName, name, via, Listed(found)));
        if (search.Found.Count > 1)
            throw Broken(CoreMessages.ModelSubjectPathSeveral(entity.ClrName, name, found));
        if (entity.CreateInstance is null && parents.Contains(entity.Id))
            return;
        throw Broken(CoreMessages.ModelSubjectPathMissing(entity.ClrName, name,
            Listed(string.Join(", ", search.Reached)), Listed(string.Join(", ", search.Missing))));
    }

    private static string Listed(string names) => names.Length == 0 ? "-" : names;

    private static string Describe(IReadOnlyList<Step> path) =>
        string.Join(" -> ", path.Select(static s => s.From.ClrName + "." + s.End.Name)) + " -> " + path[^1].End.TargetClrType.FullName;

    private static SpoModelException Broken(string message) => new(SpoModelException.SubjectPathBroken, message);

    // A class derived from a data subject is one too, also when it was built against a version of the parent that was not.
    private static bool IsSubject(EntityMetadata entity, Dictionary<EntityId, EntityMetadata> byId)
    {
        for (var at = entity; at is not null; at = at.Hierarchy is { } h ? byId.GetValueOrDefault(h.ParentId) : null)
            if (at.IsDataSubject)
                return true;
        return false;
    }

    private static IEnumerable<AssociationMetadata> ReferencesOf(EntityMetadata entity) =>
        entity.Associations.Where(static a => a.Kind == AssociationKind.Reference && a.ForeignKeyFieldNumbers.Count == 1)
            .OrderBy(static a => a.ForeignKeyFieldNumbers[0]);

    private readonly record struct Step(EntityMetadata From, AssociationMetadata End);

    private sealed class Search(Dictionary<EntityId, EntityMetadata> byId)
    {
        public List<Step[]> Found { get; } = [];

        /// <summary>The classes the search reached, for the message of a path that does not exist.</summary>
        public SortedSet<string> Reached { get; } = new(StringComparer.Ordinal);

        /// <summary>The targets that are not in the model, where the search had to stop.</summary>
        public SortedSet<string> Missing { get; } = new(StringComparer.Ordinal);

        public void Walk(EntityMetadata from, IEnumerable<AssociationMetadata> ends, List<Step> path, HashSet<EntityId> visited)
        {
            foreach (var end in ends)
            {
                if (!byId.TryGetValue(end.TargetEntityId, out var target))
                {
                    Missing.Add(end.TargetClrType.FullName ?? end.TargetClrType.Name);
                    continue;
                }
                if (!visited.Add(target.Id))
                    continue;
                Reached.Add(target.ClrName);
                path.Add(new Step(from, end));
                if (IsSubject(target, byId))
                    Found.Add([.. path]);
                else if (path.Count < MaxLength)
                    Walk(target, ReferencesOf(target), path, visited);
                path.RemoveAt(path.Count - 1);
                visited.Remove(target.Id);
            }
        }
    }
}
