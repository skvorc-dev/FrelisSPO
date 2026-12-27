using Microsoft.CodeAnalysis;

namespace Frelis.SPO.Generators;

public sealed partial class SpoMetadataGenerator
{
    private const string SecretAttribute = "Frelis.SPO.Abstractions.Metadata.SpoSecretAttribute";
    private const string SecretFieldExemptionAttribute = "Frelis.SPO.Abstractions.Metadata.SpoSecretFieldExemptionAttribute";
    private static readonly string[] SecretFieldSuffixes = ["Hash", "Secret", "Token", "Stamp", "Key", "Salt", "Code"];

    // A class derived from a security-relevant class holds its rows too: a commit that changes them tells the sinks, and its fields need the same protection.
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
        // Activation refuses [SpoGdpr] on any class of an inheritance hierarchy (SPO1336), so the GDPR export exclusion is an
        // alternative only on a class without a persistent parent; a derived class and its inherited fields need [SpoExportExclude].
        var gdprExclusionAllowed = ChainParentOf(symbol) is null;
        for (INamedTypeSymbol? owner = symbol; owner is not null && IsPersistentParent(owner); owner = owner.BaseType)
        {
            var own = SymbolEqualityComparer.Default.Equals(owner, symbol);
            // A security-relevant ancestor already checked its fields. An ordinary ancestor becomes subject to the heuristic here.
            if (!own && (!securityRelevant || IsSecurityRelevantHierarchy(owner)))
                break;

            foreach (var property in owner.GetMembers().OfType<IPropertySymbol>().Where(p => p is { IsStatic: false, IsIndexer: false }))
            {
                ct.ThrowIfCancellationRequested();
                if (NavigationAttribute(property, FieldAttribute) is null)
                    continue;
                var explicitlySecret = NavigationAttribute(property, SecretAttribute) is not null;
                if (!own && explicitlySecret)
                    continue; // Its declaring class already reports the explicit marker.
                if (!explicitlySecret && !(securityRelevant && SecretFieldSuffixes.Any(suffix => property.Name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))))
                    continue;

                var exemptions = property.GetAttributes().Where(IsSecretFieldExemption).ToArray();
                var valid = exemptions.Length > 0
                    ? exemptions.Length == 1 && exemptions[0].ConstructorArguments.Length == 1 && HasExemptionReason(exemptions[0], 0)
                    : (HasExportExclude(property) || (gdprExclusionAllowed && ProtectionOf(property)?.ExportExclude == true)) && AuditTreatmentOf(property) == AuditTreatmentExclude;
                if (!valid && !own && !explicitlySecret && exemptions.Length == 0)
                    valid = symbol.GetAttributes().Any(attribute => IsSecretFieldExemption(attribute)
                        && attribute.ConstructorArguments.Length == 2 && attribute.ConstructorArguments[0].Value is string fieldName
                        && string.Equals(fieldName, property.Name, StringComparison.Ordinal) && HasExemptionReason(attribute, 1));
                if (!valid)
                    diagnostics.Add(new(Diagnostics.SecretFieldExclusions, own ? LocationOf(property, classLocation) : classLocation,
                        Args(displayName, property.Name)));
            }
        }
    }

    private static bool IsSecretFieldExemption(AttributeData attribute) =>
        attribute.AttributeClass?.ToDisplayString() == SecretFieldExemptionAttribute;

    private static bool HasExemptionReason(AttributeData attribute, int index) =>
        attribute.ConstructorArguments[index].Value is string reason && !string.IsNullOrWhiteSpace(reason);
}
