using System.Collections.Immutable;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Frelis.SPO.Generators;

// Associations: [SpoAssociation] on a reference (the stored field) or on a SpoCollection<T>, [SpoKeyOf], [SpoAggregated] (D-83).
public sealed partial class SpoMetadataGenerator
{
    private const string AssociationAttribute = "Frelis.SPO.Abstractions.Metadata.SpoAssociationAttribute";
    private const string KeyOfAttribute = "Frelis.SPO.Abstractions.Metadata.SpoKeyOfAttribute";
    private const string AggregatedAttribute = "Frelis.SPO.Abstractions.Metadata.SpoAggregatedAttribute";
    private const string CollectionType = "Frelis.SPO.Abstractions.Entities.SpoCollection<T>";
    private const string EntitiesGlobal = "global::Frelis.SPO.Abstractions.Entities";

    private static readonly SymbolDisplayFormat AnnotatedFormat =
        SymbolDisplayFormat.FullyQualifiedFormat.AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    /// <summary>An entity class an association may point to: its id and its key type, bare (<c>System.Guid</c>) and as code (<c>global::System.Guid</c>).</summary>
    private sealed record TargetEntity(INamedTypeSymbol Symbol, string EntityId, string KeyType, string KeyTypeExpression)
    {
        /// <summary>Whether the target class is a <c>[SpoNonPersistent]</c> class (card P1.F5b.4).</summary>
        public bool IsNonPersistent { get; init; }
    }

    private enum TargetProblem
    {
        None,
        NotEntity,
        KeyUnknown,
    }

    private static AttributeData? NavigationAttribute(ISymbol symbol, string name) =>
        symbol.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == name);

    private static string? AssociationNameOf(AttributeData attribute) =>
        attribute.ConstructorArguments.Length > 0 ? attribute.ConstructorArguments[0].Value as string : null;

    private static bool IsUnique(AttributeData attribute) =>
        attribute.NamedArguments.FirstOrDefault(a => a.Key == "Unique").Value.Value is true;

    // The element type of SpoCollection<T>, or null for any other type.
    private static ITypeSymbol? CollectionElement(ITypeSymbol type) =>
        type is INamedTypeSymbol { IsGenericType: true, TypeArguments.Length: 1 } named && named.OriginalDefinition.ToDisplayString() == CollectionType
            ? named.TypeArguments[0]
            : null;

    // A valid target is a non-generic [SpoEntity] class on a framework level, or below one through persistent parents (D-84); its key is
    // always Id, typed by the base class (D-110).
    // A class with [SpoEntity] whose key type cannot be told (no framework level directly below it, or an unsupported key type) is KeyUnknown.
    private static TargetEntity? ResolveTarget(ITypeSymbol type, out TargetProblem problem)
    {
        problem = TargetProblem.NotEntity;
        if (type is not INamedTypeSymbol { TypeKind: TypeKind.Class, IsGenericType: false, IsRecord: false } named)
            return null;
        var entity = NavigationAttribute(named, EntityAttribute);
        var raw = entity?.ConstructorArguments.Length > 0 ? entity.ConstructorArguments[0].Value as string : null;
        var nonPersistent = entity is null && IsNonPersistentClass(named);
        Guid id;
        if (nonPersistent)
            id = NonPersistentId(named.ToDisplayString());
        else if (raw is null || !Guid.TryParse(raw, out id) || id == Guid.Empty)
            return null;
        // D-84, card P1.F2b.8: a class below a root has the root's key.
        var root = named;
        while (EntityParentOf(root) is { } up)
            root = up;
        var (level, keyType) = BaseLevelOf(root);
        if (level == BaseLevel.None || keyType is null || !IsSupportedKeyType(keyType))
        {
            problem = TargetProblem.KeyUnknown;
            return null;
        }
        problem = TargetProblem.None;
        return new TargetEntity(named, id.ToString("D"), BareKeyType(keyType),
            keyType.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat))
        {
            IsNonPersistent = nonPersistent,
        };
    }

    // The key type as the key readers name it: without a nullable annotation (string, int, long, System.Guid).
    private static string BareKeyType(ITypeSymbol keyType) => keyType.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString();

    private static LocationInfo LocationOf(IPropertySymbol property, LocationInfo fallback) =>
        property.Locations.Length > 0 ? LocationInfo.From(property.Locations[0]) : fallback;

    // The header and the getter keyword of a partial property the generator implements, as AccessOf builds them for a field.
    private static (string Header, string GetKeyword)? PartialHeader(IPropertySymbol property, CancellationToken ct)
    {
        if (property is not { IsPartialDefinition: true, PartialImplementationPart: null }
            || property.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(ct) is not PropertyDeclarationSyntax declaration)
            return null;
        var getter = declaration.AccessorList?.Accessors.FirstOrDefault(a => a.IsKind(SyntaxKind.GetAccessorDeclaration));
        return (
            declaration.Modifiers.ToString() + " " + property.Type.ToDisplayString(AnnotatedFormat) + " " + SetterCalls.Identifier(property.Name),
            getter is { Modifiers.Count: > 0 } ? getter.Modifiers.ToString() + " get" : "get");
    }

    private const string LiteObjectType = "Frelis.SPO.Abstractions.Entities.SPOLiteObject";

    /// <summary>What a navigation that is not a <c>partial</c> declaration is written as (card P1.F5c.9).</summary>
    private enum NavigationShape
    {
        /// <summary>An auto-property (no accessor has a body): it was meant to be <c>partial</c> (SPO0025).</summary>
        Auto,

        /// <summary>Written by hand through the base class: the generator keeps the storage and leaves the property alone.</summary>
        HandWritten,

        /// <summary>A reference whose setter passes a field of its own to <c>SetPropertyValue</c>: the generator keeps the key, the field is filled at load (D-180, card P1.F5c.12).</summary>
        BackingField,

        /// <summary>A setter that passes something to <c>SetPropertyValue</c> by <c>ref</c> that is not a field of the class with the property's type (SPO0095).</summary>
        BackingFieldInvalid,

        /// <summary>Accessors with bodies that do not go through the base class (SPO0096).</summary>
        Invalid,
    }

    // Card P1.F5c.9: a hand-written navigation goes through the base class, so the generated storage is the only place it is kept. A
    // collection's getter calls GetCollection<T> for itself; a reference's getter calls GetPropertyValue<T> and its setter the two-argument
    // SetPropertyValue for itself. A name that is not a constant is accepted, as for a tracked setter (SetterCalls); the call is not checked
    // to be reached on every path. The implementation part of a partial property the class writes itself is read the same way.
    private static NavigationShape ShapeOf(IPropertySymbol property, bool collection, SemanticModel semanticModel, CancellationToken ct) =>
        ShapeOf(property, collection, semanticModel, out _, ct);

    // D-180: for a reference whose setter passes a field of its own by ref, backingField is that field's name.
    private static NavigationShape ShapeOf(IPropertySymbol property, bool collection, SemanticModel semanticModel, out string? backingField, CancellationToken ct)
    {
        backingField = null;
        var implementation = property.PartialImplementationPart ?? property;
        if (implementation.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(ct) is not PropertyDeclarationSyntax declaration)
            return NavigationShape.Invalid;
        SyntaxNode? getter = declaration.ExpressionBody;
        SyntaxNode? setter = null;
        if (getter is null)
        {
            static SyntaxNode? Body(AccessorDeclarationSyntax? accessor) =>
                accessor is { Body: not null } or { ExpressionBody: not null } ? accessor : null;
            var accessors = declaration.AccessorList?.Accessors ?? default;
            getter = Body(accessors.FirstOrDefault(a => a.IsKind(SyntaxKind.GetAccessorDeclaration)));
            setter = Body(accessors.FirstOrDefault(a => a.IsKind(SyntaxKind.SetAccessorDeclaration) || a.IsKind(SyntaxKind.InitAccessorDeclaration)));
            if (getter is null && setter is null)
                return NavigationShape.Auto;
        }

        var model = semanticModel.SyntaxTree == declaration.SyntaxTree ? semanticModel : semanticModel.Compilation.GetSemanticModel(declaration.SyntaxTree);
        bool Calls(SyntaxNode? accessor, string methodName, Func<IMethodSymbol, bool> overload) =>
            accessor is not null && accessor.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>().Any(invocation =>
                SetterCalls.TargetOf(model, invocation, property.Name, methodName, out var method, ct) is SetterCalls.Target.ThisProperty or SetterCalls.Target.Unknown
                && method!.ContainingType?.OriginalDefinition.ToDisplayString() == LiteObjectType // Safe: TargetOf sets the method for every call it classifies
                && overload(method));

        if (collection)
            return Calls(getter, "GetCollection", static _ => true) ? NavigationShape.HandWritten : NavigationShape.Invalid;
        if (Calls(setter, SetterCalls.MethodName, static m => m.Parameters.Any(p => p.RefKind == RefKind.Ref)))
        {
            backingField = BackingFieldOf(property, setter!, model, ct);
            return backingField is null ? NavigationShape.BackingFieldInvalid : NavigationShape.BackingField;
        }
        return Calls(getter, "GetPropertyValue", static _ => true)
            && Calls(setter, SetterCalls.MethodName, static m => m.Parameters.Length == 2 && m.Parameters.All(p => p.RefKind == RefKind.None))
            ? NavigationShape.HandWritten
            : NavigationShape.Invalid;
    }

    // D-180: the field a setter passes by ref to SetPropertyValue, when it is a field of the property's own class whose type is the
    // property's type; else null (the generated code of this class must reach the field, so a parent's private field does not qualify).
    private static string? BackingFieldOf(IPropertySymbol property, SyntaxNode setter, SemanticModel model, CancellationToken ct)
    {
        foreach (var invocation in setter.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>())
        {
            if (model.GetSymbolInfo(invocation, ct).Symbol is not IMethodSymbol { Name: SetterCalls.MethodName } method
                || !method.Parameters.Any(p => p.RefKind == RefKind.Ref))
                continue;
            foreach (var argument in invocation.ArgumentList.Arguments)
            {
                if (!argument.RefKindKeyword.IsKind(SyntaxKind.RefKeyword))
                    continue;
                if (model.GetSymbolInfo(argument.Expression, ct).Symbol is IFieldSymbol { IsStatic: false, IsReadOnly: false, IsConst: false } field
                    && SymbolEqualityComparer.Default.Equals(field.ContainingType, property.ContainingType)
                    && SymbolEqualityComparer.Default.Equals(
                        field.Type.WithNullableAnnotation(NullableAnnotation.NotAnnotated), property.Type.WithNullableAnnotation(NullableAnnotation.NotAnnotated)))
                    return field.Name;
            }
        }
        return null;
    }

    // The diagnostic of a navigation that is neither partial nor written by hand through the base class; null for a hand-written one.
    private static DiagnosticDescriptor? ShapeProblem(NavigationShape shape) => shape switch
    {
        NavigationShape.HandWritten or NavigationShape.BackingField => null,
        NavigationShape.BackingFieldInvalid => Diagnostics.ReferenceBackingField,
        NavigationShape.Invalid => Diagnostics.HandWrittenNavigationInvalid,
        _ => Diagnostics.NavigationNotPartial,
    };

    private static bool HasForbiddenModifier(IPropertySymbol property) =>
        property.IsStatic || property.IsVirtual || property.IsOverride || property.IsAbstract || property.IsSealed || property.IsRequired || property.IsIndexer;

    /// <summary>
    /// A <c>[SpoField]</c> property that also carries <c>[SpoAssociation]</c>: a reference, stored as the target's key (D-83).
    /// Returns the reference part of its property model, or null after adding a diagnostic.
    /// </summary>
    private static ReferenceModel? AnalyzeReferenceField(
        IPropertySymbol property, string displayName, LocationInfo location, List<DiagnosticInfo> diagnostics, SemanticModel semanticModel, CancellationToken ct)
    {
        var type = property.Type.WithNullableAnnotation(NullableAnnotation.NotAnnotated);
        if (CollectionElement(type) is not null)
        {
            // A collection has no column: the field number belongs on the reference of the other end.
            diagnostics.Add(new(Diagnostics.InvalidNavigation, location, Args(displayName, property.Name, "CollectionField")));
            return null;
        }
        var target = ResolveTarget(type, out var problem);
        if (target is null)
        {
            diagnostics.Add(problem == TargetProblem.KeyUnknown
                ? new(Diagnostics.ReferenceTargetKeyUnknown, location, Args(displayName, property.Name, type.ToDisplayString()))
                : new(Diagnostics.AssociationTargetNotEntity, location, Args(displayName, property.Name, type.ToDisplayString())));
            return null;
        }
        // Card P1.F5b.4: nothing persistent may point at a class that is never stored.
        if (target.IsNonPersistent && !IsNonPersistentClass(property.ContainingType))
        {
            diagnostics.Add(new(Diagnostics.PersistentReferencesNonPersistent, location, Args(displayName, property.Name, target.Symbol.ToDisplayString())));
            return null;
        }
        // Card P1.F5c.9: a reference that is not a partial declaration is written by hand through GetPropertyValue and SetPropertyValue.
        var handWritten = !property.IsPartialDefinition || property.PartialImplementationPart is not null;
        string? backingField = null;
        if (handWritten && ShapeProblem(ShapeOf(property, false, semanticModel, out backingField, ct)) is { } shapeProblem)
        {
            diagnostics.Add(new(shapeProblem, location, Args(displayName, property.Name)));
            return null;
        }
        if (HasForbiddenModifier(property))
        {
            diagnostics.Add(new(Diagnostics.InvalidNavigation, location, Args(displayName, property.Name, "Static")));
            return null;
        }
        var association = NavigationAttribute(property, AssociationAttribute);
        var associationName = association is null ? null : AssociationNameOf(association);
        return new ReferenceModel(target.Symbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat), target.EntityId, target.KeyType, target.KeyTypeExpression)
        {
            AssociationLiteral = string.IsNullOrWhiteSpace(associationName) ? "null" : SymbolDisplay.FormatLiteral(associationName!, quote: true),
            HandWritten = handWritten,
            BackingField = backingField,
        };
    }

    private static void AnalyzeAssociations(
        INamedTypeSymbol symbol, string displayName, LocationInfo classLocation, IReadOnlyList<PropertyModel> ownProperties,
        List<DiagnosticInfo> diagnostics, List<AssociationModel> into, List<KeyPropertyModel> keyProperties, SemanticModel semanticModel, CancellationToken ct)
    {
        var ends = new List<(string AssociationName, IPropertySymbol Property, bool SelfTarget, LocationInfo Location)>();
        var references = new Dictionary<string, (PropertyModel Field, bool Nullable)>();
        var companyOwned = IsCompanyOwned(symbol);

        foreach (var property in symbol.GetMembers().OfType<IPropertySymbol>())
        {
            ct.ThrowIfCancellationRequested();
            var association = NavigationAttribute(property, AssociationAttribute);
            var aggregated = NavigationAttribute(property, AggregatedAttribute) is not null;
            var keyOf = NavigationAttribute(property, KeyOfAttribute);
            var location = LocationOf(property, classLocation);
            var name = property.Name;

            if (association is null)
            {
                if (aggregated)
                    diagnostics.Add(new(Diagnostics.InvalidNavigation, location, Args(displayName, name, "Aggregated")));
                continue;
            }
            if (keyOf is not null)
            {
                diagnostics.Add(new(Diagnostics.InvalidNavigation, location, Args(displayName, name, "Multiple")));
                continue;
            }

            var associationName = AssociationNameOf(association);
            // Card P1.F8.7: Index = false drops the default index of a plain reference; a collection has no column, a unique reference's index is its constraint.
            if (association.NamedArguments.FirstOrDefault(a => a.Key == "Index").Value.Value is false
                && (CollectionElement(property.Type.WithNullableAnnotation(NullableAnnotation.NotAnnotated)) is not null || IsUnique(association)))
                diagnostics.Add(new(Diagnostics.IndexOptOutNotAllowed, location, Args(displayName, name)));
            if (string.IsNullOrWhiteSpace(associationName))
            {
                diagnostics.Add(new(Diagnostics.InvalidNavigation, location, Args(displayName, name, "Name")));
                continue;
            }

            var hasField = NavigationAttribute(property, FieldAttribute) is not null;
            var propertyType = property.Type.WithNullableAnnotation(NullableAnnotation.NotAnnotated);
            var element = CollectionElement(propertyType);
            var noForeignKey = association.NamedArguments.FirstOrDefault(a => a.Key == "ForeignKey").Value.Value is false;
            if (noForeignKey && (element is not null || !hasField || IsNonPersistentClass(symbol)))
                diagnostics.Add(new(Diagnostics.ForeignKeyOptOutNotAllowed, location, Args(displayName, name)));

            if (element is null)
            {
                // A reference. With [SpoField] it was analyzed as a field (its diagnostics are reported there); it is an end only when that passed.
                if (!hasField)
                {
                    var probe = ResolveTarget(propertyType, out var probeProblem);
                    diagnostics.Add(probe is not null
                        ? new(Diagnostics.ReferenceWithoutField, location, Args(displayName, name))
                        : probeProblem == TargetProblem.KeyUnknown
                            ? new(Diagnostics.ReferenceTargetKeyUnknown, location, Args(displayName, name, propertyType.ToDisplayString()))
                            : new(Diagnostics.AssociationTargetNotEntity, location, Args(displayName, name, propertyType.ToDisplayString())));
                    continue;
                }
                var field = ownProperties.FirstOrDefault(p => p.Name == name);
                if (field?.Reference is not { } reference)
                    continue;
                // D-157: a row that every company of the tenant shares cannot point at a row of one company.
                if (!companyOwned && propertyType is INamedTypeSymbol referenced && IsCompanyOwned(referenced))
                    diagnostics.Add(new(Diagnostics.ReferenceToCompanyOwned, location, Args(displayName, name, referenced.ToDisplayString())));
                references[name] = (field, field.IsNullable);
                ends.Add((associationName!, property, SymbolEqualityComparer.Default.Equals(propertyType, symbol), location));
                into.Add(new AssociationModel(
                    name, associationName!, "Reference", reference.TargetType, reference.TargetEntityId,
                    new(ImmutableArray.Create(field.Number)), IsUnique(association), aggregated, null, string.Empty, string.Empty)
                {
                    IsNotCloned = IsNotCloned(property),
                    FileStore = FileStoreExpression(NavigationAttribute(property, FileStorageAttribute)),
                    FileLimit = FileLimitExpression(NavigationAttribute(property, FileLimitAttribute)),
                    ContentProtection = ContentProtectionOf(semanticModel.Compilation.Assembly, symbol, property, displayName, location, diagnostics, ct),
                    NoIndex = association.NamedArguments.FirstOrDefault(a => a.Key == "Index").Value.Value is false,
                    NoForeignKey = noForeignKey,
                    BackingField = reference.BackingField,
                });
                continue;
            }

            // A collection.
            if (hasField)
                continue; // reported by the field analysis (SPO0032, a collection has no field number)
            // Card P1.F5c.9: a collection that is not a partial declaration is written by hand through GetCollection.
            var header = PartialHeader(property, ct);
            var shape = header is null ? ShapeOf(property, true, semanticModel, ct) : NavigationShape.HandWritten;
            if (shape == NavigationShape.Auto)
            {
                diagnostics.Add(new(Diagnostics.NavigationNotPartial, location, Args(displayName, name)));
                continue;
            }
            if (HasForbiddenModifier(property))
            {
                diagnostics.Add(new(Diagnostics.InvalidNavigation, location, Args(displayName, name, "Static")));
                continue;
            }
            if (property.GetMethod is null || property.SetMethod is not null)
            {
                diagnostics.Add(new(Diagnostics.InvalidNavigation, location, Args(displayName, name, "Accessors")));
                continue;
            }
            if (ShapeProblem(shape) is { } shapeProblem)
            {
                diagnostics.Add(new(shapeProblem, location, Args(displayName, name)));
                continue;
            }
            if (IsUnique(association))
            {
                diagnostics.Add(new(Diagnostics.UniqueOnCollection, location, Args(displayName, name)));
                continue;
            }
            var target = ResolveTarget(element, out var problem);
            if (target is null)
            {
                diagnostics.Add(problem == TargetProblem.KeyUnknown
                    ? new(Diagnostics.ReferenceTargetKeyUnknown, location, Args(displayName, name, element.ToDisplayString()))
                    : new(Diagnostics.AssociationTargetNotEntity, location, Args(displayName, name, element.ToDisplayString())));
                continue;
            }
            if (target.IsNonPersistent && !IsNonPersistentClass(symbol))
            {
                diagnostics.Add(new(Diagnostics.PersistentReferencesNonPersistent, location, Args(displayName, name, target.Symbol.ToDisplayString())));
                continue;
            }

            // The other end, on the element class: a reference to this class with the same name, or a collection of this class (many-to-many).
            var other = OtherEnd(target.Symbol, symbol, associationName!, property);
            if (other is null)
            {
                diagnostics.Add(new(Diagnostics.CollectionWithoutReference, location, Args(displayName, name, associationName!, target.Symbol.ToDisplayString())));
                continue;
            }
            // D-157: a link table has one company column only when both ends are company-owned; a link between an owned and a shared class is refused.
            if (other.Value.ReferenceNumber is null && companyOwned != IsCompanyOwned(target.Symbol))
                diagnostics.Add(new(Diagnostics.LinkAcrossCompanyOwnership, location, Args(displayName, name, target.Symbol.ToDisplayString())));
            ends.Add((associationName!, property, SymbolEqualityComparer.Default.Equals(target.Symbol, symbol), location));
            into.Add(new AssociationModel(
                name, associationName!, "Collection", target.Symbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat), target.EntityId,
                new(other.Value.ReferenceNumber is { } number ? ImmutableArray.Create(number) : ImmutableArray<int>.Empty),
                false, aggregated, null, header?.Header ?? string.Empty, header?.GetKeyword ?? string.Empty)
            {
                IsNotCloned = IsNotCloned(property),
                HandWritten = header is null,
            });
        }

        // One association name names one end per class; the two ends of an association of a class with itself are the exception.
        // Two collections are not: a many-to-many association joins two classes, and neither end could tell which side of the
        // link an object is on.
        foreach (var group in ends.GroupBy(e => e.AssociationName, StringComparer.Ordinal).Where(g => g.Count() > 1))
        {
            var list = group.ToList();
            if (list.Count == 2 && list.All(e => e.SelfTarget)
                && !list.All(e => CollectionElement(e.Property.Type.WithNullableAnnotation(NullableAnnotation.NotAnnotated)) is not null))
                continue;
            foreach (var end in list.Skip(1))
            {
                diagnostics.Add(new(Diagnostics.DuplicateAssociationName, end.Location, Args(displayName, end.Property.Name, end.AssociationName, list[0].Property.Name)));
                into.RemoveAll(a => a.Name == end.Property.Name);
            }
        }

        AnalyzeKeyProperties(symbol, displayName, classLocation, references, diagnostics, into, keyProperties, ct);
    }

    // The end with the same association name on the class of the other side that points back to this class. ReferenceNumber is the field
    // number of a reference, or null for a collection (many-to-many).
    private static (int? ReferenceNumber, bool Found)? OtherEnd(INamedTypeSymbol other, INamedTypeSymbol self, string associationName, IPropertySymbol own)
    {
        foreach (var candidate in other.GetMembers().OfType<IPropertySymbol>())
        {
            if (SymbolEqualityComparer.Default.Equals(candidate, own)
                || NavigationAttribute(candidate, AssociationAttribute) is not { } attribute
                || !string.Equals(AssociationNameOf(attribute), associationName, StringComparison.Ordinal))
                continue;
            var type = candidate.Type.WithNullableAnnotation(NullableAnnotation.NotAnnotated);
            if (CollectionElement(type) is { } element)
            {
                if (SymbolEqualityComparer.Default.Equals(element, self))
                    return (null, true);
                continue;
            }
            if (!SymbolEqualityComparer.Default.Equals(type, self))
                continue;
            var field = NavigationAttribute(candidate, FieldAttribute);
            if (field is not null && field.ConstructorArguments.Length > 0 && field.ConstructorArguments[0].Value is int number && number > 0)
                return (number, true);
        }
        return null;
    }

    // [SpoKeyOf(nameof(Reference))]: a get-only partial view of the key a reference stores.
    private static void AnalyzeKeyProperties(
        INamedTypeSymbol symbol, string displayName, LocationInfo classLocation, Dictionary<string, (PropertyModel Field, bool Nullable)> references,
        List<DiagnosticInfo> diagnostics, List<AssociationModel> associations, List<KeyPropertyModel> into, CancellationToken ct)
    {
        foreach (var property in symbol.GetMembers().OfType<IPropertySymbol>())
        {
            ct.ThrowIfCancellationRequested();
            if (NavigationAttribute(property, KeyOfAttribute) is not { } keyOf || NavigationAttribute(property, AssociationAttribute) is not null)
                continue;
            var location = LocationOf(property, classLocation);
            var referenceName = keyOf.ConstructorArguments.Length > 0 ? keyOf.ConstructorArguments[0].Value as string ?? string.Empty : string.Empty;
            void Report(string reason) => diagnostics.Add(new(Diagnostics.InvalidKeyProperty, location, Args(displayName, property.Name, referenceName, reason)));

            var header = PartialHeader(property, ct);
            if (header is null || HasForbiddenModifier(property) || property.GetMethod is null || property.SetMethod is not null
                || NavigationAttribute(property, FieldAttribute) is not null)
            {
                Report("Accessors");
                continue;
            }
            if (!references.TryGetValue(referenceName, out var reference))
            {
                Report("NotReference");
                continue;
            }

            // The target's key type, nullable exactly when the reference is.
            var type = property.Type;
            var nullable = false;
            if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } wrapped)
            {
                type = wrapped.TypeArguments[0];
                nullable = true;
            }
            else if (type.IsReferenceType && type.NullableAnnotation == NullableAnnotation.Annotated)
                nullable = true;
            var keyType = reference.Field.Reference!.KeyType;
            if (type.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString() != keyType || nullable != reference.Nullable)
            {
                Report("Type");
                continue;
            }

            var at = associations.FindIndex(a => a.Name == referenceName && a.Kind == "Reference");
            if (at < 0)
                continue; // the reference itself was refused (a duplicate association name); its diagnostic says so
            if (associations[at].KeyPropertyName is not null)
            {
                Report("Duplicate");
                continue;
            }
            associations[at] = associations[at] with { KeyPropertyName = property.Name };
            into.Add(new KeyPropertyModel(property.Name, header.Value.Header, header.Value.GetKeyword, referenceName, nullable, reference.Field.ClrTypeExpression));
        }
    }

    private static string ReferenceField(string name) => "__spoRef_" + name;

    // D-180: the statement that copies the stored target of a reference into the field the class keeps it in; o is the entity of a delegate.
    // The field is nullable or not as the property is; the stored target is null until it is known, as a non-nullable string field is until set.
    private static string BackingSync(string entity, string name, string backingField, string instance = "o") =>
        $"(({entity}){instance}).{backingField} = (({entity}){instance}).{ReferenceField(name)}.Target!;";

    private static string CollectionField(string name) => "__spoNav_" + name;

    // The storage and the partial property of every reference, key property and collection. A reference's tracking, its slot and its
    // row code are a field's (RenderRows); here is only what makes it a reference.
    private static void RenderNavigations(StringBuilder sb, EntityModel model)
    {
        foreach (var p in model.Properties.Items.Where(p => p.Reference is not null && p.Own))
        {
            var reference = p.Reference!;
            var field = ReferenceField(p.Name);
            var name = SetterCalls.Identifier(p.Name);
            sb.AppendLine();
            sb.Append("    private ").Append(EntitiesGlobal).Append(".SpoReference<").Append(reference.TargetType).Append(", ").Append(p.ClrTypeExpression)
              .Append("> ").Append(field).AppendLine(";");
            // Card P1.F5c.9: a hand-written property reaches the storage through GetPropertyValue and SetPropertyValue (RenderHandWritten).
            if (reference.HandWritten)
                continue;
            sb.Append("    ").AppendLine(p.Access!.PartialHeader!);
            sb.AppendLine("    {");
            // A reference declared without '?' still reads as null until it is assigned, as a non-nullable string field does.
            sb.Append("        ").Append(p.Access.GetKeyword).Append(" => SpoGetReference(ref ").Append(field).Append(", nameof(").Append(name).Append("))")
              .Append(p.IsNullable ? string.Empty : "!").AppendLine(";");
            sb.Append("        ").Append(p.Access.SetKeyword);
            if (p.IsNullable)
                sb.Append(" => SpoSetReference(").Append(p.Slot).Append(", nameof(").Append(name).Append("), ref ").Append(field).Append(", value, ")
                  .Append(reference.AssociationLiteral).AppendLine(");");
            else
                sb.Append(" { global::System.ArgumentNullException.ThrowIfNull(value); SpoSetReference(").Append(p.Slot).Append(", nameof(").Append(name)
                  .Append("), ref ").Append(field).Append(", value, ").Append(reference.AssociationLiteral).AppendLine("); }");
            sb.AppendLine("    }");
        }

        foreach (var k in model.KeyProperties.Items)
        {
            var field = ReferenceField(k.ReferenceName);
            sb.AppendLine();
            sb.Append("    ").AppendLine(k.Header);
            sb.AppendLine("    {");
            sb.Append("        ").Append(k.GetKeyword).Append(" => ");
            if (k.IsNullable)
                sb.Append(field).Append(".HasKey ? ").Append(field).Append(".Key : (").Append(k.KeyTypeExpression).AppendLine("?)null;");
            else
                sb.Append(field).AppendLine(".Key;");
            sb.AppendLine("    }");
        }

        foreach (var a in model.Associations.Items.Where(a => a.Kind == "Collection"))
        {
            var field = CollectionField(a.Name);
            sb.AppendLine();
            sb.Append("    private ").Append(EntitiesGlobal).Append(".SpoCollection<").Append(a.TargetType).Append(">? ").Append(field).AppendLine(";");
            if (a.HandWritten)
                continue;
            sb.Append("    ").AppendLine(a.Header);
            sb.AppendLine("    {");
            // Created on the first read, so an object whose collection is never touched pays only for the field.
            sb.Append("        ").Append(a.GetKeyword).Append(" => ").Append(field).Append(" ??= SpoCreateCollection<").Append(a.TargetType)
              .Append(">(nameof(").Append(SetterCalls.Identifier(a.Name)).Append("), ").Append(SymbolDisplay.FormatLiteral(a.AssociationName, quote: true)).AppendLine(");");
            sb.AppendLine("    }");
        }

        RenderEndLookups(sb, model);
        RenderHandWritten(sb, model);
    }

    // Card P1.F5c.9: what GetCollection, GetPropertyValue and SetPropertyValue of the base class reach for a hand-written navigation: the
    // same storage and the same calls as a generated property. Nothing is written for a class without one, so its code stays as it was.
    private static void RenderHandWritten(StringBuilder sb, EntityModel model)
    {
        var collections = model.Associations.Items.Where(a => a.Kind == "Collection" && a.HandWritten).ToList();
        if (collections.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("    /// <inheritdoc/>");
            sb.AppendLine("    " + HiddenAttribute);
            sb.Append("    protected override ").Append(EntitiesGlobal).AppendLine(".SpoCollection? SpoGetCollection(string propertyName)");
            sb.AppendLine("    {");
            sb.AppendLine("        switch (propertyName)");
            sb.AppendLine("        {");
            foreach (var a in collections)
            {
                var name = SetterCalls.Identifier(a.Name);
                // Created on the first read, as the generated getter does.
                sb.Append("            case nameof(").Append(name).Append("): return ").Append(CollectionField(a.Name)).Append(" ??= SpoCreateCollection<").Append(a.TargetType)
                  .Append(">(nameof(").Append(name).Append("), ").Append(SymbolDisplay.FormatLiteral(a.AssociationName, quote: true)).AppendLine(");");
            }
            sb.AppendLine("            default: return base.SpoGetCollection(propertyName);");
            sb.AppendLine("        }");
            sb.AppendLine("    }");
        }

        var references = model.Properties.Items.Where(p => p.Own && p.Reference is { HandWritten: true }).ToList();
        if (references.Count == 0)
            return;
        sb.AppendLine();
        sb.AppendLine("    /// <inheritdoc/>");
        sb.AppendLine("    " + HiddenAttribute);
        sb.Append("    protected override bool SpoGetReferenceProperty(int slot, out ").Append(EntitiesGlobal).AppendLine(".SPOLiteObject? target)");
        sb.AppendLine("    {");
        sb.AppendLine("        switch (slot)");
        sb.AppendLine("        {");
        foreach (var p in references)
            sb.Append("            case ").Append(p.Slot).Append(": target = SpoGetReference(ref ").Append(ReferenceField(p.Name)).Append(", nameof(")
              .Append(SetterCalls.Identifier(p.Name)).AppendLine(")); return true;");
        sb.AppendLine("            default: return base.SpoGetReferenceProperty(slot, out target);");
        sb.AppendLine("        }");
        sb.AppendLine("    }");

        sb.AppendLine();
        sb.AppendLine("    /// <inheritdoc/>");
        sb.AppendLine("    " + HiddenAttribute);
        sb.AppendLine("    protected override int SpoSetReferenceProperty(int slot, object? value)");
        sb.AppendLine("    {");
        sb.AppendLine("        switch (slot)");
        sb.AppendLine("        {");
        foreach (var p in references)
        {
            var reference = p.Reference!;
            sb.Append("            case ").Append(p.Slot).Append(": ");
            // A reference declared without '?' refuses null, as the generated setter does.
            if (!p.IsNullable)
                sb.Append("global::System.ArgumentNullException.ThrowIfNull(value); ");
            sb.Append("return SpoSetReference(").Append(p.Slot).Append(", nameof(").Append(SetterCalls.Identifier(p.Name)).Append("), ref ").Append(ReferenceField(p.Name))
              .Append(", (").Append(reference.TargetType).Append("?)value, ").Append(reference.AssociationLiteral).AppendLine(") ? 1 : 0;");
        }
        sb.AppendLine("            default: return base.SpoSetReferenceProperty(slot, value);");
        sb.AppendLine("        }");
        sb.AppendLine("    }");
    }

    // How the base class reaches the other end without reflection (D-83): the collection of an association (a reference setter moves
    // its object between the collections of the old and the new target), and the reference of an association (Add and Remove of a
    // collection assign it through the property setter, so the change is tracked like any assignment).
    private static void RenderEndLookups(StringBuilder sb, EntityModel model)
    {
        var collections = model.Associations.Items.Where(a => a.Kind == "Collection").ToList();
        if (collections.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("    /// <inheritdoc/>");
            sb.AppendLine("    " + HiddenAttribute);
            sb.Append("    protected override ").Append(EntitiesGlobal).AppendLine(".SpoCollection? SpoFindCollection(string associationName, bool create)");
            sb.AppendLine("    {");
            sb.AppendLine("        switch (associationName)");
            sb.AppendLine("        {");
            foreach (var a in collections)
                sb.Append("            case ").Append(SymbolDisplay.FormatLiteral(a.AssociationName, quote: true)).Append(": return create ? this.")
                  .Append(SetterCalls.Identifier(a.Name)).Append(" : ").Append(CollectionField(a.Name)).AppendLine(";");
            sb.AppendLine("            default: return base.SpoFindCollection(associationName, create);");
            sb.AppendLine("        }");
            sb.AppendLine("    }");
        }

        // One reference per association name: a class has both ends only when it is associated with itself, and then one of them is the collection.
        var references = model.Properties.Items.Where(p => p.Own && p.Reference is { AssociationLiteral: not "null" })
            .GroupBy(p => p.Reference!.AssociationLiteral).Select(g => g.First()).ToList();
        if (references.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("    /// <inheritdoc/>");
            sb.AppendLine("    " + HiddenAttribute);
            sb.Append("    protected override bool SpoAssignReference(string associationName, ").Append(EntitiesGlobal).AppendLine(".SPOLiteObject? target)");
            sb.AppendLine("    {");
            sb.AppendLine("        switch (associationName)");
            sb.AppendLine("        {");
            foreach (var p in references)
            {
                var reference = p.Reference!;
                sb.Append("            case ").Append(reference.AssociationLiteral).Append(": this.").Append(SetterCalls.Identifier(p.Name)).Append(" = ");
                // A required reference cannot be cleared: removing its object from the collection is the typed error SPO1108.
                sb.Append(p.IsNullable ? $"({reference.TargetType}?)target" : $"target is null ? throw SpoReferenceRequired() : ({reference.TargetType})target")
                  .AppendLine("; return true;");
            }
            sb.AppendLine("            default: return base.SpoAssignReference(associationName, target);");
            sb.AppendLine("        }");
            sb.AppendLine("    }");

            // Whether a reference holds the key of an object, without loading: a collection that is not loaded asks it (D-83).
            sb.AppendLine();
            sb.AppendLine("    /// <inheritdoc/>");
            sb.AppendLine("    " + HiddenAttribute);
            sb.Append("    protected override bool SpoReferencePointsTo(string associationName, ").Append(EntitiesGlobal).AppendLine(".SPOLiteObject target)");
            sb.AppendLine("    {");
            sb.AppendLine("        switch (associationName)");
            sb.AppendLine("        {");
            foreach (var p in references)
                sb.Append("            case ").Append(p.Reference!.AssociationLiteral).Append(": return SpoReferenceIs(ref ").Append(ReferenceField(p.Name)).AppendLine(", target);");
            sb.AppendLine("            default: return base.SpoReferencePointsTo(associationName, target);");
            sb.AppendLine("        }");
            sb.AppendLine("    }");
        }
    }

    private static void RenderAssociationMetadata(StringBuilder sb, EntityModel model)
    {
        var e = model.Name;
        // D-84, card P1.F2b.8: the parent's ends first, the same objects, so an end is one end however many classes carry it.
        if (model.ParentType is not null)
            sb.Append("        Associations = global::System.Linq.Enumerable.ToArray(global::System.Linq.Enumerable.Concat(").Append(model.ParentType)
              .Append(".SpoMetadata.Associations, new ").Append(MetadataNamespace).AppendLine(".AssociationMetadata[]");
        else
            sb.Append("        Associations = new ").Append(MetadataNamespace).AppendLine(".AssociationMetadata[]");
        sb.AppendLine("        {");
        foreach (var a in model.Associations.Items)
        {
            sb.Append("            new ").Append(MetadataNamespace).Append(".AssociationMetadata(")
              .Append(SymbolDisplay.FormatLiteral(a.Name, quote: true)).Append(", ")
              .Append(SymbolDisplay.FormatLiteral(a.AssociationName, quote: true)).Append(", ")
              .Append(MetadataNamespace).Append(".AssociationKind.").Append(a.Kind).Append(", new ")
              .Append(MetadataNamespace).Append(".EntityId(new global::System.Guid(\"").Append(a.TargetEntityId).Append("\")), typeof(")
              .Append(a.TargetType).Append("), new int[] { ").Append(string.Join(", ", a.ForeignKeyNumbers.Items)).AppendLine(" },");
            var initializers = new List<string>();
            if (a.Kind == "Reference")
            {
                var f = $"(({e})o).{ReferenceField(a.Name)}";
                sb.Append("                static o => (object?)").Append(f).AppendLine(".Target,");
                // D-180: a reference that keeps its target in a field of the class has that field set with the stored reference.
                if (a.BackingField is { } backing)
                {
                    sb.Append("                static (o, v) => { SpoResolveReference(ref ").Append(f).Append(", (").Append(a.TargetType).Append("?)v); ")
                      .Append(BackingSync(e, a.Name, backing)).AppendLine(" },");
                    sb.Append("                static o => ").Append(f).AppendLine(".IsLoaded,");
                    sb.Append("                static (o, l) => { SpoMarkReferenceLoaded(ref ").Append(f).Append(", l); ").Append(BackingSync(e, a.Name, backing)).Append(" })");
                    initializers.Add("FillsAtLoad = true");
                }
                else
                {
                    sb.Append("                static (o, v) => SpoResolveReference(ref ").Append(f).Append(", (").Append(a.TargetType).AppendLine("?)v),");
                    sb.Append("                static o => ").Append(f).AppendLine(".IsLoaded,");
                    sb.Append("                static (o, l) => SpoMarkReferenceLoaded(ref ").Append(f).Append(", l))");
                }
                if (a.IsUnique)
                    initializers.Add("IsUnique = true");
                if (a.NoIndex && !a.IsUnique)
                    initializers.Add("HasIndex = false");
                if (a.NoForeignKey)
                    initializers.Add("HasForeignKeyConstraint = false");
                if (a.KeyPropertyName is not null)
                    initializers.Add("KeyPropertyName = " + SymbolDisplay.FormatLiteral(a.KeyPropertyName, quote: true));
            }
            else
                sb.Append("                static o => ((").Append(e).Append(")o).").Append(SetterCalls.Identifier(a.Name)).Append(')');
            if (a.IsNotCloned)
                initializers.Add("IsNotCloned = true");
            if (a.IsAggregated)
                initializers.Add("IsAggregated = true");
            if (a.FileStore is { } store)
                initializers.Add("FileStore = " + store);
            if (a.FileLimit is { } limit)
                initializers.Add("FileLimit = " + limit);
            if (a.ContentProtection is { } content)
                initializers.Add("ContentProtection = " + ProtectionExpression(content));
            sb.AppendLine(initializers.Count == 0 ? "," : " { " + string.Join(", ", initializers) + " },");
        }
        sb.AppendLine(model.ParentType is null ? "        }," : "        })),");
    }
}
