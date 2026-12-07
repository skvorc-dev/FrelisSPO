using Microsoft.CodeAnalysis;

namespace Frelis.SPO.Generators;

public sealed partial class SpoMetadataGenerator
{
    private const string NotClonedAttribute = "Frelis.SPO.Abstractions.Metadata.SpoNotClonedAttribute";

    private static bool IsNotCloned(IPropertySymbol property) => NavigationAttribute(property, NotClonedAttribute) is not null;

    private static void AnalyzeNotCloned(INamedTypeSymbol symbol, string displayName, LocationInfo classLocation,
        List<DiagnosticInfo> diagnostics, CancellationToken ct)
    {
        foreach (var property in symbol.GetMembers().OfType<IPropertySymbol>())
        {
            ct.ThrowIfCancellationRequested();
            if (IsNotCloned(property) && (property.Name == "Id" || NavigationAttribute(property, KeyOfAttribute) is not null))
                diagnostics.Add(new(Diagnostics.NotClonedOnKey, LocationOf(property, classLocation), Args(displayName, property.Name)));
        }
    }
}
