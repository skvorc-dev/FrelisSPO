using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Frelis.SPO.Generators;

// Named global query filters (D-128, card P1.F10.7b): [SpoGlobalFilter("name", CanIgnore = …)] on a static SpoFilter property of the entity
// class becomes GlobalFilterMetadata with a delegate to the property, so nothing is read by reflection at run time.
public sealed partial class SpoMetadataGenerator
{
    private const string GlobalFilterAttribute = "Frelis.SPO.Abstractions.Metadata.SpoGlobalFilterAttribute";
    private const string SpoFilterType = "Frelis.SPO.Abstractions.Query.SpoFilter";

    /// <summary>
    /// Reads the <c>[SpoGlobalFilter]</c> properties of the class. A filter with an error is reported at its attribute and left out, so one
    /// mistake gives one error. A name is unique on the class: an entity derives directly from a framework level (SPO0010), so its chain is the class itself.
    /// </summary>
    private static List<GlobalFilterModel> AnalyzeGlobalFilters(INamedTypeSymbol symbol, string displayName, LocationInfo classLocation,
        List<DiagnosticInfo> diagnostics, CancellationToken ct)
    {
        var filters = new List<GlobalFilterModel>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in symbol.GetMembers().OfType<IPropertySymbol>().OrderBy(p => p.Locations.FirstOrDefault()?.SourceSpan.Start ?? 0))
        {
            ct.ThrowIfCancellationRequested();
            if (GlobalFilterOf(property) is not { } attribute)
                continue;
            var syntax = attribute.ApplicationSyntaxReference?.GetSyntax(ct).GetLocation();
            var location = syntax is null ? classLocation : LocationInfo.From(syntax);

            var isFilterProperty = property.IsStatic && property.GetMethod is not null && !property.IsIndexer
                && property.Type.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString() == SpoFilterType;
            if (!isFilterProperty)
            {
                diagnostics.Add(new(Diagnostics.GlobalFilterNotAFilterProperty, location, Args(displayName, property.Name)));
                continue;
            }
            var name = attribute.ConstructorArguments.Length == 1 ? attribute.ConstructorArguments[0].Value as string : null;
            if (string.IsNullOrWhiteSpace(name))
            {
                diagnostics.Add(new(Diagnostics.GlobalFilterWithoutName, location, Args(displayName, property.Name)));
                continue;
            }
            if (!names.Add(name!)) // Safe: a null or blank name was reported above
            {
                diagnostics.Add(new(Diagnostics.GlobalFilterNameTwice, location, Args(displayName, name!)));
                continue;
            }
            var canIgnore = attribute.NamedArguments.FirstOrDefault(a => a.Key == "CanIgnore").Value.Value is true;
            filters.Add(new GlobalFilterModel(name!, canIgnore, property.Name));
        }
        return filters;
    }

    private static AttributeData? GlobalFilterOf(IPropertySymbol property) =>
        property.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == GlobalFilterAttribute);

    private static void RenderGlobalFilterMetadata(StringBuilder sb, EntityModel model)
    {
        if (model.GlobalFilters.Items.Length == 0)
            return;
        sb.Append("        GlobalFilters = new ").Append(MetadataNamespace).AppendLine(".GlobalFilterMetadata[]");
        sb.AppendLine("        {");
        foreach (var filter in model.GlobalFilters.Items)
            sb.Append("            new ").Append(MetadataNamespace).Append(".GlobalFilterMetadata(").Append(SymbolDisplay.FormatLiteral(filter.Name, quote: true)).Append(", ")
              .Append(filter.CanIgnore ? "true" : "false").Append(", static () => ").Append(model.Name).Append('.').Append(SetterCalls.Identifier(filter.PropertyName)).AppendLine("),");
        sb.AppendLine("        },");
    }
}
