using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;

namespace Frelis.SPO.Generators.Registry;

/// <summary>Field numbers already used or reserved for a property in a persistent hierarchy.</summary>
internal sealed class FieldNumberScope(int minimum, HashSet<int> numbers, HashSet<int> liveOthers)
{
    public int Minimum { get; } = minimum;

    public HashSet<int> Numbers { get; } = numbers;

    public HashSet<int> LiveOthers { get; } = liveOthers;

    public static int? Next(int minimum, HashSet<int> unavailable, int upperExclusive = SpoMetadataGenerator.ReservedFieldNumbers)
    {
        var number = minimum;
        while (number < upperExclusive && unavailable.Contains(number))
            number++;
        return number < upperExclusive ? number : null;
    }

    public static FieldNumberScope Of(IPropertySymbol property, IEnumerable<INamedTypeSymbol> knownTypes, IEnumerable<IdRecord> records)
    {
        var owner = property.ContainingType;
        var hierarchy = HierarchyOf(owner);
        var fields = knownTypes.Where(type => HierarchyOf(type).Key == hierarchy.Key || HasAncestor(type, owner))
            .SelectMany(static type => BaseChain(type)).Concat(BaseChain(owner))
            .SelectMany(static type => type.GetMembers().OfType<IPropertySymbol>())
            .Where(static field => !field.IsStatic && !field.IsIndexer)
            .Select(static field => (Property: field, Number: DeclaredNumber(field)))
            .Where(static field => field.Number.HasValue).ToArray();
        var numbers = new HashSet<int>(fields.Select(static field => field.Number.GetValueOrDefault()));
        var liveOthers = new HashSet<int>(fields.Where(field => !SameField(field.Property, property))
            .Select(static field => field.Number.GetValueOrDefault()));

        var scopes = new HashSet<(string Name, string Assembly)> { (hierarchy.Key.Name, hierarchy.Key.Assembly) };
        if (RegistryIdOf(hierarchy.Symbol) is { } rootId)
            foreach (var old in records.OfType<EntityIdRecord>())
                if (old.Assembly == hierarchy.Key.Assembly && SameId(old.Id, rootId))
                    scopes.Add((old.Class, old.Assembly));
        // Retired numbers of a shared base stay reserved in every entity derived from it.
        foreach (var parent in BaseChain(owner).Skip(1).Where(SpoMetadataGenerator.IsBaseClassType))
        {
            var sharedRoot = SpoMetadataGenerator.RegistryRootOf(parent, sharedBase: true).OriginalDefinition;
            scopes.Add((TypeName(sharedRoot), sharedRoot.ContainingAssembly.Name));
        }
        var scopeNames = new HashSet<string>(scopes.Select(static scope => scope.Name), StringComparer.Ordinal);
        numbers.UnionWith(records.OfType<FieldIdRecord>().Where(record => record.RootAssembly is { } assembly
            ? scopes.Contains((record.Root, assembly)) : scopeNames.Contains(record.Root)).Select(static field => field.Number));

        var minimum = BaseChain(owner).Skip(1).Any(parent => SpoMetadataGenerator.IsPersistentParent(parent)
            && SpoMetadataGenerator.IsFrankenSpoOwned(parent, owner)) ? SpoMetadataGenerator.FirstExtensionFieldNumber : 1;
        return new(minimum, numbers, liveOthers);
    }

    public static IEnumerable<INamedTypeSymbol> KnownTypes(Compilation compilation, INamedTypeSymbol owner, CancellationToken cancellationToken)
    {
        var rootAssembly = HierarchyOf(owner).Symbol.ContainingAssembly;
        var source = RegistrySourceTypes.In(compilation.Assembly.GlobalNamespace, cancellationToken);
        if (SymbolEqualityComparer.Default.Equals(rootAssembly, compilation.Assembly))
            return source.Where(SpoMetadataGenerator.IsPersistentParent);

        var references = compilation.SourceModule.ReferencedAssemblySymbols.Where(assembly =>
            SymbolEqualityComparer.Default.Equals(assembly, rootAssembly)
            || assembly.Modules.Any(static module => module.ReferencedAssemblies.Any(static reference => reference.Name == "Frelis.SPO.Abstractions")));
        return source.Concat(references.SelectMany(assembly => RegistrySourceTypes.In(assembly.GlobalNamespace, cancellationToken)))
            .Where(SpoMetadataGenerator.IsPersistentParent);
    }

    public static bool SameId(string left, string right) => left == right || Guid.TryParse(left, out var a) && Guid.TryParse(right, out var b) && a == b;

    private static ((string Assembly, string Name) Key, INamedTypeSymbol Symbol) HierarchyOf(INamedTypeSymbol owner)
    {
        var root = SpoMetadataGenerator.RegistryRootOf(owner, SpoMetadataGenerator.IsBaseClassType(owner)).OriginalDefinition;
        return ((root.ContainingAssembly.Name, TypeName(root)), root);
    }

    private static string TypeName(INamedTypeSymbol type) => type.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);

    private static bool HasAncestor(INamedTypeSymbol type, INamedTypeSymbol owner) => BaseChain(type).Skip(1).Any(parent =>
        parent.ContainingAssembly.Name == owner.ContainingAssembly.Name && TypeName(parent.OriginalDefinition) == TypeName(owner.OriginalDefinition));

    private static IEnumerable<INamedTypeSymbol> BaseChain(INamedTypeSymbol owner)
    {
        for (INamedTypeSymbol? type = owner; type is not null; type = type.BaseType)
            yield return type;
    }

    private static string? RegistryIdOf(INamedTypeSymbol root) => SpoMetadataGenerator.IsBaseClassType(root) ? "clr:" + TypeName(root)
        : root.GetAttributes().FirstOrDefault(static attribute => attribute.AttributeClass?.ToDisplayString() == "Frelis.SPO.Abstractions.Metadata.SpoEntityAttribute")
            ?.ConstructorArguments.FirstOrDefault().Value as string;

    private static int? DeclaredNumber(IPropertySymbol property) => property.GetAttributes().FirstOrDefault(static field =>
        field.AttributeClass?.ToDisplayString() == SpoMetadataGenerator.FieldAttribute)?.ConstructorArguments.FirstOrDefault().Value as int?;

    private static bool SameField(IPropertySymbol left, IPropertySymbol right) => left.Name == right.Name
        && left.ContainingAssembly.Name == right.ContainingAssembly.Name && TypeName(left.ContainingType.OriginalDefinition) == TypeName(right.ContainingType.OriginalDefinition);
}
