using System.Collections.Immutable;
using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Frelis.SPO.Generators;

// What a protected field says about its purpose and its retention (D-94, card P1.F17.1, SPO0170-SPO0179). The generator only describes and checks;
// nothing here erases or reads data. Activation has a twin of the model-wide rules (RetentionDescriptionRules in Core), and the grammar below has a twin
// in Abstractions (SpoPurposeRules, SpoRetentionPeriod): a test keeps the copies in step.
public sealed partial class SpoMetadataGenerator
{
    private const string ExportExcludeAttribute = "Frelis.SPO.Abstractions.Metadata.SpoExportExcludeAttribute";
    private const int MaxPurposeLength = 64;
    private const int MaxLegalBasis = 7;

    /// <summary>Whether the text is a purpose: ASCII letters, digits and single dots, one to 64 characters, no leading or trailing dot.</summary>
    internal static bool IsPurpose(string? text)
    {
        if (text is null || text.Length is 0 or > MaxPurposeLength || text[0] == '.' || text[text.Length - 1] == '.')
            return false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '.' ? text[i - 1] == '.' : !(c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9'))
                return false;
        }
        return true;
    }

    /// <summary>Whether the text is a retention period: <c>P&lt;n&gt;Y&lt;n&gt;M&lt;n&gt;D</c> or <c>P&lt;n&gt;W</c>, one to four ASCII digits each, longer than zero.</summary>
    internal static bool IsRetention(string? text)
    {
        if (text is null || text.Length < 3 || text[0] != 'P')
            return false;
        var at = 1;
        var seen = 0; // 0 nothing, 1 Y, 2 M, 3 D, 4 W
        var nonZero = false;
        while (at < text.Length)
        {
            var start = at;
            while (at < text.Length && text[at] is >= '0' and <= '9')
                at++;
            var digits = at - start;
            if (digits is 0 or > 4 || at >= text.Length)
                return false;
            if (text.Substring(start, digits).Any(static c => c != '0'))
                nonZero = true;
            var part = text[at++] switch { 'Y' => 1, 'M' => 2, 'D' => 3, 'W' => 4, _ => 0 };
            if (part == 0 || part <= seen || (part == 4 && seen != 0) || seen == 4)
                return false;
            seen = part;
        }
        return nonZero;
    }

    /// <summary>What is wrong with the purpose, the retention, the retention source and the legal basis one protection attribute writes.</summary>
    private static List<(DiagnosticDescriptor Descriptor, string[] Args)> RetentionProblems(IPropertySymbol property, bool isGdpr, CancellationToken ct)
    {
        var problems = new List<(DiagnosticDescriptor, string[])>();
        var attribute = NavigationAttribute(property, isGdpr ? GdprAttribute : PrivacyAttribute);
        if (attribute is null)
            return problems;
        string? Text(string name) => attribute.NamedArguments.FirstOrDefault(a => a.Key == name).Value.Value as string;
        var purpose = Text("Purpose");
        var retention = Text("Retention");
        var from = Text("RetentionFrom");
        if (purpose is not null && !IsPurpose(purpose))
            problems.Add((Diagnostics.PurposeInvalid, [purpose]));
        if (retention is not null && !IsRetention(retention))
            problems.Add((Diagnostics.RetentionInvalid, [retention]));
        if (purpose is null && (retention is not null || !string.IsNullOrEmpty(from)))
            problems.Add((Diagnostics.RetentionNeedsPurpose, []));
        if (isGdpr)
        {
            var basis = attribute.NamedArguments.FirstOrDefault(a => a.Key == "LegalBasis").Value.Value;
            if (basis is int value && (value < 0 || value > MaxLegalBasis))
                problems.Add((Diagnostics.LegalBasisUndefined, [value.ToString(CultureInfo.InvariantCulture)]));
        }
        // [SpoPrivacy] has no RetentionFrom, so the compiler refuses the argument too; this says why.
        else if (attribute.ApplicationSyntaxReference?.GetSyntax(ct) is AttributeSyntax { ArgumentList: { } arguments }
            && arguments.Arguments.Any(a => a.NameEquals?.Name.Identifier.ValueText is "RetentionFrom" or "LegalBasis" or "ExportExclude"))
            problems.Add((Diagnostics.PrivacyRetentionFrom, []));
        return problems;
    }

    /// <summary>Whether <c>[SpoExportExclude]</c> stands where it has no meaning. Security hierarchies and explicitly marked secrets can declare the exclusion before an application makes a class a data subject.</summary>
    private static bool ExportExcludeProblem(INamedTypeSymbol symbol, IPropertySymbol property) =>
        NavigationAttribute(property, GdprAttribute) is not null || NavigationAttribute(property, PrivacyAttribute) is not null
        || NavigationAttribute(property, FieldAttribute) is null || NavigationAttribute(property, AssociationAttribute) is not null
        || (!IsBaseClassType(symbol) && !IsDataSubject(symbol) && !IsSecurityRelevantHierarchy(symbol) && NavigationAttribute(property, SecretAttribute) is null);

    private static bool HasExportExclude(IPropertySymbol property) => NavigationAttribute(property, ExportExcludeAttribute) is not null;

    /// <summary>
    /// Resolves the retention source of every protected field of a class, own and inherited, to its field number (SPO0173, SPO0174). The name is looked up from
    /// the class that declares the field upward, so a field of a base class never takes a date its derived classes add. A field whose declaration is wrong is
    /// left alone; an inherited field is reported by the class that declares it.
    /// </summary>
    private static void ResolveRetention(INamedTypeSymbol symbol, string displayName, LocationInfo classLocation, bool isLite, List<PropertyModel> properties,
        List<DiagnosticInfo> diagnostics, CancellationToken ct)
    {
        for (var i = 0; i < properties.Count; i++)
        {
            if (properties[i].Protection is not { } protection || (protection.Purpose is null && protection.Retention is null && protection.RetentionFrom is null))
                continue;
            var name = properties[i].Name;
            if (PropertyOfChain(symbol, name) is not { } property || ProtectionProblems(property, ct).Count > 0)
                continue;
            var own = SymbolEqualityComparer.Default.Equals(property.ContainingType, symbol);
            var location = own ? LocationOf(property, classLocation) : classLocation;
            if (protection.RetentionFrom is { } from)
            {
                var source = PropertyOfChain(property.ContainingType, from);
                var number = source is not null && IsStoredDateField(source) ? properties.FirstOrDefault(p => p.Name == from)?.Number : null;
                if (number is { } found)
                    properties[i] = properties[i] with { Protection = protection with { RetentionFromNumber = found } };
                else if (own)
                    diagnostics.Add(new(Diagnostics.RetentionSourceInvalid, location, Args(displayName, name, from)));
            }
            else if (isLite && own)
                diagnostics.Add(new(Diagnostics.RetentionNeedsCreatedAt, location, Args(displayName, name)));
        }
    }

    // A stored, unprotected field of one of the three date types: not a reference, a key, a complex value or a computed property.
    private static bool IsStoredDateField(IPropertySymbol source) =>
        NavigationAttribute(source, FieldAttribute) is not null
        && NavigationAttribute(source, AssociationAttribute) is null && NavigationAttribute(source, KeyOfAttribute) is null
        && NavigationAttribute(source, GdprAttribute) is null && NavigationAttribute(source, PrivacyAttribute) is null
        && ValueTypeSymbolOf(source.Type) is null
        && TryMapType(source.Type, out var typeExpression, out _, out var enumUnderlying, out _)
        && enumUnderlying is null
        && typeExpression is "global::System.DateTime" or "global::System.DateOnly" or "global::System.DateTimeOffset";

    /// <summary>
    /// One purpose has one retention and one legal basis, and no two purposes differ only by case (SPO0176, SPO0177), across the classes of this assembly; the
    /// classes of other assemblies meet at activation (SPO1470, SPO1471).
    /// </summary>
    private static void ReportPurposeClashes(SourceProductionContext context, ImmutableArray<EntityModel> models)
    {
        var first = new Dictionary<string, (string Where, string? Retention, int Basis)>(StringComparer.Ordinal);
        var folded = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var model in models.OrderBy(static m => m.DisplayName, StringComparer.Ordinal))
            foreach (var property in model.Properties.Items.Where(static p => p.Protection?.Purpose is not null).OrderBy(static p => p.Number))
            {
                var protection = property.Protection!;
                var purpose = protection.Purpose!;
                var where = model.DisplayName + "." + property.Name;
                if (folded.TryGetValue(purpose, out var other) && !string.Equals(other, purpose, StringComparison.Ordinal))
                    context.ReportDiagnostic(Diagnostic.Create(Diagnostics.PurposeCaseClash, model.ClassLocation.ToLocation(), model.DisplayName, property.Name, purpose, other));
                else
                    folded[purpose] = purpose;
                if (!first.TryGetValue(purpose, out var baseline))
                    first[purpose] = (where, protection.Retention, protection.LegalBasis);
                else if (!string.Equals(baseline.Retention, protection.Retention, StringComparison.Ordinal) || baseline.Basis != protection.LegalBasis)
                    context.ReportDiagnostic(Diagnostic.Create(Diagnostics.PurposeConflict, model.ClassLocation.ToLocation(), model.DisplayName, property.Name, purpose, baseline.Where));
            }
    }
}
