using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Frelis.SPO.Generators;

public sealed partial class SpoMetadataGenerator
{
    private const string ColumnDefaultAttribute = "Frelis.SPO.Abstractions.Metadata.SpoColumnDefaultAttribute";

    private static AttributeData? DefaultAttributeOf(IPropertySymbol property) =>
        property.GetAttributes().FirstOrDefault(static a => a.AttributeClass?.ToDisplayString() == ColumnDefaultAttribute);

    private static (string? Sqlite, string? PostgreSql, string? SqlServer)? ColumnDefaultOf(IPropertySymbol property)
    {
        if (DefaultAttributeOf(property) is not { } attribute)
            return null;
        string? Value(string name) => attribute.NamedArguments.FirstOrDefault(pair => pair.Key == name).Value.Value as string;
        return (Value("Sqlite"), Value("PostgreSql"), Value("SqlServer"));
    }

    private static string QuoteSql(string? text) => text is null ? "null" : SymbolDisplay.FormatLiteral(text, quote: true);

    private static void ReportColumnDefaults(INamedTypeSymbol symbol, string entityName, bool nonPersistent,
        List<DiagnosticInfo> diagnostics, List<DiagnosticInfo> warnings, LocationInfo fallback)
    {
        foreach (var property in symbol.GetMembers().OfType<IPropertySymbol>())
        {
            if (DefaultAttributeOf(property) is null)
                continue;
            var where = entityName + "." + property.Name;
            var location = property.Locations.Length > 0 ? LocationInfo.From(property.Locations[0]) : fallback;
            var hasField = property.GetAttributes().Any(static a => a.AttributeClass?.ToDisplayString() == FieldAttribute);
            if (nonPersistent || !hasField || property.IsStatic)
                diagnostics.Add(new(Diagnostics.ColumnDefaultPlacement, location, Args(where)));
            else
                warnings.Add(new(Diagnostics.TrustedColumnDefault, location, Args(where)));
        }
    }
}
