using Microsoft.CodeAnalysis;

namespace Frelis.SPO.Generators;

public sealed partial class SpoMetadataGenerator
{
    private const string SecretAttribute = "Frelis.SPO.Abstractions.Metadata.SpoSecretAttribute";
    private const string SecretFieldExemptionAttribute = "Frelis.SPO.Abstractions.Metadata.SpoSecretFieldExemptionAttribute";
    private static readonly string[] SecretFieldSuffixes = ["Hash", "Secret", "Token", "Stamp", "Key", "Salt", "Code"];

    // The compile-time protection requirement applies to derived classes, independently of the entity's own change-sink metadata.
    private static bool IsSecurityRelevantHierarchy(INamedTypeSymbol symbol)
    {
        for (var type = symbol; type is not null; type = type.BaseType)
            if (NavigationAttribute(type, SecurityRelevantAttribute) is not null)
                return true;
        return false;
    }

    private static void AnalyzeSecretFields(INamedTypeSymbol symbol, string displayName, LocationInfo classLocation,
        List<DiagnosticInfo> diagnostics, CancellationToken ct)
    {
        var securityRelevant = IsSecurityRelevantHierarchy(symbol);
        for (INamedTypeSymbol? owner = symbol; owner is not null && IsPersistentParent(owner); owner = owner.BaseType)
        {
            var own = SymbolEqualityComparer.Default.Equals(owner, symbol);
            var sameAssembly = SymbolEqualityComparer.Default.Equals(owner.ContainingAssembly, symbol.ContainingAssembly);
            // A relevant ancestor in this compilation already checks its hierarchy. An external ancestor may have been built before this rule.
            if (!own && sameAssembly && (!securityRelevant || IsSecurityRelevantHierarchy(owner)))
                break;

            foreach (var property in owner.GetMembers().OfType<IPropertySymbol>().Where(p => p is { IsStatic: false, IsIndexer: false }))
            {
                ct.ThrowIfCancellationRequested();
                if (NavigationAttribute(property, FieldAttribute) is null)
                    continue;
                var explicitlySecret = NavigationAttribute(property, SecretAttribute) is not null;
                if (!own && sameAssembly && explicitlySecret)
                    continue; // Its declaring class already reports the explicit marker.
                if (!explicitlySecret && !(securityRelevant && SecretFieldSuffixes.Any(suffix => property.Name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))))
                    continue;

                var exemption = NavigationAttribute(property, SecretFieldExemptionAttribute);
                var valid = exemption is not null
                    ? exemption.ConstructorArguments.Length == 1 && exemption.ConstructorArguments[0].Value is string reason && !string.IsNullOrWhiteSpace(reason)
                    : HasExportExclude(property) && NavigationAttribute(property, AuditExcludeAttribute) is not null;
                if (!valid)
                    diagnostics.Add(new(Diagnostics.SecretFieldExclusions, own ? LocationOf(property, classLocation) : classLocation,
                        Args(displayName, property.Name)));
            }
        }
    }
}
