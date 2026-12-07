using System.Collections.Immutable;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Frelis.SPO.Generators;

// Declared indexes (D-130, card P1.F8.7): [SpoIndex] on the entity class becomes IndexMetadata, by field number.
public sealed partial class SpoMetadataGenerator
{
    private const string IndexAttribute = "Frelis.SPO.Abstractions.Metadata.SpoIndexAttribute";

    private static readonly string[] IndexConditionNames = ["None", "NotDeleted", "NotNull"];

    /// <summary>
    /// Reads the <c>[SpoIndex]</c> attributes of the class. An index with an error is reported at its attribute and left out, so one
    /// mistake gives one error.
    /// </summary>
    private static List<IndexModel> AnalyzeIndexes(INamedTypeSymbol symbol, string displayName, LocationInfo classLocation, List<PropertyModel> properties,
        IReadOnlyList<AssociationModel> associations, IReadOnlyList<KeyPropertyModel> keyProperties, bool softDeleteOff, List<DiagnosticInfo> diagnostics, List<DiagnosticInfo> warnings, CancellationToken ct)
    {
        var indexes = new List<IndexModel>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var attribute in symbol.GetAttributes())
        {
            ct.ThrowIfCancellationRequested();
            if (attribute.AttributeClass?.ToDisplayString() != IndexAttribute)
                continue;
            var syntax = attribute.ApplicationSyntaxReference?.GetSyntax(ct).GetLocation();
            var location = syntax is null ? classLocation : LocationInfo.From(syntax);

            // params string[]: one array argument; a null array or a null name is "nothing written".
            var listed = attribute.ConstructorArguments.Length == 1 && attribute.ConstructorArguments[0].Kind == TypedConstantKind.Array && !attribute.ConstructorArguments[0].IsNull
                ? attribute.ConstructorArguments[0].Values.Select(v => v.Value as string ?? string.Empty).ToList()
                : new List<string>();
            if (listed.Count == 0)
            {
                diagnostics.Add(new(Diagnostics.IndexWithoutProperties, location, Args(displayName)));
                continue;
            }

            var valid = true;
            var numbers = new List<int>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var written in listed)
            {
                // A reference is its stored field, and its [SpoKeyOf] property is a view of the same column: either name is the member,
                // both together are the same column twice (card P1.F8.7).
                var name = keyProperties.FirstOrDefault(k => k.Name == written)?.ReferenceName ?? written;
                if (associations.Any(a => a.Kind == "Collection" && a.Name == written))
                {
                    diagnostics.Add(new(Diagnostics.IndexOnCollection, location, Args(displayName, written)));
                    valid = false;
                    continue;
                }
                var property = properties.FirstOrDefault(p => p.Name == name);
                // "ShipTo.City" (card P1.F2b.12): a member of a complex value type, by its packed number as the migration snapshot names it.
                var memberNumber = property is null ? MemberPathNumber(properties, name) : null;
                if (memberNumber is { } packed)
                {
                    if (!seen.Add(name))
                    {
                        diagnostics.Add(new(Diagnostics.IndexPropertyTwice, location, Args(displayName, name)));
                        valid = false;
                    }
                    else
                    {
                        numbers.Add(packed);
                        if (MemberIsUnboundedText(properties, name))
                            warnings.Add(new(Diagnostics.IndexOnUnboundedText, location, Args(displayName, name)));
                    }
                }
                else if (property is null)
                {
                    diagnostics.Add(new(Diagnostics.IndexPropertyNotPersistent, location, Args(displayName, name)));
                    valid = false;
                }
                else if (!seen.Add(name))
                {
                    diagnostics.Add(new(Diagnostics.IndexPropertyTwice, location, Args(displayName, name)));
                    valid = false;
                }
                // D-93: an encrypted column has no value to index; a searchable field's index is on its hash column.
                else if (property.Protection is { Searchable: false })
                {
                    diagnostics.Add(new(Diagnostics.IndexOnProtectedField, location, Args(displayName, name)));
                    valid = false;
                }
                else
                {
                    numbers.Add(property.Number);
                    // A searchable protected field is indexed by its fixed-size hash column, whatever the length of its text.
                    if (property.ClrTypeExpression == "string" && property.MaxLength is null && property.Protection is null)
                        warnings.Add(new(Diagnostics.IndexOnUnboundedText, location, Args(displayName, name)));
                }
            }

            var unique = attribute.NamedArguments.FirstOrDefault(a => a.Key == "Unique").Value.Value is true;
            var indexName = attribute.NamedArguments.FirstOrDefault(a => a.Key == "Name").Value.Value as string;
            if (string.IsNullOrEmpty(indexName))
                indexName = null;
            var conditionValue = attribute.NamedArguments.FirstOrDefault(a => a.Key == "Condition").Value.Value is int c ? c : 0;
            // A value outside the enum is written as a cast in the source; the metadata constructor refuses it when the model is built.
            var condition = conditionValue >= 0 && conditionValue < IndexConditionNames.Length
                ? MetadataNamespace + ".SpoIndexCondition." + IndexConditionNames[conditionValue]
                : $"({MetadataNamespace}.SpoIndexCondition){conditionValue}";

            if (indexName is not null && !names.Add(indexName))
            {
                diagnostics.Add(new(Diagnostics.IndexNameTwice, location, Args(displayName, indexName)));
                valid = false;
            }
            if (conditionValue == 1 && softDeleteOff)
            {
                diagnostics.Add(new(Diagnostics.IndexNotDeletedWithoutSoftDelete, location, Args(displayName)));
                valid = false;
            }

            if (valid)
                indexes.Add(new IndexModel(new(numbers.ToImmutableArray()), unique, indexName, condition));
        }
        return indexes;
    }

    // The number the migration snapshot gives a member column (ValueMemberNumbers in Core): 2^30, the owner's number in 20 bits, the member's in 10.
    private static int? MemberPathNumber(List<PropertyModel> properties, string path)
    {
        var dot = path.IndexOf('.');
        if (dot <= 0 || path.IndexOf('.', dot + 1) >= 0)
            return null;
        var owner = properties.FirstOrDefault(p => p.ValueType is not null && p.Name == path.Substring(0, dot));
        var member = owner?.ValueType?.Members.Items.FirstOrDefault(m => m.Name == path.Substring(dot + 1));
        return owner is null || member is null ? null : (1 << 30) | (owner.Number << 10) | member.Number;
    }

    // SQL Server stores a string without [SpoMaxLength] as nvarchar(max), which it cannot index; every provider reports it here so a local run finds it.
    private static bool MemberIsUnboundedText(List<PropertyModel> properties, string path)
    {
        var dot = path.IndexOf('.');
        var owner = properties.FirstOrDefault(p => p.ValueType is not null && p.Name == path.Substring(0, dot));
        var member = owner?.ValueType?.Members.Items.FirstOrDefault(m => m.Name == path.Substring(dot + 1));
        return member is { ClrTypeExpression: "string", MaxLength: null };
    }

    private static void RenderIndexMetadata(StringBuilder sb, EntityModel model)
    {
        if (model.Indexes.Items.Length == 0)
            return;
        sb.Append("        Indexes = new ").Append(MetadataNamespace).AppendLine(".IndexMetadata[]");
        sb.AppendLine("        {");
        foreach (var index in model.Indexes.Items)
        {
            sb.Append("            new ").Append(MetadataNamespace).Append(".IndexMetadata(new int[] { ").Append(string.Join(", ", index.FieldNumbers.Items))
              .Append(" }, ").Append(index.IsUnique ? "true" : "false").Append(", ")
              .Append(index.Name is null ? "null" : SymbolDisplay.FormatLiteral(index.Name, quote: true)).Append(", ").Append(index.Condition).AppendLine("),");
        }
        sb.AppendLine("        },");
    }
}
