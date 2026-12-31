using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Frelis.SPO.Generators;

/// <summary>
/// Checks audit trail attribute combinations and data-subject key advice at build time (D-92, card P1.F15.1):
/// <c>SPO0128</c> (<c>[SpoAuditExclude]</c> with <c>[SpoAuditMask]</c>),
/// <c>SPO0129</c> (<c>[SpoAuditMask]</c> redundant on <c>[SpoGdpr]</c>/<c>[SpoPrivacy]</c>), and
/// <c>SPO0130</c> (<c>[SpoDataSubject]</c> class with a <c>string</c> key).
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class AuditAttributeAnalyzer : DiagnosticAnalyzer
{
    private const string AuditExcludeAttribute = "Frelis.SPO.Abstractions.Metadata.SpoAuditExcludeAttribute";
    private const string AuditMaskAttribute = "Frelis.SPO.Abstractions.Metadata.SpoAuditMaskAttribute";
    private const string GdprAttribute = "Frelis.SPO.Abstractions.Metadata.SpoGdprAttribute";
    private const string PrivacyAttribute = "Frelis.SPO.Abstractions.Metadata.SpoPrivacyAttribute";
    private const string DataSubjectAttribute = "Frelis.SPO.Abstractions.Metadata.SpoDataSubjectAttribute";

    /// <inheritdoc/>
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        [Diagnostics.AuditExcludeAndMask, Diagnostics.AuditMaskOnProtected, Diagnostics.DataSubjectStringKey];

    /// <inheritdoc/>
    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSymbolAction(AnalyzeProperty, SymbolKind.Property);
        context.RegisterSymbolAction(AnalyzeNamedType, SymbolKind.NamedType);
    }

    private static void AnalyzeProperty(SymbolAnalysisContext context)
    {
        var property = (IPropertySymbol)context.Symbol;
        var hasExclude = false;
        var hasMask = false;
        var hasProtected = false;
        foreach (var attribute in property.GetAttributes())
        {
            var name = attribute.AttributeClass?.ToDisplayString();
            if (name == AuditExcludeAttribute)
                hasExclude = true;
            else if (name == AuditMaskAttribute)
                hasMask = true;
            else if (name is GdprAttribute or PrivacyAttribute)
                hasProtected = true;
        }

        if (hasExclude && hasMask)
        {
            context.ReportDiagnostic(Diagnostic.Create(
                Diagnostics.AuditExcludeAndMask,
                property.Locations.FirstOrDefault() ?? Location.None,
                property.Name,
                property.ContainingType.Name));
        }
        else if (hasMask && hasProtected)
        {
            context.ReportDiagnostic(Diagnostic.Create(
                Diagnostics.AuditMaskOnProtected,
                property.Locations.FirstOrDefault() ?? Location.None,
                property.Name,
                property.ContainingType.Name));
        }
    }

    private static void AnalyzeNamedType(SymbolAnalysisContext context)
    {
        var symbol = (INamedTypeSymbol)context.Symbol;
        if (symbol.TypeKind != TypeKind.Class)
            return;
        if (!symbol.GetAttributes().Any(static a => a.AttributeClass?.ToDisplayString() == DataSubjectAttribute))
            return;

        // Walk base types looking for SPOLiteObject<string> / SPOObject<string> (or an Id property of type string).
        for (var current = symbol.BaseType; current is not null; current = current.BaseType)
        {
            if (current.IsGenericType && current.TypeArguments.Length == 1
                && current.TypeArguments[0].SpecialType == SpecialType.System_String
                && current.Name is "SPOLiteObject" or "SPOObject")
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    Diagnostics.DataSubjectStringKey,
                    symbol.Locations.FirstOrDefault() ?? Location.None,
                    symbol.Name));
                return;
            }
        }
    }
}
