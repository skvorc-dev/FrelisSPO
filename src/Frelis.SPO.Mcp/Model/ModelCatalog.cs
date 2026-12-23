using System.Reflection;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.CodeFixes;
using Frelis.SPO.Generators.Registry;

namespace Frelis.SPO.Mcp.Model;

internal sealed class ModelCatalog(ModelInputs inputs)
{
    private readonly Lazy<ModelInputs.LoadedModel> model = new(inputs.Load);

    internal ModelInputs.LoadedModel Configured => model.Value;

    internal object List()
    {
        var definition = model.Value.Definition;
        return new
        {
            entities = Entities(model.Value).OrderBy(static entity => entity.ClrName, StringComparer.Ordinal).Select(static entity => new
            {
                name = entity.ClrName,
                id = entity.Id.Value,
                persistent = entity.IsPersistent,
                hierarchyRoot = entity.Hierarchy?.RootId.Value,
                fields = entity.Properties.OrderBy(static property => property.Number)
                    .Select(static property => new { property.Number, name = property.ClrName, type = property.ClrType.FullName, nullable = property.IsNullable })
                    .ToArray(),
            }).ToArray(),
            views = definition.Views.OrderBy(static view => view.ClrName, StringComparer.Ordinal).Select(static view => new
            {
                name = view.ClrName,
                id = view.Id.Value,
                fields = view.Properties.Select(static property => new { name = property.Name, type = property.ClrType.FullName, nullable = property.IsNullable })
                    .ToArray(),
            }).ToArray(),
        };
    }

    internal object Validate()
    {
        _ = model.Value;
        return new { valid = true };
    }

    internal object NewEntityId()
    {
        var unavailable = Registry().Records.Items.OfType<EntityIdRecord>()
            .Select(static entry => Guid.TryParse(entry.Id, out var id) ? id : Guid.Empty)
            .ToHashSet();
        if (inputs.AssemblyPath is not null)
        {
            unavailable.UnionWith(Entities(model.Value).Select(static entity => entity.Id.Value));
            unavailable.UnionWith(model.Value.Definition.Views.Select(static view => view.Id.Value));
        }
        Guid candidate;
        do
        {
            candidate = Guid7.New(DateTimeOffset.UtcNow);
        }
        while (unavailable.Contains(candidate));
        return new { id = candidate };
    }

    internal object NextFieldNumber(string name)
    {
        var loaded = model.Value;
        var entities = Entities(loaded).ToArray();
        var matches = entities.Where(candidate => candidate.ClrName == name).Take(2).ToArray();
        var entity = matches.Length switch
        {
            0 => throw new ModelToolException("Choose an entity name returned by list_model."),
            1 => matches[0],
            _ => throw new ModelToolException("The selected entity name is ambiguous in the configured model."),
        };
        var rootId = entity.Hierarchy?.RootId ?? entity.Id;
        var root = entities.SingleOrDefault(candidate => candidate.Id == rootId)
            ?? throw new ModelToolException("The selected entity has no loaded hierarchy root.");
        var known = entities.Where(candidate => (candidate.Hierarchy?.RootId ?? candidate.Id) == rootId)
            .SelectMany(static candidate => candidate.Properties.Select(static property => property.Number)
                .Concat(candidate.Hierarchy?.ParentFieldNumbers ?? []))
            .ToHashSet();

        var registry = Registry();
        var ownerType = loaded.FindType(entity.ClrName);
        var rootType = loaded.FindType(root.ClrName);
        if (ownerType is null || rootType is null)
            throw new ModelToolException("The compiled CLR types for the selected entity and its root must be loaded.");

        var roots = new HashSet<(string Name, string Assembly)>
        {
            (root.ClrName, AssemblyName(rootType)),
        };
        foreach (var record in registry.Records.Items.OfType<EntityIdRecord>())
            if (Guid.TryParse(record.Id, out var id) && id == root.Id.Value && record.Assembly == AssemblyName(rootType))
                roots.Add((record.Class, record.Assembly));

        int minimum = 1;
        for (var parent = ownerType.BaseType; parent is not null; parent = parent.BaseType)
        {
            var sharedBase = parent.IsDefined(typeof(SpoBaseClassAttribute), inherit: false);
            var persistent = sharedBase || parent.IsDefined(typeof(SpoEntityAttribute), inherit: false);
            if (persistent && parent.Assembly != ownerType.Assembly && FieldNumberPolicy.IsFrameworkAssembly(AssemblyName(parent)))
                minimum = FieldNumberPolicy.ExtensionStart;
            if (sharedBase && parent.BaseType?.IsDefined(typeof(SpoBaseClassAttribute), inherit: false) != true
                && parent.FullName is { } parentName)
                roots.Add((parentName.Replace('+', '.'), AssemblyName(parent)));
        }
        foreach (var record in registry.Records.Items.OfType<FieldIdRecord>())
            if (record.RootAssembly is { } assembly ? roots.Contains((record.Root, assembly)) : roots.Any(root => root.Name == record.Root))
                known.Add(record.Number);

        int next = minimum;
        while (next < FieldNumberPolicy.ReservedStart && known.Contains(next))
            next++;
        if (next == FieldNumberPolicy.ReservedStart)
            throw new ModelToolException("No user field number is available in this hierarchy.");
        return new { entity = name, number = next };
    }

    private IdRegistry Registry()
    {
        if (inputs.RegistryPath is not { } path)
            return IdRegistry.Empty;

        string text;
        try
        {
            text = File.ReadAllText(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new ModelToolException("The configured ID registry could not be read.");
        }

        return IdRegistryReader.Read(text).Registry
            ?? throw new ModelToolException("The configured ID registry is malformed.", "SPO0097");
    }

    private static IEnumerable<EntityMetadata> Entities(ModelInputs.LoadedModel loaded) =>
        loaded.Definition.Entities.Concat(loaded.Definition.NonPersistentEntities);

    private static string AssemblyName(Type type) => type.Assembly.GetName().Name ?? string.Empty;
}
