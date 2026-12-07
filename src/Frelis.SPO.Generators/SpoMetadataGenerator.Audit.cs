using Microsoft.CodeAnalysis;

namespace Frelis.SPO.Generators;

public sealed partial class SpoMetadataGenerator
{
    private const string AuditAttribute = "Frelis.SPO.Abstractions.Metadata.SpoAuditAttribute";
    private const string AuditExcludeAttribute = "Frelis.SPO.Abstractions.Metadata.SpoAuditExcludeAttribute";
    private const string AuditMaskAttribute = "Frelis.SPO.Abstractions.Metadata.SpoAuditMaskAttribute";

    private const int AuditTreatmentMask = 3;
    private const int AuditTreatmentExclude = 6;

    private static int? AuditLevelOf(INamedTypeSymbol symbol)
    {
        foreach (var attribute in symbol.GetAttributes())
        {
            if (attribute.AttributeClass?.ToDisplayString() == AuditAttribute
                && attribute.ConstructorArguments.Length == 1
                && attribute.ConstructorArguments[0].Value is int level)
                return level;
        }
        return null;
    }

    private static int? AuditTreatmentOf(IPropertySymbol property)
    {
        var exclude = false;
        var mask = false;
        foreach (var attribute in property.GetAttributes())
        {
            var name = attribute.AttributeClass?.ToDisplayString();
            if (name == AuditExcludeAttribute)
                exclude = true;
            else if (name == AuditMaskAttribute)
                mask = true;
        }
        if (exclude)
            return AuditTreatmentExclude;
        if (mask)
            return AuditTreatmentMask;
        return null;
    }

    private static string AuditLevelExpression(int level) => level switch
    {
        0 => "global::Frelis.SPO.Abstractions.Audit.SpoAuditLevel.Basic",
        1 => "global::Frelis.SPO.Abstractions.Audit.SpoAuditLevel.Changes",
        2 => "global::Frelis.SPO.Abstractions.Audit.SpoAuditLevel.Values",
        3 => "global::Frelis.SPO.Abstractions.Audit.SpoAuditLevel.Security",
        4 => "global::Frelis.SPO.Abstractions.Audit.SpoAuditLevel.Reads",
        _ => "(global::Frelis.SPO.Abstractions.Audit.SpoAuditLevel)" + level.ToString(System.Globalization.CultureInfo.InvariantCulture),
    };

    private static string AuditTreatmentExpression(int treatment) => treatment switch
    {
        AuditTreatmentMask => "global::Frelis.SPO.Abstractions.Audit.SpoAuditTreatment.Mask",
        AuditTreatmentExclude => "global::Frelis.SPO.Abstractions.Audit.SpoAuditTreatment.Exclude",
        _ => "(global::Frelis.SPO.Abstractions.Audit.SpoAuditTreatment)" + treatment.ToString(System.Globalization.CultureInfo.InvariantCulture),
    };
}
