using Microsoft.CodeAnalysis;

namespace Frelis.SPO.Generators;

// Delayed properties (D-76, D-83, card P1.F5e.1): [SpoDelayed] on a generated partial property of a reference type or a nullable value type. The generator
// checks where the attribute stands and sets PropertyMetadata.IsDelayed; the getter it already writes asks the base class, which loads the value on the first read.
public sealed partial class SpoMetadataGenerator
{
    private const string DelayedAttribute = "Frelis.SPO.Abstractions.Metadata.SpoDelayedAttribute";

    /// <summary>The <c>Group</c> of a delayed property, or null when none is given or it is empty.</summary>
    private static string? DelayedGroupOf(IPropertySymbol property) =>
        GroupArgument(property) is { Length: > 0 } name && !string.IsNullOrWhiteSpace(name) ? name : null;

    private static string? GroupArgument(IPropertySymbol property) =>
        NavigationAttribute(property, DelayedAttribute)?.NamedArguments.FirstOrDefault(static a => a.Key == "Group").Value.Value as string;

    // Card P1.F5e.6: a group is shared by the delayed fields of the class and of the persistent classes it derives from; one field alone is no group.
    private static int DelayedInGroup(INamedTypeSymbol symbol, string group)
    {
        var count = 0;
        for (var type = symbol; type is not null; type = type.BaseType)
            count += type.GetMembers().OfType<IPropertySymbol>().Count(p => !p.IsStatic && IsDelayed(p) && DelayedGroupOf(p) == group);
        return count;
    }

    /// <summary>Whether the property carries <c>[SpoDelayed]</c>.</summary>
    private static bool IsDelayed(IPropertySymbol property) => NavigationAttribute(property, DelayedAttribute) is not null;

    /// <summary>The rules about <c>[SpoDelayed]</c> on the properties a class writes itself (SPO0144–SPO0149, SPO0181 on a base class).</summary>
    private static void AnalyzeDelayed(INamedTypeSymbol symbol, string displayName, LocationInfo classLocation, bool isBaseClass, List<DiagnosticInfo> diagnostics, CancellationToken ct)
    {
        foreach (var property in symbol.GetMembers().OfType<IPropertySymbol>().Where(p => p is { IsStatic: false, IsIndexer: false }))
        {
            ct.ThrowIfCancellationRequested();
            if (!IsDelayed(property))
                continue;
            var location = LocationOf(property, classLocation);
            var where = Args(displayName, property.Name);
            // Card P1.F5e.8b: a base class has no slot of its own for a delayed value, so it is refused rather than stored as an ordinary column.
            if (isBaseClass)
                diagnostics.Add(new(Diagnostics.DelayedOnBaseClass, location, where));
            else if (property.Name == "Id")
                diagnostics.Add(new(Diagnostics.DelayedOnId, location, where));
            else if (NavigationAttribute(property, FieldAttribute) is null)
                diagnostics.Add(new(Diagnostics.DelayedNotAField, location, where));
            else if (NavigationAttribute(property, AssociationAttribute) is not null || NavigationAttribute(property, KeyOfAttribute) is not null)
                diagnostics.Add(new(Diagnostics.DelayedOnReference, location, where));
            else if (NavigationAttribute(property, SequentialAttribute) is not null)
                diagnostics.Add(new(Diagnostics.DelayedOnSequential, location, where));
            else if (ValueTypeSymbolOf(property.Type) is not null
                || (property.Type.IsValueType && property.Type.OriginalDefinition.SpecialType != SpecialType.System_Nullable_T))
                // The default value of a slot that was not read would look like data, so only a type that has null is allowed.
                diagnostics.Add(new(Diagnostics.DelayedUnsupportedType, location, Args(displayName, property.Name, property.Type.ToDisplayString())));
            else if (!property.IsPartialDefinition || property.PartialImplementationPart is not null)
                diagnostics.Add(new(Diagnostics.DelayedNotGenerated, location, where));
            else if (GroupArgument(property) is { } named && string.IsNullOrWhiteSpace(named))
                diagnostics.Add(new(Diagnostics.DelayedGroupEmptyName, location, where));
            else if (DelayedGroupOf(property) is { } group && DelayedInGroup(symbol, group) < 2)
                diagnostics.Add(new(Diagnostics.DelayedGroupOfOne, location, Args(displayName, property.Name, group)));
        }
    }
}
