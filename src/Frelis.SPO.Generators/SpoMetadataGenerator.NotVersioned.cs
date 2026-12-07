using Microsoft.CodeAnalysis;

namespace Frelis.SPO.Generators;

// Fields that do not move the row version (D-183 (2), card P1.F5b.9): [SpoNotVersioned] on a stored scalar field. The generator checks where the
// attribute stands and sets PropertyMetadata.IsNotVersioned; the commit and the bulk update read it.
public sealed partial class SpoMetadataGenerator
{
    private const string NotVersionedAttribute = "Frelis.SPO.Abstractions.Metadata.SpoNotVersionedAttribute";

    // The properties of the full base level that the library stamps itself.
    private static readonly string[] SystemPropertyNames =
        ["Id", "Version", "CreatedAt", "ModifiedAt", "CreatedBy", "ModifiedBy", "IsDeleted", "DeletedAt", "DeletedBy"];

    /// <summary>Whether the property carries <c>[SpoNotVersioned]</c>.</summary>
    private static bool IsNotVersioned(IPropertySymbol property) => NavigationAttribute(property, NotVersionedAttribute) is not null;

    /// <summary>The rules about <c>[SpoNotVersioned]</c> on the properties a class writes itself (SPO0188, SPO0189).</summary>
    private static void AnalyzeNotVersioned(INamedTypeSymbol symbol, string displayName, LocationInfo classLocation, bool isNonPersistent,
        List<DiagnosticInfo> diagnostics, CancellationToken ct)
    {
        foreach (var property in symbol.GetMembers().OfType<IPropertySymbol>().Where(p => p is { IsStatic: false, IsIndexer: false }))
        {
            ct.ThrowIfCancellationRequested();
            if (!IsNotVersioned(property))
                continue;
            var location = LocationOf(property, classLocation);
            var where = Args(displayName, property.Name);
            if (property.Name == "Id" || (SystemPropertyNames.Contains(property.Name) && InheritsProperty(symbol, property.Name)))
                diagnostics.Add(new(Diagnostics.NotVersionedOnSystemField, location, where));
            else if (isNonPersistent || NavigationAttribute(property, FieldAttribute) is null || NavigationAttribute(property, AssociationAttribute) is not null
                || NavigationAttribute(property, KeyOfAttribute) is not null || NavigationAttribute(property, SequentialAttribute) is not null
                || ValueTypeSymbolOf(property.Type) is not null)
                diagnostics.Add(new(Diagnostics.NotVersionedNotAStoredField, location, where));
        }
    }

    private static bool InheritsProperty(INamedTypeSymbol symbol, string name)
    {
        for (var type = symbol.BaseType; type is not null; type = type.BaseType)
            if (type.GetMembers(name).OfType<IPropertySymbol>().Any())
                return true;
        return false;
    }
}
