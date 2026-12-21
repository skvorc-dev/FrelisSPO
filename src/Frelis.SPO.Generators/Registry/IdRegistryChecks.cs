using System.Collections.Immutable;
using System.Globalization;
using Microsoft.CodeAnalysis;

namespace Frelis.SPO.Generators.Registry;

internal sealed record RegistryDeclaration(string Name, string Root, string RootAssembly, string? Id, LocationInfo Location, EquatableArray<RegistryField> Fields)
{
    /// <summary>The stable identity of <see cref="Root"/>, so a root renamed in a referenced assembly keeps its recorded fields.</summary>
    public string? RootId { get; init; }

    /// <summary>The roots of the shared bases this declaration derives from; their retired field numbers stay reserved here too.</summary>
    public EquatableArray<RegistryScope> SharedBaseRoots { get; init; }
}

internal sealed record RegistryScope(string Name, string Assembly);

internal sealed record RegistryField(string Name, int? Number, LocationInfo Location);

internal sealed record RegistryFinding(DiagnosticDescriptor Descriptor, IdRecord Record, LocationInfo? Location, LocationInfo? FieldLocation = null)
{
    public Diagnostic ToDiagnostic(string path, string assembly, DiagnosticSeverity severity, LocalizableString? advice)
    {
        var properties = ImmutableDictionary<string, string?>.Empty.Add("registryPath", path).Add("assembly", assembly);
        string subject, value;
        if (Record is EntityIdRecord entity)
        {
            (subject, value) = (entity.Class, entity.Id);
            properties = properties.Add("kind", "entity").Add("class", entity.Class).Add("id", entity.Id);
        }
        else if (Record is FieldIdRecord field)
        {
            (subject, value) = ($"{field.Owner}.{field.Name}", field.Number.ToString(CultureInfo.InvariantCulture));
            properties = properties.Add("kind", "field").Add("owner", field.Owner).Add("root", field.Root)
                .Add("name", field.Name).Add("number", value);
            if (field.RootAssembly is not null)
                properties = properties.Add("rootAssembly", field.RootAssembly);
        }
        else
        {
            throw new InvalidOperationException("Unknown registry record.");
        }
        object?[] args = advice is null ? [subject, value, assembly] : [subject, value, assembly, advice];
        return Diagnostic.Create(Descriptor, Location?.ToLocation() ?? Microsoft.CodeAnalysis.Location.Create(path, default, default),
            severity, FieldLocation is { } fieldLocation ? [fieldLocation.ToLocation()] : null, properties, args);
    }
}

/// <summary>Compares local declaration identities with one parsed registry without changing the source or the registry.</summary>
internal static class IdRegistryChecks
{
    public static EquatableArray<RegistryFinding> Check(IdRegistry registry, string assembly, IReadOnlyList<RegistryDeclaration> declarations, LocationInfo? fallback)
    {
        var findings = ImmutableArray.CreateBuilder<RegistryFinding>();
        var entities = registry.Records.Items.OfType<EntityIdRecord>().ToArray();
        var fields = registry.Records.Items.OfType<FieldIdRecord>().ToArray();
        var entitiesById = entities.ToLookup(entity => CanonicalId(entity.Id), StringComparer.Ordinal);
        var currentById = declarations.Where(static declaration => declaration.Id is not null).ToLookup(static declaration => declaration.Id, StringComparer.Ordinal);
        var currentByName = declarations.ToLookup(static declaration => declaration.Name, StringComparer.Ordinal);
        var currentRoots = declarations.Where(static declaration => declaration.RootId is not null)
            .ToLookup(static declaration => (declaration.RootAssembly, declaration.RootId), static declaration => declaration.Root);
        var historicalNames = entities.Where(static entity => entity.Status == IdRecordStatus.Active)
            .SelectMany(entity => (entity.Assembly == assembly ? currentById[CanonicalId(entity.Id)].Select(static declaration => declaration.Name) : [])
                .Concat(currentRoots[(entity.Assembly, CanonicalId(entity.Id))]).Select(current => (Historical: entity.Class, Current: current)))
            .Distinct().GroupBy(static entry => entry.Historical, StringComparer.Ordinal)
            .Where(static group => group.Count() == 1).ToDictionary(static group => group.Key, static group => group.Single().Current, StringComparer.Ordinal);
        string CurrentName(string name) => historicalNames.TryGetValue(name, out var current) ? current : name;

        var fieldsByRootAndNumber = fields.ToLookup(field => (CurrentName(field.Root), field.Number));
        var assembliesByRoot = entities.ToLookup(entity => CurrentName(entity.Class), static entity => entity.Assembly, StringComparer.Ordinal);
        // A same-named root in an unrelated assembly does not reserve the numbers of this hierarchy.
        // A field record names the assembly of its root, or none (an older file): then it counts for every root of that name.
        static bool Belongs(FieldIdRecord record, string rootAssembly) => record.RootAssembly is null || record.RootAssembly == rootAssembly;
        bool Owns(string root, string rootAssembly) => assembliesByRoot[root] is var registered
            && (!registered.Any() || registered.Contains(rootAssembly, StringComparer.Ordinal));
        foreach (var declaration in declarations)
        {
            if (declaration.Id is { } id)
            {
                var saved = entitiesById[id];
                // A former duplicate can be retired in one assembly without invalidating the active declaration in another.
                if (!saved.Any(entity => entity.Assembly == assembly && entity.Status == IdRecordStatus.Active))
                {
                    var descriptor = saved.Any(static entity => entity.Status == IdRecordStatus.Retired) ? Diagnostics.RegistryRetired : Diagnostics.RegistryMissing;
                    findings.Add(new(descriptor, new EntityIdRecord(id, declaration.Name, assembly, IdRecordStatus.Active, null), declaration.Location));
                }
            }
            var hasMatchingRoot = Owns(declaration.Root, declaration.RootAssembly);
            var sharedBaseRoots = declaration.SharedBaseRoots.Items.Where(scope => Owns(scope.Name, scope.Assembly)).ToArray();
            foreach (var field in declaration.Fields.Items)
            {
                if (field.Number is not { } number)
                    continue;
                var saved = hasMatchingRoot ? fieldsByRootAndNumber[(declaration.Root, number)]
                    .Where(entry => Belongs(entry, declaration.RootAssembly)).ToArray() : Array.Empty<FieldIdRecord>();
                var retired = saved.Any(static entry => entry.Status == IdRecordStatus.Retired) || sharedBaseRoots.Any(scope =>
                    fieldsByRootAndNumber[(scope.Name, number)].Any(entry => entry.Status == IdRecordStatus.Retired && Belongs(entry, scope.Assembly)));
                var descriptor = retired ? Diagnostics.RegistryRetired
                    : !saved.Any(entry => CurrentName(entry.Owner) == declaration.Name) ? Diagnostics.RegistryMissing : null;
                if (descriptor is not null)
                    findings.Add(new(descriptor, new FieldIdRecord(declaration.Name, declaration.Root, number, field.Name, IdRecordStatus.Active, null, declaration.RootAssembly),
                        declaration.Location, field.Location));
            }
        }

        foreach (var entity in entities)
            if (entity.Status == IdRecordStatus.Active && entity.Assembly == assembly && !currentById[CanonicalId(entity.Id)].Any()
                && !currentByName[entity.Class].Any(static declaration => declaration.Id is null))
                findings.Add(new(Diagnostics.RegistryStale, entity, fallback));

        // The entity records own the assembly information for fields. Leave a field with ambiguous ownership to those assemblies.
        var assembliesByOwner = entities.ToLookup(entity => CurrentName(entity.Class), static entity => entity.Assembly, StringComparer.Ordinal);
        foreach (var field in fields)
        {
            if (field.Status != IdRecordStatus.Active)
                continue;
            var owners = assembliesByOwner[CurrentName(field.Owner)].Distinct(StringComparer.Ordinal).Take(2).ToArray();
            if (owners.Length != 1 || owners[0] != assembly)
                continue;
            var declaration = currentByName[CurrentName(field.Owner)].FirstOrDefault();
            if (declaration is null || !declaration.Fields.Items.Any(current => current.Number == field.Number
                || current.Number is null && current.Name == field.Name))
                findings.Add(new(Diagnostics.RegistryStale, field, declaration?.Location ?? fallback));
        }
        return new(findings.ToImmutable());
    }

    /// <summary>The current names of the roots the stable identities stand for, so a record kept under an older name can be matched.</summary>
    public static ILookup<(string Assembly, string Id), string> CurrentNames(IEnumerable<(string Assembly, RegistryDeclaration Declaration)> owners)
    {
        var names = new List<((string Assembly, string Id) Key, string Name)>();
        foreach (var (assembly, declaration) in owners)
        {
            if (declaration.Id is { } id)
                names.Add(((assembly, CanonicalId(id)), declaration.Name));
            if (declaration.RootId is { } rootId)
                names.Add(((declaration.RootAssembly, CanonicalId(rootId)), declaration.Root));
        }
        return names.ToLookup(static entry => entry.Key, static entry => entry.Name);
    }

    /// <summary>
    /// Fills in the root assembly of the field records that have none, where the entity records name exactly one assembly for the
    /// root: a record whose root two assemblies register stays as it is, so it keeps counting for both. An entity recorded under an
    /// older name counts for the root it was renamed to, when <paramref name="currentNames"/> knows it by its stable identity.
    /// </summary>
    public static FieldIdRecord Attributed(FieldIdRecord record, IReadOnlyCollection<EntityIdRecord> entities,
        ILookup<(string Assembly, string Id), string>? currentNames = null)
    {
        if (record.RootAssembly is not null)
            return record;
        var assemblies = entities.Where(entity => entity.Class == record.Root
                || currentNames is not null && currentNames[(entity.Assembly, CanonicalId(entity.Id))].Contains(record.Root))
            .Select(static entity => entity.Assembly).Distinct(StringComparer.Ordinal).Take(2).ToArray();
        return assemblies.Length == 1 ? record with { RootAssembly = assemblies[0] } : record;
    }

    private static string CanonicalId(string id) => Guid.TryParse(id, out var guid) ? guid.ToString("D") : id;
}
