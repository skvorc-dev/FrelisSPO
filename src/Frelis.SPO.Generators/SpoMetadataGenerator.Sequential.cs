using System.Collections.Immutable;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Frelis.SPO.Generators;

// Sequential numbers (D-87, card P1.F8.1): [SpoSequential] on a field becomes SequentialMetadata on its PropertyMetadata, and the
// class gets a typed helper that names a series. The generator only describes the property; the commit assigns the number.
public sealed partial class SpoMetadataGenerator
{
    private const string SequentialAttribute = "Frelis.SPO.Abstractions.Metadata.SpoSequentialAttribute";
    private const int MaxSeriesFields = 4;

    /// <summary>
    /// Reads <c>[SpoSequential]</c> on the properties of the class and marks the fields that carry it. A property with an error is
    /// reported at the property and stays an ordinary field, so one mistake gives one error.
    /// </summary>
    private static void AnalyzeSequentials(INamedTypeSymbol symbol, string displayName, LocationInfo classLocation, List<PropertyModel> ownProperties,
        List<PropertyModel> inheritedProperties, Dictionary<string, INamedTypeSymbol> storedBy, List<DiagnosticInfo> diagnostics, CancellationToken ct)
    {
        foreach (var member in symbol.GetMembers())
        {
            ct.ThrowIfCancellationRequested();
            if (member is not IPropertySymbol { IsStatic: false, IsIndexer: false } property)
                continue;
            var attribute = property.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == SequentialAttribute);
            if (attribute is null)
                continue;
            var location = property.Locations.Length > 0 ? LocationInfo.From(property.Locations[0]) : classLocation;

            // The number is a stored field of the class itself: not Id, not a view of a reference's key, not an unmapped property.
            var isField = property.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == FieldAttribute);
            var isKeyView = property.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == KeyOfAttribute);
            if (!isField || isKeyView || property.Name == "Id")
            {
                diagnostics.Add(new(Diagnostics.SequentialNotAField, location, Args(displayName, property.Name)));
                continue;
            }
            var index = ownProperties.FindIndex(p => p.Name == property.Name);
            if (index < 0)
                continue; // the field itself was refused, with its own error
            var field = ownProperties[index];
            if (field.Reference is not null || field.EnumUnderlyingTypeExpression is not null || field.ClrTypeExpression is not ("int" or "long"))
            {
                diagnostics.Add(new(Diagnostics.SequentialWrongType, location, Args(displayName, property.Name, property.Type.ToDisplayString())));
                continue;
            }

            var valid = true;
            var seriesBy = attribute.NamedArguments.FirstOrDefault(a => a.Key == "SeriesBy").Value;
            var names = seriesBy.Kind == TypedConstantKind.Array && !seriesBy.IsNull
                ? seriesBy.Values.Select(v => v.Value as string ?? string.Empty).ToList()
                : new List<string>();
            if (names.Count > MaxSeriesFields)
            {
                diagnostics.Add(new(Diagnostics.SeriesTooManyFields, location, Args(displayName, property.Name, names.Count.ToString(System.Globalization.CultureInfo.InvariantCulture))));
                valid = false;
            }

            var numbers = new List<int>();
            var parameters = new List<SeriesParameter>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var name in names)
            {
                if (name == property.Name || !seen.Add(name))
                {
                    diagnostics.Add(new(Diagnostics.SeriesFieldTwice, location, Args(displayName, property.Name, name)));
                    valid = false;
                    continue;
                }
                var series = ownProperties.FirstOrDefault(p => p.Name == name) ?? inheritedProperties.FirstOrDefault(p => p.Name == name);
                if (series is null)
                {
                    diagnostics.Add(new(Diagnostics.SeriesFieldUnknown, location, Args(displayName, property.Name, name)));
                    valid = false;
                }
                else if (series.IsNullable || !IsSeriesType(series))
                {
                    diagnostics.Add(new(Diagnostics.SeriesFieldUnsupported, location, Args(displayName, property.Name, name)));
                    valid = false;
                }
                // D-84, card P1.F2b.10: the counter reads the highest number of its series in one table; Id is in every table of the class.
                else if (name != "Id" && storedBy.TryGetValue(name, out var seriesTable) && storedBy.TryGetValue(property.Name, out var numberTable)
                    && !SymbolEqualityComparer.Default.Equals(seriesTable, numberTable))
                {
                    diagnostics.Add(new(Diagnostics.SeriesFieldInOtherTable, location,
                        Args(displayName, property.Name, name, seriesTable.ToDisplayString(), numberTable.ToDisplayString())));
                    valid = false;
                }
                else
                {
                    numbers.Add(series.Number);
                    parameters.Add(new SeriesParameter(ParameterName(name, parameters), series.ClrTypeExpression, series.ClrTypeExpression == "string"));
                }
            }

            var assignWhen = attribute.NamedArguments.FirstOrDefault(a => a.Key == "AssignWhen").Value.Value as string;
            if (string.IsNullOrEmpty(assignWhen))
                assignWhen = null;
            else if (!IsReadableBool(symbol, assignWhen!))
            {
                diagnostics.Add(new(Diagnostics.AssignWhenNotBool, location, Args(displayName, property.Name, assignWhen!)));
                valid = false;
            }

            if (valid)
                ownProperties[index] = field with { Sequential = new SequentialModel(new(numbers.ToImmutableArray()), new(parameters.ToImmutableArray()), assignWhen) };
        }
    }

    // A series value is turned into a key from the CLR value (card P1.F8.2b), so only types with one exact text form take part.
    // A reference is its target's key in the column, but the property is an object: it is not a series field.
    private static bool IsSeriesType(PropertyModel property) =>
        property.Reference is null
        && (property.EnumUnderlyingTypeExpression is not null
            || property.ClrTypeExpression is "string" or "bool" or "int" or "long" or "global::System.Guid" or "global::System.DateOnly");

    // An instance property of type bool with a getter, on the class or, where the generated code can reach it, on a base class.
    private static bool IsReadableBool(INamedTypeSymbol symbol, string name)
    {
        for (var type = symbol; type is not null && type.SpecialType != SpecialType.System_Object; type = type.BaseType)
        {
            foreach (var member in type.GetMembers(name))
            {
                if (member is IPropertySymbol { IsStatic: false, IsIndexer: false, GetMethod: not null, Type.SpecialType: SpecialType.System_Boolean } found
                    && (SymbolEqualityComparer.Default.Equals(type, symbol) || found.DeclaredAccessibility != Accessibility.Private))
                    return true;
            }
        }
        return false;
    }

    // The helper's parameter is the property name with a lower-case first letter; two names that differ only there get a number.
    private static string ParameterName(string property, List<SeriesParameter> taken)
    {
        var name = char.ToLowerInvariant(property[0]) + property.Substring(1);
        var candidate = name;
        for (var i = 2; taken.Any(p => p.Name == candidate); i++)
            candidate = name + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return candidate;
    }

    // The condition is read through a generated delegate, so Core never reflects over the entity (D-107).
    private static string SequentialExpression(SequentialModel sequential, string entityName)
    {
        var numbers = sequential.SeriesNumbers.Items.Length == 0
            ? "global::System.Array.Empty<int>()"
            : "new int[] { " + string.Join(", ", sequential.SeriesNumbers.Items) + " }";
        var assignWhen = sequential.AssignWhen is null ? string.Empty : $", static o => (({entityName})o).{SetterCalls.Identifier(sequential.AssignWhen)}";
        return $"new {MetadataNamespace}.SequentialMetadata({numbers}{assignWhen})";
    }

    /// <summary>
    /// One static helper per sequential property, <c>&lt;Property&gt;Series(…)</c>: its parameters are the series fields in
    /// <c>SeriesBy</c> order with their types, and it returns the <c>SpoSeries</c> that names the series.
    /// </summary>
    private static void RenderSeriesHelpers(StringBuilder sb, EntityModel model)
    {
        if (model.Id is not { } id)
            return;
        foreach (var p in model.Properties.Items.Where(p => p.Sequential is not null))
        {
            var sequential = p.Sequential!;
            var parameters = sequential.Parameters.Items;
            sb.AppendLine();
            sb.Append("    /// <summary>The series of <see cref=\"").Append(p.Name).Append("\"/> for the given values of its series fields").AppendLine(".</summary>");
            sb.Append("    public static global::").Append(EntitiesNamespace).Append(".SpoSeries ").Append(p.Name).Append("Series(")
              .Append(string.Join(", ", parameters.Select(a => a.TypeExpression + " " + SetterCalls.Identifier(a.Name)))).AppendLine(")");
            sb.AppendLine("    {");
            foreach (var a in parameters.Where(a => a.IsReferenceType))
                sb.Append("        global::System.ArgumentNullException.ThrowIfNull(").Append(SetterCalls.Identifier(a.Name)).AppendLine(");");
            sb.Append("        return new global::").Append(EntitiesNamespace).Append(".SpoSeries(new ").Append(MetadataNamespace)
              .Append(".EntityId(new global::System.Guid(\"").Append(id.ToString("D")).Append("\")), ")
              .Append(p.Number.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append(", ");
            sb.Append(parameters.Length == 0
                ? "global::System.Array.Empty<object>()"
                : "new object[] { " + string.Join(", ", parameters.Select(a => SetterCalls.Identifier(a.Name))) + " }");
            sb.AppendLine(");");
            sb.AppendLine("    }");
        }
    }
}
