using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Frelis.SPO.Generators;

public sealed partial class SpoMetadataGenerator
{
    private const string DatabaseValueAttribute = "Frelis.SPO.Abstractions.Metadata.SpoDatabaseValueAttribute";

    /// <summary>The value of <c>[SpoDatabaseValue]</c> on a property (D-135), or null without the attribute.</summary>
    private static int? DatabaseValueOf(IPropertySymbol property) =>
        property.GetAttributes().FirstOrDefault(static a => a.AttributeClass?.ToDisplayString() == DatabaseValueAttribute) is { } attribute
            ? attribute.ConstructorArguments.Length > 0 && attribute.ConstructorArguments[0].Value is int on ? on : 0
            : null;

    private static string DatabaseValueExpression(int on) =>
        "global::Frelis.SPO.Abstractions.Metadata.SpoDatabaseValueOn." + (on == 1 ? "InsertOrUpdate" : "Insert");

    private static string? DatabaseValueBackingFieldOf(IPropertySymbol property, SemanticModel semanticModel, CancellationToken ct)
    {
        var call = GuardedGetter(property.PartialImplementationPart ?? property, semanticModel, ct);
        if (call is null)
            return null;
        return call.Arguments.FirstOrDefault(a => a.Parameter?.Ordinal == 1)?.Value is IFieldReferenceOperation
            {
                Field: { IsStatic: false, IsReadOnly: false, IsImplicitlyDeclared: false } field,
                Instance: IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ContainingTypeInstance },
            }
            && SymbolEqualityComparer.Default.Equals(field.ContainingType, property.ContainingType)
            && SymbolEqualityComparer.IncludeNullability.Equals(field.Type, property.Type)
            ? SetterCalls.Identifier(field.Name) : null;
    }

    // D-135, card P1.F20.6: where the database cannot fill the property. Only the properties the class declares are reported.
    private static void ReportDatabaseValues(INamedTypeSymbol symbol, string displayName, bool isBaseClass, bool isNonPersistent, List<DiagnosticInfo> diagnostics,
        LocationInfo classLocation, SemanticModel semanticModel, CancellationToken ct)
    {
        foreach (var property in symbol.GetMembers().OfType<IPropertySymbol>())
        {
            ct.ThrowIfCancellationRequested();
            if (DatabaseValueOf(property) is null)
                continue;
            var location = property.Locations.Length > 0 ? LocationInfo.From(property.Locations[0]) : classLocation;
            var where = displayName + "." + property.Name;
            var isField = property.GetAttributes().Any(static a => a.AttributeClass?.ToDisplayString() == FieldAttribute);
            var refused = property.Name == "Id" ? "Id"
                : isBaseClass ? "[SpoBaseClass]"
                : isNonPersistent ? "[SpoNonPersistent]"
                : property.GetAttributes().Any(static a => a.AttributeClass?.ToDisplayString() == AssociationAttribute) ? "[SpoAssociation]"
                : property.GetAttributes().Any(static a => a.AttributeClass?.ToDisplayString() == SequentialAttribute) ? "[SpoSequential]"
                : IsDelayed(property) ? "[SpoDelayed]"
                : ProtectionOf(property) is not null ? "[SpoGdpr]/[SpoPrivacy]"
                : ValueTypeSymbolOf(property.Type) is { } value ? value.Name
                : null;
            if (refused is not null)
                diagnostics.Add(new(Diagnostics.DatabaseValueNotAllowed, location, Args(where, refused)));
            else if (!isField || property.SetMethod is not null || DatabaseValueBackingFieldOf(property, semanticModel, ct) is null)
                diagnostics.Add(new(Diagnostics.DatabaseValueShape, location, Args(where)));
        }
    }
}
