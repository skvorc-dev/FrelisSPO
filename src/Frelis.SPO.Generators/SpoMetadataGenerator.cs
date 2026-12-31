using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Frelis.SPO.Generators.Registry;
using Frelis.SPO.Generators.Resources;

namespace Frelis.SPO.Generators;

/// <summary>Emits metadata and typed row access for attributed FrankenSPO classes.</summary>
/// <remarks>Reports invalid declarations as errors. Generated row access uses typed delegates.</remarks>
[Generator(LanguageNames.CSharp)]
public sealed partial class SpoMetadataGenerator : IIncrementalGenerator
{
    private const string EntityAttribute = "Frelis.SPO.Abstractions.Metadata.SpoEntityAttribute";
    internal const string FieldAttribute = "Frelis.SPO.Abstractions.Metadata.SpoFieldAttribute";
    private const string PrecisionAttribute = "Frelis.SPO.Abstractions.Metadata.SpoPrecisionAttribute";
    private const string EnumFormatAttribute = "Frelis.SPO.Abstractions.Metadata.SpoEnumFormatAttribute";

    // The SpoEnumFormat values by number; the generator does not reference Abstractions, so the table is kept in step by hand (TY-03).
    private static readonly Dictionary<int, string> EnumFormatNames = new()
    {
        [0] = "Integer",
        [1] = "TextCamelCase",
        [2] = "TextPascalCase",
    };

    // The object initializer after the constructor: the declared size and the enum format override (D-67, TY-03).
    private static string Initializer(PropertyModel p, string entityName)
    {
        var members = new List<string>();
        if (p.Precision is not null)
            members.Add("Precision = " + p.Precision + ", Scale = " + p.Scale);
        if (p.EnumFormatExpression is not null)
            members.Add("EnumFormat = " + p.EnumFormatExpression);
        if (p.MaxLength is not null)
            members.Add("MaxLength = " + p.MaxLength.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (p.Collation is not null)
            members.Add("Collation = " + SymbolDisplay.FormatLiteral(p.Collation, quote: true)
                + (p.CollationIgnoresCase ? ", CollationIgnoresCase = true" : string.Empty));
        if (p.Sequential is not null)
            members.Add("Sequential = " + SequentialExpression(p.Sequential, entityName));
        if (p.Reference is not null)
            members.Add("ReferencedType = typeof(" + p.Reference.TargetType + ")");
        if (p.ValueType is not null)
            members.Add("ValueType = " + ValueTypeExpression(p.ValueType));
        if (p.Protection is not null)
            members.Add("Protection = " + ProtectionExpression(p.Protection));
        if (p.ExportExclude)
            members.Add("ExportExclude = true");
        if (p.AuditTreatment is { } treatment)
            members.Add("AuditTreatment = " + AuditTreatmentExpression(treatment));
        // Generated value getters and the guarded backing-field getter check the not-granted state (P1.F10.9, D-199).
        if (p.Reference is null && p.Access is { } access && (access.PartialHeader is not null || access.GuardsReads))
            members.Add("GuardsReads = true");
        if (p.IsDelayed)
            members.Add("IsDelayed = true");
        if (p.DelayedGroup is not null)
            members.Add("DelayedGroup = " + SymbolDisplay.FormatLiteral(p.DelayedGroup, quote: true));
        if (p.IsNotCloned)
            members.Add("IsNotCloned = true");
        if (p.IsNotVersioned)
            members.Add("IsNotVersioned = true");
        if (p.DatabaseValue is { } filled)
            members.Add("DatabaseValue = " + DatabaseValueExpression(filled));
        if (p.ColumnDefault is { } declared)
            members.Add($"ColumnDefault = new {MetadataNamespace}.SpoColumnDefaultExpressions({QuoteSql(declared.Sqlite)}, {QuoteSql(declared.PostgreSql)}, {QuoteSql(declared.SqlServer)})");
        return members.Count == 0 ? ")" : ") { " + string.Join(", ", members) + " }";
    }
    private const string ColumnAttribute = "Frelis.SPO.Abstractions.Metadata.SpoColumnAttribute";
    private const string MaxLengthAttribute = "Frelis.SPO.Abstractions.Metadata.SpoMaxLengthAttribute";
    private const string CollationAttribute = "Frelis.SPO.Abstractions.Metadata.SpoCollationAttribute";
    private const int MaxLengthMaximum = 1_073_741_823;
    private const int IdFieldNumber = 1000001;
    private const string BaseObjectAttribute = "Frelis.SPO.Abstractions.Metadata.SpoBaseObjectAttribute";
    private const string SoftDeleteAttribute = "Frelis.SPO.Abstractions.Metadata.SpoSoftDeleteAttribute";
    private const string VersioningAttribute = "Frelis.SPO.Abstractions.Metadata.SpoVersioningAttribute";
    private const string DatabaseKeyAttribute = "Frelis.SPO.Abstractions.Metadata.SpoDatabaseKeyAttribute";
    private const string LegacyTypeColumnAttribute = "Frelis.SPO.Abstractions.Metadata.SpoLegacyTypeColumnAttribute";
    private const string LegacyColumnsAttribute = "Frelis.SPO.Abstractions.Metadata.SpoLegacyColumnsAttribute";
    internal const string TrackingName = "SpoEntities";
    internal const string NonPersistentTrackingName = "SpoNonPersistent";
    private const string NonPersistentAttribute = "Frelis.SPO.Abstractions.Metadata.SpoNonPersistentAttribute";
    private const string EntitiesNamespace = "Frelis.SPO.Abstractions.Entities";
    internal const int ReservedFieldNumbers = FieldNumberPolicy.ReservedStart;
    internal const int FirstExtensionFieldNumber = FieldNumberPolicy.ExtensionStart;
    private const string MetadataNamespace = "global::Frelis.SPO.Abstractions.Metadata";

    // D-106, D-110: slot 0 is Id on every level, slots 1–11 belong to SPOObject<TKey> (8 and, since card P1.F14.2, the three Guid actor ids).
    private const int FirstLiteSlot = 1;
    private const int FirstFullSlot = 12;

    /// <inheritdoc />
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var entities = RegisterEntityOutput(context, context.SyntaxProvider
            .ForAttributeWithMetadataName(
                EntityAttribute,
                static (node, _) => node is TypeDeclarationSyntax,
                static (ctx, ct) => Analyze(ctx, ct))
            .WithTrackingName(TrackingName));

        // Card P1.F5b.4: [SpoNonPersistent] classes take the same road as entities up to their metadata, with no table and no entity id.
        var nonPersistent = RegisterEntityOutput(context, context.SyntaxProvider
            .ForAttributeWithMetadataName(
                NonPersistentAttribute,
                static (node, _) => node is TypeDeclarationSyntax,
                static (ctx, ct) => AnalyzeNonPersistent(ctx, ct))
            .WithTrackingName(NonPersistentTrackingName));
        context.RegisterSourceOutput(nonPersistent.Combine(context.CompilationProvider), static (spc, input) => ReportWarnings(spc, input.Left, input.Right));
        // Card P1.F5e.5: a [SpoAlias] on a class that no entity attribute marks is never read by the pipelines above, so it is reported here rather than ignored.
        var strayAliases = context.SyntaxProvider
            .ForAttributeWithMetadataName(AliasAttribute, static (node, _) => node is PropertyDeclarationSyntax, static (ctx, _) => StrayAlias(ctx))
            .Where(static diagnostic => diagnostic is not null);
        context.RegisterSourceOutput(strayAliases, static (spc, diagnostic) => spc.ReportDiagnostic(diagnostic!.ToDiagnostic()));
        // Warnings get a location with its syntax tree, so #pragma warning disable works on them; the tree comes from the compilation, which
        // only this small step depends on, so the rendering above stays cached.
        context.RegisterSourceOutput(entities.Combine(context.CompilationProvider), static (spc, input) => ReportWarnings(spc, input.Left, input.Right));

        // D-84, card P1.F2b.1b: [SpoBaseClass] classes get their row code in their own assembly; roots continue their slots.
        var baseClasses = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                BaseClassAttribute,
                static (node, _) => node is TypeDeclarationSyntax,
                static (ctx, ct) => AnalyzeBaseClass(ctx, ct))
            .WithTrackingName("SpoBaseClasses")
            .Collect();
        context.RegisterSourceOutput(baseClasses, static (spc, models) => EmitBaseClasses(spc, models));
        context.RegisterSourceOutput(entities, static (spc, models) => EmitEntityIds(spc, models));
        // D-94, card P1.F17.1: one purpose, one retention and legal basis, across the classes of the assembly.
        context.RegisterSourceOutput(entities, static (spc, models) => ReportPurposeClashes(spc, models));

        // F2c-1: diagnostics only, so a change in the references never re-runs code emission (D-97).
        var referencedIds = context.CompilationProvider
            .Select(static (compilation, ct) => ReferencedEntityIds(compilation, ct))
            .WithTrackingName(ReferencedIdsTrackingName);
        context.RegisterSourceOutput(entities.Combine(referencedIds), static (spc, input) => ReportIdClashes(spc, input.Left, input.Right));

        var views = context.SyntaxProvider.ForAttributeWithMetadataName(
                ViewAttribute, static (node, _) => node is TypeDeclarationSyntax, static (ctx, ct) => AnalyzeView(ctx, ct))
            .WithTrackingName(ViewTrackingName);
        context.RegisterSourceOutput(views, static (spc, model) => EmitView(spc, model));
        var collectedViews = views.Collect();
        context.RegisterSourceOutput(collectedViews, static (spc, models) => EmitViewIds(spc, models));
        context.RegisterSourceOutput(collectedViews.Combine(entities).Combine(referencedIds),
            static (spc, input) => ReportViewIdClashes(spc, input.Left.Left, input.Left.Right, input.Right));

        var migrations = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                MigrationAttribute,
                static (node, _) => node is ClassDeclarationSyntax,
                static (ctx, ct) => AnalyzeMigration(ctx, ct))
            .WithTrackingName(MigrationTrackingName)
            .Collect();
        var assemblyName = context.CompilationProvider.Select(static (compilation, _) => compilation.AssemblyName ?? "Assembly");
        context.RegisterSourceOutput(migrations.Combine(assemblyName), static (spc, input) => EmitMigrations(spc, (input.Left, input.Right)));

        InitializeProviderRegistry(context);
        InitializeProjections(context);
        InitializeSqlResults(context);
        var registry = InitializeIdRegistry(context, assemblyName);
        // Number advice is a diagnostic output, so registry and referenced types cannot invalidate generated row code.
        context.RegisterSourceOutput(entities.Combine(baseClasses).Combine(nonPersistent).Combine(context.CompilationProvider).Combine(registry),
            static (spc, input) =>
            {
                var ((((persistent, shared), transient), compilation), files) = input;
                ReportFieldNumberDiagnostics(spc, persistent.Concat(shared).Concat(transient), compilation, files);
            });

        // D-93, card P1.F16.1: [SpoDataSubject] belongs on an entity class.
        var strayDataSubjects = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                DataSubjectAttribute,
                static (node, _) => node is TypeDeclarationSyntax,
                static (ctx, _) => AnalyzeDataSubject(ctx))
            .WithTrackingName("SpoDataSubjects");
        context.RegisterSourceOutput(strayDataSubjects, static (spc, diagnostic) =>
        {
            if (diagnostic is not null)
                spc.ReportDiagnostic(diagnostic.ToDiagnostic());
        });
    }

    private static EntityModel Analyze(GeneratorAttributeSyntaxContext ctx, CancellationToken ct) => Analyze(ctx, ct, isBaseClass: false);

    private static EntityModel AnalyzeNonPersistent(GeneratorAttributeSyntaxContext ctx, CancellationToken ct) =>
        Analyze(ctx, ct, isBaseClass: false, isNonPersistent: true);

    private static EntityModel AnalyzeBaseClass(GeneratorAttributeSyntaxContext ctx, CancellationToken ct) => Analyze(ctx, ct, isBaseClass: true);

    // isBaseClass: a [SpoBaseClass] class (D-84, card P1.F2b.1b) takes the same road as an entity up to its row code, without an ID, a table,
    // associations, indexes or hooks of its own.
    private static EntityModel Analyze(GeneratorAttributeSyntaxContext ctx, CancellationToken ct, bool isBaseClass, bool isNonPersistent = false)
    {
        var symbol = (INamedTypeSymbol)ctx.TargetSymbol;
        var declaration = (TypeDeclarationSyntax)ctx.TargetNode;
        var displayName = symbol.ToDisplayString();
        var classLocation = LocationInfo.From(declaration.Identifier.GetLocation());
        var diagnostics = new List<DiagnosticInfo>();

        if (symbol.TypeKind != TypeKind.Class || symbol.IsRecord)
        {
            // Only classes are supported; stop here so nothing is emitted for other shapes.
            diagnostics.Add(new(Diagnostics.UnsupportedEntityKind, classLocation, Args(displayName)));
            return Rejected(symbol, displayName, classLocation, diagnostics);
        }

        if (IsGenericChain(symbol))
        {
            diagnostics.Add(new(isBaseClass ? Diagnostics.InvalidBaseClass : Diagnostics.GenericEntity, classLocation, Args(displayName)));
            return Rejected(symbol, displayName, classLocation, diagnostics);
        }

        // D-84: a [SpoBaseClass] class is abstract, has no entity attribute and carries no hierarchy or base-object setting.
        if (isBaseClass)
        {
            if (!symbol.IsAbstract)
            {
                diagnostics.Add(new(Diagnostics.InvalidBaseClass, classLocation, Args(displayName)));
                return Rejected(symbol, displayName, classLocation, diagnostics);
            }
            foreach (var (name, label) in new[] { (EntityAttribute, "[SpoEntity]"), (SoftDeleteAttribute, "[SpoSoftDelete]"), (VersioningAttribute, "[SpoVersioning]"),
                (BaseObjectAttribute, "[SpoBaseObject]"), (MapInheritanceAttribute, "[SpoMapInheritance]"), (DatabaseKeyAttribute, "[SpoDatabaseKey]"), (LegacyColumnsAttribute, "[SpoLegacyColumns]") })
                if (symbol.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == name) is { } forbidden)
                    diagnostics.Add(new(Diagnostics.BaseClassCarries,
                        LocationInfo.From(forbidden.ApplicationSyntaxReference?.GetSyntax(ct).GetLocation() ?? declaration.GetLocation()), Args(displayName, label)));
            if (symbol.BaseType is { } above && IsEntityClass(above))
            {
                diagnostics.Add(new(Diagnostics.BaseClassInsideHierarchy, classLocation, Args(displayName, above.ToDisplayString())));
                return Rejected(symbol, displayName, classLocation, diagnostics);
            }
        }

        // A static class cannot be an entity; an abstract one can be a root or a parent of a hierarchy (D-84, card P1.F2b.1).
        if (symbol.IsStatic)
        {
            diagnostics.Add(new(Diagnostics.StaticEntity, classLocation, Args(displayName)));
            return Rejected(symbol, displayName, classLocation, diagnostics);
        }

        // Card P1.F5b.4: a class is persistent or non-persistent, never both, and the two never share an inheritance chain.
        if (!isBaseClass)
        {
            var hasEntity = symbol.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == EntityAttribute);
            var hasNonPersistent = IsNonPersistentClass(symbol);
            if (hasEntity && hasNonPersistent)
            {
                // Reported once, by the non-persistent pass; the entity pass emits nothing for the class.
                if (isNonPersistent)
                    diagnostics.Add(new(Diagnostics.NonPersistentAndEntity, classLocation, Args(displayName)));
                return Rejected(symbol, displayName, classLocation, diagnostics);
            }
            if (symbol.BaseType is { } directParent && (isNonPersistent ? IsEntityClass(directParent) || IsNonPersistentClass(directParent) : IsNonPersistentClass(directParent)))
            {
                diagnostics.Add(new(Diagnostics.NonPersistentHierarchy, classLocation, Args(displayName, directParent.ToDisplayString())));
                return Rejected(symbol, displayName, classLocation, diagnostics);
            }
            if (isNonPersistent)
                ReportNonPersistentSettings(symbol, displayName, declaration, diagnostics, ct);
        }

        // D-110: an entity derives directly from SPOLiteObject<TKey>, SPOObject<TKey> or SPOBaseObject; object, the non-generic root and
        // any other class (a persistent parent, until inheritance mapping in step F2b) are refused.
        // D-84: a class may derive from another [SpoEntity] class; the framework level and the key type are the root's.
        var parentSymbol = EntityParentOf(symbol);
        var rootSymbol = symbol;
        while (EntityParentOf(rootSymbol) is { } above)
            rootSymbol = above;
        var (level, keyType) = BaseLevelOf(rootSymbol);
        if (level == BaseLevel.None || keyType is null)
        {
            diagnostics.Add(new(Diagnostics.UnsupportedBaseClass, classLocation, Args(displayName, symbol.BaseType?.ToDisplayString() ?? string.Empty)));
            return Rejected(symbol, displayName, classLocation, diagnostics);
        }

        // C# cannot constrain TKey to the four key types, so the generator does (D-110).
        if (!IsSupportedKeyType(keyType))
        {
            diagnostics.Add(new(Diagnostics.KeyNotGuid, classLocation, Args(displayName, "Id", keyType.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat))));
            return Rejected(symbol, displayName, classLocation, diagnostics);
        }

        foreach (var member in OwnMembersHidingBase(symbol))
            diagnostics.Add(new(
                Diagnostics.HidesBaseMember, LocationInfo.From(member.Locations[0]), Args(displayName, member.Name)));

        if (!IsPartialChain(symbol, declaration))
            diagnostics.Add(new(Diagnostics.NotPartial, classLocation, Args(displayName)));

        var attribute = ctx.Attributes[0];
        var attributeLocation = attribute.ApplicationSyntaxReference?.GetSyntax(ct).GetLocation();
        Guid? id = null;
        var raw = attribute.ConstructorArguments.Length > 0 ? attribute.ConstructorArguments[0].Value as string : null;
        if (raw is not null && Guid.TryParse(raw, out var parsed) && parsed != Guid.Empty)
            id = parsed;
        else if (isNonPersistent)
            id = NonPersistentId(displayName); // a name-derived id: nothing is stored under it, but the model keys its classes by id
        else if (!isBaseClass)
        {
            diagnostics.Add(new(
                Diagnostics.InvalidEntityId,
                attributeLocation is null ? classLocation : LocationInfo.From(attributeLocation),
                Args(displayName)));
        }

        var tableName = attribute.NamedArguments.FirstOrDefault(a => a.Key == "Table").Value.Value as string;
        var tablePrefix = attribute.NamedArguments.FirstOrDefault(a => a.Key == "TablePrefix").Value.Value as string;
        // D-135, card P1.F20.5: the schema of the class's own table; checked as an identifier at activation (SPO1003).
        var databaseSchema = attribute.NamedArguments.FirstOrDefault(a => a.Key == "Schema").Value.Value as string;

        // Soft delete, versioning and column names (D-52, D-77): only what is written is recorded, so a switch left out inherits the model.
        var baseObjectAttribute = symbol.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == BaseObjectAttribute);
        var softDeleteAttribute = symbol.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == SoftDeleteAttribute);
        var versioningAttribute = symbol.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == VersioningAttribute);
        var legacyAttribute = symbol.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == LegacyColumnsAttribute);
        var legacyTypeAttribute = symbol.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == LegacyTypeColumnAttribute);
        string? baseObjectExpression = null;
        // D-84: soft delete, versioning and the system column names are set once, on the root, for the whole hierarchy.
        if (parentSymbol is not null)
        {
            // Card P1.F2b.10: so is [SpoCompanyOwned]; a derived class takes its root's (IsCompanyOwned).
            var companyOwnedAttribute = symbol.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == CompanyOwnedAttribute);
            var databaseKeyAttribute = symbol.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == DatabaseKeyAttribute);
            foreach (var (attr, label) in new[] { (baseObjectAttribute, "[SpoBaseObject]"), (softDeleteAttribute, "[SpoSoftDelete]"), (versioningAttribute, "[SpoVersioning]"),
                (companyOwnedAttribute, "[SpoCompanyOwned]"), (databaseKeyAttribute, "[SpoDatabaseKey]"), (legacyAttribute, "[SpoLegacyColumns]"),
                (legacyTypeAttribute, "[SpoLegacyTypeColumn]") })
                if (attr is not null)
                    diagnostics.Add(new(Diagnostics.HierarchySettingOnDerived,
                        LocationInfo.From(attr.ApplicationSyntaxReference?.GetSyntax(ct).GetLocation() ?? declaration.GetLocation()), Args(displayName, label)));
            baseObjectAttribute = softDeleteAttribute = versioningAttribute = legacyAttribute = legacyTypeAttribute = null;
        }
        if (baseObjectAttribute is not null || softDeleteAttribute is not null || versioningAttribute is not null)
        {
            if (level == BaseLevel.Lite)
                ReportLiteSettings(displayName, baseObjectAttribute, softDeleteAttribute, versioningAttribute, declaration, diagnostics, ct);
            baseObjectExpression = BaseObjectSettingsExpression(baseObjectAttribute, SwitchOf(softDeleteAttribute), SwitchOf(versioningAttribute));
        }
        if (legacyAttribute is not null
            && LegacyColumns(legacyAttribute, displayName, level, softDeleteAttribute, versioningAttribute, declaration, diagnostics, ct) is { Length: > 0 } legacy)
            baseObjectExpression = (baseObjectExpression ?? BaseObjectSettingsExpression(null, "null", "null")) + " { " + legacy + " }";

        // D-135, card P1.F20.1: a database generates integers only. A derived class takes its root's key; the attribute on it is SPO0079 above.
        var keyAttribute = rootSymbol.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == DatabaseKeyAttribute);
        var generatedKey = keyAttribute is not null && BareKeyType(keyType) is "int" or "long";
        if (keyAttribute is not null && !generatedKey && parentSymbol is null && !isBaseClass && !isNonPersistent)
            diagnostics.Add(new(Diagnostics.DatabaseKeyType,
                LocationInfo.From(keyAttribute.ApplicationSyntaxReference?.GetSyntax(ct).GetLocation() ?? declaration.GetLocation()),
                Args(displayName, keyType.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat))));

        var ownProperties = new List<PropertyModel>();
        var inheritedProperties = new List<PropertyModel>();
        var usedNumbers = new HashSet<int>();
        // D-84: the fields of the persistent parents, root first for the slots; and who owns each number.
        var ancestors = new List<(INamedTypeSymbol Type, List<PropertyModel> Properties)>();
        var numberOwners = new Dictionary<int, string>();
        // The fields of every type in the base chain: Id on SPOLiteObject<TKey>, the system fields on SPOObject<TKey> (D-110).
        // The chain holds constructed types, so a field typed TKey arrives with the entity's key type.
        foreach (var type in BaseChain(symbol))
        {
            if (IsPersistentParent(type))
            {
                var parentFields = new List<PropertyModel>();
                CollectProperties(type, false, parentFields);
                ancestors.Insert(0, (type, parentFields));
            }
            else
                CollectProperties(type, false, inheritedProperties);
        }
        ReportDatabaseValues(symbol, displayName, isBaseClass, isNonPersistent, diagnostics, classLocation, ctx.SemanticModel, ct);
        var warnings = new List<DiagnosticInfo>();
        ReportColumnDefaults(symbol, displayName, isNonPersistent, diagnostics, warnings, classLocation);
        CollectProperties(symbol, true, ownProperties);

        void CollectProperties(INamedTypeSymbol type, bool own, List<PropertyModel> into)
        {
        foreach (var member in type.GetMembers())
        {
            ct.ThrowIfCancellationRequested();
            if (member is not IPropertySymbol { IsStatic: false, IsIndexer: false } property)
                continue;
            var field = property.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == FieldAttribute);
            if (field is null)
                continue;

            var location = own && property.Locations.Length > 0 ? LocationInfo.From(property.Locations[0]) : classLocation;
            var number = field.ConstructorArguments.Length > 0 && field.ConstructorArguments[0].Value is int n ? n : 0;
            var valid = true;

            if (number <= 0)
            {
                diagnostics.Add(new(Diagnostics.InvalidFieldNumber, location, Args(property.Name, number.ToString(), "NotPositive")));
                valid = false;
            }
            else if (!usedNumbers.Add(number))
            {
                // A number a persistent parent already uses is a clash of the whole hierarchy (D-84), whichever assembly the parent is in.
                diagnostics.Add(own && numberOwners.TryGetValue(number, out var parentType)
                    ? new DiagnosticInfo(Diagnostics.HierarchyFieldClash, location, Args(property.Name, number.ToString(), parentType))
                    : new DiagnosticInfo(Diagnostics.InvalidFieldNumber, location, Args(property.Name, number.ToString(), "Duplicate")));
                valid = false;
            }
            else if (!own && IsPersistentParent(type))
            {
                numberOwners[number] = type.ToDisplayString();
            }
            else if (own && number >= ReservedFieldNumbers)
            {
                diagnostics.Add(new(Diagnostics.ReservedFieldNumber, location, Args(property.Name, number.ToString())));
                valid = false;
            }

            // A database-filled property has a guarded getter and no application setter.
            var databaseValue = DatabaseValueOf(property);
            var databaseBacking = databaseValue is not null && own ? DatabaseValueBackingFieldOf(property, ctx.SemanticModel, ct) : null;
            if (databaseValue is not null)
            {
                // ReportDatabaseValues says why a property that cannot have the attribute is left out.
                if (property.GetMethod is null || property.SetMethod is not null || property.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() is AssociationAttribute or SequentialAttribute) || ValueTypeSymbolOf(property.Type) is not null || IsDelayed(property) || ProtectionOf(property) is not null || (own && databaseBacking is null)
                    || (own && (isBaseClass || isNonPersistent)) || property.Name == "Id")
                    valid = false;
            }
            // An init-only setter cannot be called from the generated SetValue delegate.
            else if (property.GetMethod is null || property.SetMethod is null || property.SetMethod.IsInitOnly)
            {
                diagnostics.Add(new(Diagnostics.MissingAccessor, location, Args(property.Name)));
                valid = false;
            }

            // D-83: a field that carries [SpoAssociation] is a reference; its column stores the target's key, so it maps as that key type.
            ReferenceModel? reference = null;
            ValueTypeModel? valueType = null;
            var isReference = property.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == AssociationAttribute);
            // D-84, card P1.F2b.8: a reference of a persistent parent is a field of this class too. The parent's generated code owns its
            // storage, so the metadata reuses the parent's delegates; the parent's compilation reports its errors, and a parent field
            // whose target cannot be resolved here keeps only its number.
            var inheritedReference = isReference && !own && IsPersistentParent(type);
            if (inheritedReference)
            {
                if (ResolveTarget(property.Type.WithNullableAnnotation(NullableAnnotation.NotAnnotated), out _) is not { } inheritedTarget)
                    continue;
                into.Add(new(number, property.Name, inheritedTarget.KeyTypeExpression, property.Type.NullableAnnotation == NullableAnnotation.Annotated, null, null, ColumnNameOf(property))
                {
                    Reference = new(inheritedTarget.Symbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat), inheritedTarget.EntityId, inheritedTarget.KeyType, inheritedTarget.KeyTypeExpression),
                    DeclaringType = type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
                });
                continue;
            }
            // A [SpoBaseClass] class carries plain fields only; a reference needs a class of its own with associations (card P1.F2b.8).
            if (isReference && own && isBaseClass)
            {
                diagnostics.Add(new(Diagnostics.BaseClassCarries, location, Args(displayName, property.Name + " (an association field)")));
                continue;
            }
            string typeExpression;
            bool nullable;
            string? enumUnderlying = null, enumMembers = null;
            if (isReference)
            {
                reference = AnalyzeReferenceField(property, displayName, location, diagnostics, ctx.SemanticModel, ct);
                typeExpression = reference?.KeyTypeExpression ?? string.Empty;
                nullable = property.Type.NullableAnnotation == NullableAnnotation.Annotated;
                valid &= reference is not null;
            }
            else if (ValueTypeSymbolOf(property.Type) is { } valueSymbol)
            {
                // Card P1.F2b.11: a complex value type is a group of columns of this table; only the class that declares the field reports its errors.
                (nullable, typeExpression) = (IsNullableProperty(property.Type), valueSymbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat));
                valueType = AnalyzeValueType(valueSymbol, property, nullable, location, own ? diagnostics : new List<DiagnosticInfo>(), ct);
                valid &= valueType is not null;
            }
            else if (!TryMapType(property.Type, out typeExpression, out nullable, out enumUnderlying, out enumMembers))
            {
                diagnostics.Add(new(Diagnostics.UnsupportedType, location, Args(property.Name, property.Type.ToDisplayString())));
                valid = false;
            }
            else if (enumUnderlying == "ulong")
            {
                diagnostics.Add(new(Diagnostics.UnsupportedEnumUnderlyingType, location, Args(property.Name)));
                valid = false;
            }

            var (precision, scale) = (default(int?), default(int?));
            if (property.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == PrecisionAttribute) is { } precisionAttribute)
            {
                // D-67: a size only means something on a decimal, and a decimal holds at most 29 digits with a scale of at most 28.
                var p = precisionAttribute.ConstructorArguments.Length > 1 && precisionAttribute.ConstructorArguments[0].Value is int pv ? pv : 0;
                var sc = precisionAttribute.ConstructorArguments.Length > 1 && precisionAttribute.ConstructorArguments[1].Value is int sv ? sv : -1;
                if (typeExpression != "decimal")
                {
                    diagnostics.Add(new(Diagnostics.PrecisionNotDecimal, location, Args(property.Name, property.Type.ToDisplayString())));
                    valid = false;
                }
                else if (p is < 1 or > 29 || sc < 0 || sc > p || sc > 28)
                {
                    diagnostics.Add(new(Diagnostics.PrecisionOutOfRange, location, Args(property.Name, p.ToString(), sc.ToString())));
                    valid = false;
                }
                else
                {
                    precision = p;
                    scale = sc;
                }
            }

            // TY-03: the override only means something on an enum, and its value must be a defined format.
            string? enumFormat = null;
            if (property.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == EnumFormatAttribute) is { } enumFormatAttribute)
            {
                var value = enumFormatAttribute.ConstructorArguments.Length > 0 ? enumFormatAttribute.ConstructorArguments[0].Value : null;
                string? formatName = value is int number0 && EnumFormatNames.TryGetValue(number0, out var known) ? known : null;
                if (enumUnderlying is null || formatName is null)
                {
                    diagnostics.Add(new(Diagnostics.EnumFormatInvalid, location, Args(property.Name, typeExpression)));
                    valid = false;
                }
                else
                    enumFormat = "global::Frelis.SPO.Abstractions.Schema.SpoEnumFormat." + formatName;
            }

            // D-130: a length only means something on a string; a reference stores a key, whose length its target's class declares.
            int? maxLength = null;
            if (property.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == MaxLengthAttribute) is { } maxLengthAttribute)
            {
                var length = maxLengthAttribute.ConstructorArguments.Length > 0 && maxLengthAttribute.ConstructorArguments[0].Value is int lv ? lv : 0;
                if (isReference || typeExpression != "string")
                {
                    diagnostics.Add(new(Diagnostics.MaxLengthNotString, location, Args(property.Name, property.Type.ToDisplayString())));
                    valid = false;
                }
                else if (length is < 1 or > MaxLengthMaximum)
                {
                    diagnostics.Add(new(Diagnostics.MaxLengthOutOfRange, location, Args(property.Name, length.ToString(System.Globalization.CultureInfo.InvariantCulture))));
                    valid = false;
                }
                else
                    maxLength = length;
            }

            // D-154: the name and the property's type are checked at activation, which knows the provider and the process's globalization.
            var collation = property.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == CollationAttribute);
            var collationName = collation is null ? null
                : collation.ConstructorArguments.Length > 0 && collation.ConstructorArguments[0].Value is string cn ? cn : string.Empty;
            var collationIgnoresCase = collation?.NamedArguments.Any(static a => a.Key == "IgnoreCase" && a.Value.Value is true) == true;

            if (valid && own && reference is null && !IsDelayed(property)
                && property is { IsPartialDefinition: true, PartialImplementationPart: null })
            {
                diagnostics.Add(new(Diagnostics.GeneratedValueProperty, location, Args(displayName, property.Name, SetterCalls.Identifier(property.Name))));
                continue;
            }

            if (valid)
                into.Add(new(number, property.Name, typeExpression, nullable, enumUnderlying, enumMembers, ColumnNameOf(property), precision, scale, enumFormat)
                {
                    Access = !own ? null : databaseValue is null ? AccessOf(property, ctx.SemanticModel, ct)
                        : new PropertyAccess(BackingField: databaseBacking, GuardsReads: true),
                    DatabaseValue = databaseValue,
                    ColumnDefault = ColumnDefaultOf(property),
                    Reference = reference,
                    ValueType = valueType,
                    MaxLength = maxLength,
                    Collation = collationName,
                    CollationIgnoresCase = collationIgnoresCase,
                    Protection = reference is null ? ProtectionOf(property) : null,
                    ExportExclude = reference is null && HasExportExclude(property),
                    AuditTreatment = AuditTreatmentOf(property),
                    // Card P1.F5e.5: a delayed field of a persistent parent entity is delayed in the class below too, whose reads leave it out and whose objects load it.
                    IsDelayed = (own || IsEntityClass(type)) && reference is null && valueType is null && IsDelayed(property),
                    DelayedGroup = (own || IsEntityClass(type)) && reference is null && valueType is null && IsDelayed(property) ? DelayedGroupOf(property) : null,
                    IsNotCloned = IsNotCloned(property),
                    IsNotVersioned = reference is null && valueType is null && IsNotVersioned(property),
                    // Card P1.F2b.10: a parent's numbered field is the parent's metadata entry, so the class below it counts in the same series.
                    DeclaringType = !own && IsPersistentParent(type) && (databaseValue is not null || property.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == SequentialAttribute))
                        ? type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)
                        : null,
                });
        }
        }

        // D-130: [SpoMaxLength] on the class is the length of its string Id.
        if (symbol.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == MaxLengthAttribute) is { } keyLengthAttribute)
        {
            var where = keyLengthAttribute.ApplicationSyntaxReference?.GetSyntax(ct).GetLocation();
            var at = where is null ? classLocation : LocationInfo.From(where);
            var length = keyLengthAttribute.ConstructorArguments.Length > 0 && keyLengthAttribute.ConstructorArguments[0].Value is int kv ? kv : 0;
            var key = inheritedProperties.FindIndex(p => p.Number == IdFieldNumber && p.Name == "Id");
            if (key < 0 || inheritedProperties[key].ClrTypeExpression != "string")
                diagnostics.Add(new(Diagnostics.MaxLengthNotString, at, Args("Id", key < 0 ? displayName : inheritedProperties[key].ClrTypeExpression)));
            else if (length is < 1 or > MaxLengthMaximum)
                diagnostics.Add(new(Diagnostics.MaxLengthOutOfRange, at, Args("Id", length.ToString(System.Globalization.CultureInfo.InvariantCulture))));
            else
                inheritedProperties[key] = inheritedProperties[key] with { MaxLength = length };
        }

        // D-87: [SpoSequential] on own fields; it needs every field of the class, so it runs once they are all known.
        // D-84, card P1.F2b.10: the class whose table stores each field, so a number and its series fields can be checked to share one table.
        var storedBy = new Dictionary<string, INamedTypeSymbol>(StringComparer.Ordinal);
        var root = ancestors.Count > 0 ? ancestors[0].Type : symbol;
        foreach (var inherited in inheritedProperties)
            storedBy[inherited.Name] = root;
        foreach (var (type, parentFields) in ancestors)
            foreach (var field in parentFields)
                storedBy[field.Name] = TableOwnerOf(type);
        foreach (var field in ownProperties)
            storedBy[field.Name] = TableOwnerOf(symbol);
        AnalyzeSequentials(symbol, displayName, classLocation, ownProperties, [.. inheritedProperties, .. ancestors.SelectMany(a => a.Properties)], storedBy, diagnostics, ct);

        // D-93, card P1.F16.1: what the class's own protection attributes may not stand on.
        AnalyzeProtection(symbol, displayName, classLocation, diagnostics, ct);
        if (!isNonPersistent)
            AnalyzeSecretFields(symbol, displayName, classLocation, diagnostics, ct);
        // D-76, card P1.F5e.1: where [SpoDelayed] may stand.
        AnalyzeDelayed(symbol, displayName, classLocation, isBaseClass, diagnostics, ct);
        // D-183 (2), card P1.F5b.9: where [SpoNotVersioned] may stand.
        AnalyzeNotCloned(symbol, displayName, classLocation, diagnostics, ct);
        AnalyzeNotVersioned(symbol, displayName, classLocation, isNonPersistent, diagnostics, ct);
        // D-83, card P1.F5e.2a: [SpoAlias] properties, on an entity class (card P1.F5e.5: a class of a hierarchy too).
        var aliases = AnalyzeAliases(symbol, displayName, classLocation, !isBaseClass && !isNonPersistent, ctx.SemanticModel, diagnostics, ct);

        var associations = new List<AssociationModel>();
        var keyProperties = new List<KeyPropertyModel>();
        if (!isBaseClass)
            AnalyzeAssociations(symbol, displayName, classLocation, ownProperties, diagnostics, associations, keyProperties, ctx.SemanticModel, ct);

        // D-106: a class's own fields take the slots after its level's base slots, in field-number order.
        // D-84: the slots continue down the chain: the root's own fields first, then each level's, in field-number order.
        var firstSlot = level == BaseLevel.Full ? FirstFullSlot : FirstLiteSlot;
        var properties = inheritedProperties.OrderBy(p => p.Number).ToList();
        var nextSlot = firstSlot;
        foreach (var (_, parentFields) in ancestors)
            foreach (var parentField in parentFields.OrderBy(p => p.Number))
                {
                properties.Add(parentField with { Slot = nextSlot, Own = false });
                nextSlot += parentField.SlotWidth;
            }
        var parentSlotEnd = nextSlot;
        var parentFieldNumbers = properties.Select(p => p.Number).OrderBy(n => n).ToList();
        foreach (var ownField in ownProperties.OrderBy(p => p.Number))
            {
            properties.Add(ownField with { Slot = nextSlot });
            nextSlot += ownField.SlotWidth;
        }
        var canCreate = !symbol.IsAbstract && symbol.InstanceConstructors.Any(c => c.Parameters.Length == 0);

        // D-93: the data subject of each personal-data field, own and inherited; a [SpoBaseClass] class has no subject of its own.
        if (!isBaseClass)
            ResolveSubjects(ctx.SemanticModel.Compilation.Assembly, symbol, displayName, classLocation, properties, diagnostics, ct);
        // D-94, card P1.F17.1: the retention source of each protected field, own and inherited.
        if (!isNonPersistent)
            ResolveRetention(symbol, displayName, classLocation, level == BaseLevel.Lite, properties, diagnostics, ct);

        // D-84, card P1.F2b.1: the facts of the class's place in its hierarchy; a root has none.
        HierarchyModel? hierarchy = null;
        if (parentSymbol is not null)
        {
            var mapAttribute = symbol.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == MapInheritanceAttribute);
            if (mapAttribute is null)
            {
                diagnostics.Add(new(Diagnostics.MissingMapInheritance, classLocation, Args(displayName, parentSymbol.ToDisplayString())));
            }
            else
            {
                var mode = mapAttribute.ConstructorArguments.Length > 0 && mapAttribute.ConstructorArguments[0].Value is int m ? m : 0;
                var typeName = symbol.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == TypeNameAttribute)?.ConstructorArguments.FirstOrDefault().Value as string;
                var tableOwner = id;
                if (mode == 0)
                {
                    // The nearest ancestor that has a table: the first one on the way up that is a root or stores its fields in its own table.
                    tableOwner = null;
                    for (var up = parentSymbol; up is not null; up = EntityParentOf(up))
                        if (EntityParentOf(up) is null || MapModeOf(up) == 1)
                        {
                            tableOwner = EntityIdOf(up);
                            break;
                        }
                }
                if (id is not null && tableOwner is not null && EntityIdOf(parentSymbol) is { } parentId && EntityIdOf(rootSymbol) is { } rootId)
                    hierarchy = new HierarchyModel(rootId, parentId, mode, tableOwner.Value, parentSlotEnd, new(parentFieldNumbers.ToImmutableArray()), typeName);
            }
        }

        var (hookMask, hookSides, setterHooks, serverHookLock) = isBaseClass ? (0, default(EquatableArray<HookSideModel>), (int?)null, 0) : AnalyzeHooks(symbol);

        // The default property (P1.F5.1c, D-74): the name must be a persistent property of the class or its chain.
        // A [SpoAlias] property is not accepted yet (card P1.F5e.5): the first alias subset is boolean, and a lookup list selects the default property as the label,
        // which needs a value alias (P1.F5e.2b). It is SPO0046 like any property without a column, never a label that cannot be selected.
        var (defaultProperty, defaultPropertyAttribute) = DefaultPropertyOf(symbol);
        if (defaultProperty is not null && !properties.Any(p => p.Name == defaultProperty))
        {
            var where = defaultPropertyAttribute?.ApplicationSyntaxReference?.GetSyntax(ct).GetLocation();
            diagnostics.Add(new(Diagnostics.DefaultPropertyNotPersistent, where is null ? classLocation : LocationInfo.From(where), Args(displayName, defaultProperty)));
            defaultProperty = null;
        }

        // Soft delete is known to be off for a lite class and for a class that switches it off; otherwise the model decides.
        var softDeleteOff = level == BaseLevel.Lite || SwitchOf(softDeleteAttribute) == "false";
        var indexes = isBaseClass || isNonPersistent ? [] : AnalyzeIndexes(symbol, displayName, classLocation, properties, associations, keyProperties, softDeleteOff, diagnostics, warnings, ct);
        var globalFilters = isBaseClass ? [] : AnalyzeGlobalFilters(symbol, displayName, classLocation, diagnostics, ct);

        // D-84: the field numbers 1 to 999 belong to a FrankenSPO-owned class that applications may extend; an application class under one starts at 1000.
        if (ancestors.FirstOrDefault(a => IsFrankenSpoOwned(a.Type, symbol)).Type is { } owned)
            foreach (var low in ownProperties.Where(p => p.Number < FirstExtensionFieldNumber))
                warnings.Add(new(Diagnostics.LowFieldNumberUnderOwnedParent, classLocation, Args(low.Name, low.Number.ToString(), owned.ToDisplayString())));

        var containers = new List<ContainerInfo>();
        for (var container = symbol.ContainingType; container is not null; container = container.ContainingType)
            containers.Insert(0, new(Keyword(container), container.Name));

        return new EntityModel(
            symbol.ContainingNamespace.IsGlobalNamespace ? null : symbol.ContainingNamespace.ToDisplayString(),
            new(containers.ToImmutableArray()),
            symbol.Name,
            displayName,
            id,
            classLocation,
            new(properties.ToImmutableArray()),
            new(diagnostics.ToImmutableArray()),
            canCreate,
            tableName,
            baseObjectExpression,
            tablePrefix,
            new(associations.ToImmutableArray()))
        {
            KeyType = BareKeyType(keyType),
            IsFull = level == BaseLevel.Full,
            IsSealed = symbol.IsSealed,
            HookMask = hookMask,
            SetterHooks = setterHooks,
            HookSides = hookSides,
            ServerHookLock = serverHookLock,
            CompanyOwned = IsCompanyOwned(symbol),
            DatabaseSchema = databaseSchema,
            LegacyTypeExpression = legacyTypeAttribute is null || isBaseClass || isNonPersistent ? null : LegacyTypeExpression(legacyTypeAttribute),
            DatabaseKey = generatedKey && !isBaseClass && !isNonPersistent,
            SecurityRelevant = IsSecurityRelevantHierarchy(symbol),
            IsDataSubject = !isBaseClass && IsDataSubject(symbol),
            AuditLevel = !isBaseClass ? AuditLevelOf(symbol) : null,
            DefaultProperty = defaultProperty,
            FileStore = FileDeclarationsOf(symbol).Store,
            FileLimits = FileDeclarationsOf(symbol).Limits,
            KeyProperties = new(keyProperties.ToImmutableArray()),
            Indexes = new(indexes.ToImmutableArray()),
            GlobalFilters = new(globalFilters.ToImmutableArray()),
            Aliases = new(aliases.ToImmutableArray()),
            IdLocation = attributeLocation is null ? classLocation : LocationInfo.From(attributeLocation),
            IsAbstract = symbol.IsAbstract,
            IsBaseClass = isBaseClass,
            ChainsToRows = ChainParentOf(symbol) is not null,
            Warnings = new(warnings.ToImmutableArray()),
            ParentDisplayName = parentSymbol?.ToDisplayString(),
            ParentType = parentSymbol?.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
            Hierarchy = hierarchy,
            IsNonPersistent = isNonPersistent,
            RootTypeName = parentSymbol is null ? symbol.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == TypeNameAttribute)?.ConstructorArguments.FirstOrDefault().Value as string : null,
        };
    }

    // A class of FrankenSPO's own packages (an assembly named Frelis.SPO.*, never the one being compiled and never a test assembly) that
    // applications may extend; it reserves the field numbers 1 to 999 (D-84).
    internal static bool IsFrankenSpoOwned(INamedTypeSymbol parent, INamedTypeSymbol symbol) =>
        parent.ContainingAssembly is { Name: var name } assembly && !SymbolEqualityComparer.Default.Equals(assembly, symbol.ContainingAssembly)
        && FieldNumberPolicy.IsFrameworkAssembly(name);

    private const string BaseClassAttribute = "Frelis.SPO.Abstractions.Metadata.SpoBaseClassAttribute";
    private const string MapInheritanceAttribute = "Frelis.SPO.Abstractions.Metadata.SpoMapInheritanceAttribute";
    private const string TypeNameAttribute = "Frelis.SPO.Abstractions.Metadata.SpoTypeNameAttribute";

    /// <summary>Whether a class is a persistent entity class (<c>[SpoEntity]</c> on it, in any assembly).</summary>
    internal static bool IsEntityClass(INamedTypeSymbol type) =>
        type.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == EntityAttribute);

    /// <summary>Whether a class is a <c>[SpoNonPersistent]</c> class (card P1.F5b.4).</summary>
    internal static bool IsNonPersistentClass(INamedTypeSymbol type) =>
        type.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == NonPersistentAttribute);

    // A non-persistent class has no [SpoEntity] id. The model still keys its classes by id, so the id is derived from the class name: the
    // same on every build, never stored, and never published to the id registry. It is a valid RFC 9562 UUID, version 8 (name-derived,
    // application-defined), so tools that parse UUIDs accept it.
    private static Guid NonPersistentId(string displayName)
    {
        using var hash = System.Security.Cryptography.SHA256.Create();
        var b = hash.ComputeHash(Encoding.UTF8.GetBytes("Frelis.SPO.NonPersistent:" + displayName));
        b[6] = (byte)((b[6] & 0x0F) | 0x80);
        b[8] = (byte)((b[8] & 0x3F) | 0x80);
        // Fields in textual (big-endian) order, so the version nibble is the first digit of the third group.
        var d = new byte[8];
        Array.Copy(b, 8, d, 0, 8);
        return new Guid((b[0] << 24) | (b[1] << 16) | (b[2] << 8) | b[3], (short)((b[4] << 8) | b[5]), (short)((b[6] << 8) | b[7]), d);
    }

    // The attributes a non-persistent class cannot have, because they describe storage (card P1.F5b.4).
    private static readonly (string Name, string Label)[] StorageAttributes =
    [
        (SoftDeleteAttribute, "[SpoSoftDelete]"),
        (VersioningAttribute, "[SpoVersioning]"),
        (MapInheritanceAttribute, "[SpoMapInheritance]"),
        (BaseObjectAttribute, "[SpoBaseObject]"),
        (CompanyOwnedAttribute, "[SpoCompanyOwned]"),
        (IndexAttribute, "[SpoIndex]"),
        (DatabaseKeyAttribute, "[SpoDatabaseKey]"),
        (LegacyColumnsAttribute, "[SpoLegacyColumns]"),
        (LegacyTypeColumnAttribute, "[SpoLegacyTypeColumn]"),
    ];

    private static void ReportNonPersistentSettings(
        INamedTypeSymbol symbol, string displayName, TypeDeclarationSyntax declaration, List<DiagnosticInfo> diagnostics, CancellationToken ct)
    {
        foreach (var attribute in symbol.GetAttributes())
            foreach (var (name, label) in StorageAttributes)
                if (attribute.AttributeClass?.ToDisplayString() == name)
                    diagnostics.Add(new(Diagnostics.NonPersistentSetting,
                        LocationInfo.From(attribute.ApplicationSyntaxReference?.GetSyntax(ct).GetLocation() ?? declaration.GetLocation()), Args(displayName, label)));
        foreach (var property in symbol.GetMembers().OfType<IPropertySymbol>())
            foreach (var attribute in property.GetAttributes())
            {
                var full = attribute.AttributeClass?.ToDisplayString();
                // The privacy attributes of step F16 (SpoGdpr, SpoPrivacy, SpoDataSubject) are matched by name so a class cannot hide a protected field here.
                var label = full == SequentialAttribute ? "[SpoSequential]"
                    : attribute.AttributeClass?.Name is { } n && (n == "SpoGdprAttribute" || n == "SpoPrivacyAttribute" || n == "SpoDataSubjectAttribute") ? "[" + n.Replace("Attribute", string.Empty) + "]"
                    : null;
                if (label is not null)
                    diagnostics.Add(new(Diagnostics.NonPersistentSetting,
                        LocationInfo.From(attribute.ApplicationSyntaxReference?.GetSyntax(ct).GetLocation() ?? declaration.GetLocation()), Args(displayName + "." + property.Name, label)));
            }
    }

    /// <summary>Whether a class is a <c>[SpoBaseClass]</c> class: shared fields above the roots, no table (D-84, card P1.F2b.1b).</summary>
    internal static bool IsBaseClassType(INamedTypeSymbol type) =>
        type.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == BaseClassAttribute);

    /// <summary>Whether a class holds persistent fields that a class below it continues: an entity class or a <c>[SpoBaseClass]</c> class.</summary>
    internal static bool IsPersistentParent(INamedTypeSymbol type) => IsEntityClass(type) || IsBaseClassType(type);

    /// <summary>The direct parent of a class when that parent holds persistent fields: an entity class or a <c>[SpoBaseClass]</c> class (D-84).</summary>
    internal static INamedTypeSymbol? ChainParentOf(INamedTypeSymbol symbol) =>
        symbol.BaseType is { } parent && IsPersistentParent(parent) ? parent : null;

    /// <summary>The direct parent of a class when that parent is a persistent entity class (D-84), otherwise null.</summary>
    internal static INamedTypeSymbol? EntityParentOf(INamedTypeSymbol symbol) =>
        symbol.BaseType is { } parent && IsEntityClass(parent) ? parent : null;

    // The entity ID written on a class, read from its attribute: a class of another assembly is read from its metadata.
    private static Guid? EntityIdOf(INamedTypeSymbol type) =>
        type.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == EntityAttribute) is { ConstructorArguments.Length: > 0 } attribute
        && attribute.ConstructorArguments[0].Value is string text && Guid.TryParse(text, out var parsed) && parsed != Guid.Empty ? parsed : null;

    // The class whose table stores the own fields of a class (D-84): the class itself when it is a root or has its own table,
    // else the nearest persistent parent that does.
    private static INamedTypeSymbol TableOwnerOf(INamedTypeSymbol type)
    {
        while (MapModeOf(type) == 0 && EntityParentOf(type) is { } parent)
            type = parent;
        return type;
    }

    // The SpoInheritance value written on a class (0 ParentTable, 1 OwnTable); a missing attribute reads as ParentTable.
    private static int MapModeOf(INamedTypeSymbol type) =>
        type.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == MapInheritanceAttribute) is { ConstructorArguments.Length: > 0 } attribute
        && attribute.ConstructorArguments[0].Value is int mode ? mode : 0;

    private const string DefaultPropertyAttribute = "System.ComponentModel.DefaultPropertyAttribute";
    private const string CompanyOwnedAttribute = "Frelis.SPO.Abstractions.Metadata.SpoCompanyOwnedAttribute";
    private const string SecurityRelevantAttribute = "Frelis.SPO.Abstractions.Metadata.SpoSecurityRelevantAttribute";

    /// <summary>
    /// Whether the entity class <paramref name="symbol"/> is company-owned (D-88, D-156): its root has <c>[SpoCompanyOwned]</c>. A root is the
    /// entity class with no persistent parent; a derived class takes its root's value (card P1.F2b.10; the attribute on it is SPO0079). A
    /// class of a referenced assembly is read from its metadata, so the rules of D-157 hold whenever the generator sees the attribute.
    /// </summary>
    internal static bool IsCompanyOwned(INamedTypeSymbol symbol)
    {
        var root = symbol;
        for (var parent = symbol.BaseType; parent is not null; parent = parent.BaseType)
            if (IsEntityClass(parent))
                root = parent;
        return root.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == CompanyOwnedAttribute);
    }

    /// <summary>
    /// The name of <c>[System.ComponentModel.DefaultProperty]</c> on the class, or on the nearest parent that declares one: a class's
    /// own attribute wins over its parent's (P1.F5.1c). A null or empty name declares "none" and still wins over a parent.
    /// </summary>
    internal static (string? Name, AttributeData? Attribute) DefaultPropertyOf(INamedTypeSymbol symbol)
    {
        for (var type = symbol; type is not null && type.SpecialType != SpecialType.System_Object; type = type.BaseType)
        {
            var attribute = type.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == DefaultPropertyAttribute);
            if (attribute is null)
                continue;
            var name = attribute.ConstructorArguments.Length == 1 ? attribute.ConstructorArguments[0].Value as string : null;
            return (string.IsNullOrEmpty(name) ? null : name, attribute);
        }
        return (null, null);
    }

    // D-110: a lite entity keeps only Id, so the switches and every system column name but IdColumn have nothing to act on. Each one is
    // reported where it is written: the attribute, or the named argument of [SpoBaseObject].
    private static void ReportLiteSettings(string displayName, AttributeData? baseObject, AttributeData? softDelete, AttributeData? versioning,
        SyntaxNode declaration, List<DiagnosticInfo> diagnostics, CancellationToken ct)
    {
        foreach (var (attribute, name) in new[] { (softDelete, "[SpoSoftDelete]"), (versioning, "[SpoVersioning]") })
            if (attribute is not null)
                diagnostics.Add(new(Diagnostics.SettingOnLiteObject,
                    LocationInfo.From(attribute.ApplicationSyntaxReference?.GetSyntax(ct).GetLocation() ?? declaration.GetLocation()), Args(displayName, name)));

        if (baseObject is null)
            return;
        var syntax = baseObject.ApplicationSyntaxReference?.GetSyntax(ct) as AttributeSyntax;
        foreach (var argument in baseObject.NamedArguments.Where(a => a.Key != "IdColumn"))
        {
            var location = syntax?.ArgumentList?.Arguments.FirstOrDefault(a => a.NameEquals?.Name.Identifier.ValueText == argument.Key)?.GetLocation()
                ?? syntax?.GetLocation() ?? declaration.GetLocation();
            diagnostics.Add(new(Diagnostics.SettingOnLiteObject, LocationInfo.From(location), Args(displayName, argument.Key)));
        }
    }

    // D-118 (1), D-135, cards P1.F20.3a and 3b: the columns of [SpoLegacyColumns], checked here as Core checks identifiers (ASCII letters,
    // digits and underscore, not starting with a digit; the provider's length limit is Core's at activation). The initializer of the
    // settings, without braces; empty when the attribute names nothing or everything it names is refused.
    private static string LegacyColumns(AttributeData attribute, string displayName, BaseLevel level, AttributeData? softDelete, AttributeData? versioning,
        SyntaxNode declaration, List<DiagnosticInfo> diagnostics, CancellationToken ct)
    {
        var named = attribute.NamedArguments.Where(static a => a.Key is "SoftDeleteMarker" or "LockCounter" && a.Value.Value is not null).ToArray();
        if (named.Length == 0)
            return string.Empty;
        var location = LocationInfo.From(attribute.ApplicationSyntaxReference?.GetSyntax(ct).GetLocation() ?? declaration.GetLocation());
        if (level == BaseLevel.Lite)
        {
            diagnostics.Add(new(Diagnostics.SettingOnLiteObject, location, Args(displayName, "[SpoLegacyColumns]")));
            return string.Empty;
        }
        var initializers = new List<string>(2);
        foreach (var argument in named.OrderByDescending(static a => a.Key, StringComparer.Ordinal)) // the marker first
        {
            var marker = argument.Key == "SoftDeleteMarker";
            var name = (string)argument.Value.Value!; // Safe: only arguments with a value are listed.
            if (!IsColumnIdentifier(name))
                diagnostics.Add(new(Diagnostics.LegacyColumnName, location, Args(displayName, argument.Key)));
            else if (SwitchOf(marker ? softDelete : versioning) == "false")
                diagnostics.Add(new(marker ? Diagnostics.DeleteMarkerWithoutSoftDelete : Diagnostics.LockCounterWithoutVersioning, location, Args(displayName)));
            else
                initializers.Add((marker ? "SoftDeleteMarkerColumn = " : "LockCounterColumn = ") + SymbolDisplay.FormatLiteral(name, quote: true));
        }
        return string.Join(", ", initializers);
    }

    // D-118 (1), card P1.F20.7: the names go through as literals; Core checks them as identifiers when the model is built (SPO1003), and a
    // name that was left out is the empty one, which is none.
    private static string LegacyTypeExpression(AttributeData attribute)
    {
        string Literal(string? text) => SymbolDisplay.FormatLiteral(text ?? string.Empty, quote: true);
        string Named(string name) => Literal(attribute.NamedArguments.FirstOrDefault(a => a.Key == name).Value.Value as string);
        var column = Literal(attribute.ConstructorArguments.FirstOrDefault().Value as string);
        return $"new {MetadataNamespace}.SpoLegacyTypeColumn({column}, {Named("TypeTable")}, {Named("IdColumn")}, {Named("NameColumn")})";
    }

    private static bool IsColumnIdentifier(string name) =>
        name.Length > 0 && (IsAsciiLetter(name[0]) || name[0] == '_') && name.All(static c => IsAsciiLetter(c) || c is >= '0' and <= '9' || c == '_');

    private static bool IsAsciiLetter(char c) => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z';

    // The constructor argument of [SpoSoftDelete]/[SpoVersioning] (true when written without one), or null when the attribute is absent.
    private static string SwitchOf(AttributeData? attribute) =>
        attribute is null ? "null" : attribute.ConstructorArguments.Length > 0 && attribute.ConstructorArguments[0].Value is false ? "false" : "true";

    // Switches that were written; one that was left out is null and inherits the model (D-52, D-77).
    private static string BaseObjectSettingsExpression(AttributeData? attribute, string softDelete, string versioning)
    {
        // Column names are passed through as literals; Core validates them as identifiers at activation (SPO1003).
        string Name(string name) =>
            attribute is not null && attribute.NamedArguments.FirstOrDefault(a => a.Key == name).Value.Value is string text ? SymbolDisplay.FormatLiteral(text, quote: true) : "null";
        var names = new[] { "IdColumn", "CreatedAtColumn", "ModifiedAtColumn", "IsDeletedColumn", "DeletedAtColumn", "VersionColumn" }.Select(Name).ToArray();
        var columns = names.All(n => n == "null") ? string.Empty : ", " + string.Join(", ", names);
        return $"new {MetadataNamespace}.SpoBaseObjectSettings({softDelete}, {versioning}{columns})";
    }

    private static EntityModel Rejected(
        INamedTypeSymbol symbol, string displayName, LocationInfo location, List<DiagnosticInfo> diagnostics) =>
        new(null, default, symbol.Name, displayName, null, location, default, new(diagnostics.ToImmutableArray()));

    // Matches OriginalDefinition by namespace and metadata name, so SPOObject<string> and SPOObject<Guid> are the same level. Only the
    // direct base counts: a class between the entity and a level (a persistent parent) is None until inheritance mapping (step F2b).
    // The key type is the type argument the level was constructed with; SPOBaseObject's comes from its own base, SPOObject<Guid>.
    private static (BaseLevel Level, ITypeSymbol? KeyType) BaseLevelOf(INamedTypeSymbol symbol)
    {
        var direct = symbol.BaseType;
        // D-84: [SpoBaseClass] classes sit between a root and its framework level.
        while (direct is not null && IsBaseClassType(direct))
            direct = direct.BaseType;
        if (direct is null || direct.ContainingNamespace?.ToDisplayString() != EntitiesNamespace)
            return (BaseLevel.None, null);
        var original = direct.OriginalDefinition;
        switch (original.MetadataName)
        {
            case "SPOLiteObject`1":
                return (BaseLevel.Lite, direct.TypeArguments[0]);
            case "SPOObject`1":
                return (BaseLevel.Full, direct.TypeArguments[0]);
            case "SPOBaseObject":
                for (var type = direct.BaseType; type is not null; type = type.BaseType)
                    if (type.OriginalDefinition.MetadataName == "SPOObject`1" && type.ContainingNamespace?.ToDisplayString() == EntitiesNamespace)
                        return (BaseLevel.Full, type.TypeArguments[0]);
                return (BaseLevel.None, null);
            default:
                return (BaseLevel.None, null);
        }
    }

    // Every base type of the entity up to, not including, object: the framework levels and the root.
    private static IEnumerable<INamedTypeSymbol> BaseChain(INamedTypeSymbol symbol)
    {
        for (var type = symbol.BaseType; type is not null && type.SpecialType != SpecialType.System_Object; type = type.BaseType)
            yield return type;
    }

    // D-110: Guid, string, int or long, never nullable (string? or int?).
    private static bool IsSupportedKeyType(ITypeSymbol type) =>
        type.NullableAnnotation != NullableAnnotation.Annotated
        && (type.SpecialType is SpecialType.System_String or SpecialType.System_Int32 or SpecialType.System_Int64
            || type is INamedTypeSymbol { Name: "Guid", ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true } });

    // Name-based: a same-named member hides the base member whether or not it uses `new`. Overrides and
    // compiler-generated members do not hide, and private base members are not inherited. Every type in the chain reserves its names,
    // and so do the row members the generator writes into the class (an override of SlotOf too, because the generator writes that one).
    private static IEnumerable<ISymbol> OwnMembersHidingBase(INamedTypeSymbol symbol)
    {
        var inheritedNames = new HashSet<string>(BaseChain(symbol).SelectMany(t => t.GetMembers())
            .Where(m => m.DeclaredAccessibility != Accessibility.Private && IsDataMember(m)).Select(m => m.Name));
        return symbol.GetMembers()
            .Where(m => IsDataMember(m) && !m.IsImplicitlyDeclared && m.Locations.Length > 0)
            .Where(m => GeneratedMemberNames.Contains(m.Name) || (!m.IsOverride && inheritedNames.Contains(m.Name)));
    }

    private static bool IsDataMember(ISymbol member) =>
        member is IPropertySymbol or IFieldSymbol or IEventSymbol or IMethodSymbol { MethodKind: MethodKind.Ordinary };

    private static bool IsGenericChain(INamedTypeSymbol symbol)
    {
        for (var type = symbol; type is not null; type = type.ContainingType)
            if (type.IsGenericType)
                return true;
        return false;
    }

    private static EquatableArray<string> Args(params string[] args) => new(args.ToImmutableArray());

    private static bool IsPartialChain(INamedTypeSymbol symbol, TypeDeclarationSyntax declaration)
    {
        if (!declaration.Modifiers.Any(SyntaxKind.PartialKeyword))
            return false;
        for (var container = symbol.ContainingType; container is not null; container = container.ContainingType)
        {
            var partial = container.DeclaringSyntaxReferences
                .Select(r => r.GetSyntax())
                .OfType<TypeDeclarationSyntax>()
                .Any(d => d.Modifiers.Any(SyntaxKind.PartialKeyword));
            if (!partial)
                return false;
        }
        return true;
    }

    private static string Keyword(INamedTypeSymbol type) => type switch
    {
        { IsRecord: true, TypeKind: TypeKind.Struct } => "record struct",
        { IsRecord: true } => "record",
        { TypeKind: TypeKind.Struct } => "struct",
        { TypeKind: TypeKind.Interface } => "interface",
        _ => "class",
    };

    private static bool TryMapType(ITypeSymbol type, out string typeExpression, out bool nullable, out string? enumUnderlying, out string? enumMembers)
    {
        var inner = type;
        nullable = false;
        enumUnderlying = null;
        enumMembers = null;
        if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } named)
        {
            inner = named.TypeArguments[0];
            nullable = true;
        }
        else if (type.IsReferenceType)
            nullable = type.NullableAnnotation == NullableAnnotation.Annotated;

        inner = inner.WithNullableAnnotation(NullableAnnotation.NotAnnotated);
        typeExpression = inner.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

        if (inner is INamedTypeSymbol { TypeKind: TypeKind.Enum, EnumUnderlyingType: { } underlying } enumType)
        {
            enumUnderlying = underlying.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            // A ulong member above long.MaxValue cannot be written as a long literal; the property is rejected (SPO0009) anyway.
            if (underlying.SpecialType != SpecialType.System_UInt64)
                enumMembers = EnumMembersExpression(enumType);
        }

        return inner.TypeKind == TypeKind.Enum
            || inner.SpecialType is SpecialType.System_Boolean or SpecialType.System_Int32 or SpecialType.System_Int64
                or SpecialType.System_Decimal or SpecialType.System_Double or SpecialType.System_String
                or SpecialType.System_DateTime
            || inner.ToDisplayString() is "System.Guid" or "System.DateTimeOffset" or "System.DateOnly" or "System.TimeOnly"
            || inner is IArrayTypeSymbol { Rank: 1, ElementType.SpecialType: SpecialType.System_Byte };
    }

    // The explicit name is validated by Core at activation, so any string is passed through as a literal (D-52).
    private static string? ColumnNameOf(IPropertySymbol property) =>
        property.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == ColumnAttribute)?
            .ConstructorArguments is { Length: > 0 } arguments ? arguments[0].Value as string : null;

    // Member names and values come from the compiler, so Core never reflects over the enum (D-50).
    private static string EnumMembersExpression(INamedTypeSymbol enumType)
    {
        var members = enumType.GetMembers().OfType<IFieldSymbol>().Where(f => f.HasConstantValue).Select(f =>
            $"new {MetadataNamespace}.SpoEnumMember({SymbolDisplay.FormatLiteral(f.Name, quote: true)}, "
            + $"{Convert.ToInt64(f.ConstantValue, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture)}L)");
        return $"new {MetadataNamespace}.SpoEnumMember[] {{ {string.Join(", ", members)} }}";
    }

    private static void ReportWarnings(SourceProductionContext spc, ImmutableArray<EntityModel> models, Compilation compilation)
    {
        foreach (var model in models)
            foreach (var warning in model.Warnings.Items)
            {
                if (HasFieldNumberAdvice(warning.Descriptor))
                    continue;
                var tree = compilation.SyntaxTrees.FirstOrDefault(t => t.FilePath == warning.Location.FilePath);
                var location = tree is null ? warning.Location.ToLocation() : Location.Create(tree, warning.Location.Span);
                spc.ReportDiagnostic(Diagnostic.Create(warning.Descriptor, location, warning.Args.Items.ToArray<object?>()));
            }
    }

    private static IncrementalValueProvider<ImmutableArray<EntityModel>> RegisterEntityOutput(
        IncrementalGeneratorInitializationContext context, IncrementalValuesProvider<EntityModel> models)
    {
        var all = models.Collect();
        var duplicates = all.Select(static (entities, _) => new EquatableArray<Guid>([.. entities
            .Where(entity => entity.Id is not null)
            .GroupBy(entity => entity.Id!.Value)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .OrderBy(id => id)]));

        // Keep the eligible models separate so a change to one declaration does not rerender its neighbors.
        var eligible = models.Combine(duplicates)
            .Where(static input => input.Left.Diagnostics.Items.Length == 0 && input.Left.Id is { } id && !input.Right.Items.Contains(id))
            .Select(static (input, _) => input.Left);
        context.RegisterSourceOutput(eligible, static (spc, model) => spc.AddSource(HintName(model), Render(model, model.Id!.Value)));
        context.RegisterSourceOutput(all.Combine(duplicates), static (spc, input) => ReportEntityDiagnostics(spc, input.Left, input.Right.Items));
        return all;
    }

    private static void ReportEntityDiagnostics(SourceProductionContext spc, ImmutableArray<EntityModel> models, ImmutableArray<Guid> duplicates)
    {
        // D-84: an abstract entity is a root or a parent; it is only worth declaring with a derived class, which may live in another assembly.
        var parents = new HashSet<string>(models.Where(m => m.ParentDisplayName is not null).Select(m => m.ParentDisplayName!), StringComparer.Ordinal);
        foreach (var model in models)
            if (model.IsAbstract && model.Id is not null && model.Diagnostics.Items.Length == 0 && !parents.Contains(model.DisplayName))
                spc.ReportDiagnostic(Diagnostic.Create(Diagnostics.AbstractEntity, model.ClassLocation.ToLocation(), model.DisplayName));

        foreach (var model in models)
        {
            foreach (var diagnostic in model.Diagnostics.Items)
            {
                if (HasFieldNumberAdvice(diagnostic.Descriptor))
                    continue;
                spc.ReportDiagnostic(CreateEntityDiagnostic(diagnostic, model.DisplayName));
            }

            if (model.Id is { } id && duplicates.Contains(id))
                spc.ReportDiagnostic(Diagnostic.Create(
                    Diagnostics.DuplicateEntityId, model.ClassLocation.ToLocation(), model.DisplayName, id.ToString("D")));
        }
    }

    private static Diagnostic CreateEntityDiagnostic(DiagnosticInfo diagnostic, string displayName)
    {
        var descriptor = diagnostic.Descriptor;
        var location = diagnostic.Location.ToLocation();
        var args = diagnostic.Args.Items;
        if (descriptor.Id is "SPO0087" or "SPO0088")
        {
            var suggestion = args.Length > 4 && args[4].Length > 0 ? args[4] : null;
            var reason = suggestion is null ? DiagnosticMessages.Localizable(descriptor.Id + "_Reason" + args[3])
                : DiagnosticMessages.Localizable("SPO0087_ReasonNumberSuggested", suggestion);
            var properties = suggestion is null ? null : ImmutableDictionary<string, string?>.Empty.Add("valueMemberNumber", suggestion);
            return Diagnostic.Create(descriptor, location, properties, args[0], args[1], args[2], reason);
        }
        // The suggested GUID is created here, not in the model, so the model stays equal between runs.
        if (descriptor.Id == "SPO0002")
            return Diagnostic.Create(descriptor, location, displayName, Guid.NewGuid().ToString("D"));
        if (descriptor.Id == "SPO0032")
            return Diagnostic.Create(descriptor, location, args[0], args[1], DiagnosticMessages.Localizable("SPO0032_Reason" + args[2]));
        if (descriptor.Id == "SPO0050")
            return Diagnostic.Create(descriptor, location, args[0], args[1], args[2], DiagnosticMessages.Localizable("SPO0050_Reason" + args[3]));
        return diagnostic.ToDiagnostic();
    }

    private static void EmitBaseClasses(SourceProductionContext spc, ImmutableArray<EntityModel> models)
    {
        foreach (var model in models)
        {
            foreach (var diagnostic in model.Diagnostics.Items)
                if (!HasFieldNumberAdvice(diagnostic.Descriptor))
                    spc.ReportDiagnostic(CreateEntityDiagnostic(diagnostic, model.DisplayName));
            if (model.Diagnostics.Items.Length > 0)
                continue;
            var sb = new StringBuilder();
            sb.AppendLine("// <auto-generated/>");
            sb.AppendLine("#nullable enable");
            if (model.Namespace is not null)
                sb.Append("namespace ").Append(model.Namespace).AppendLine(" {");
            foreach (var container in model.Containers.Items)
                sb.Append("partial ").Append(container.Keyword).Append(' ').Append(container.Name).AppendLine(" {");
            sb.Append("partial class ").Append(model.Name).AppendLine(" {");
            RenderRows(sb, model, withKey: false);
            sb.AppendLine("}");
            foreach (var _ in model.Containers.Items)
                sb.AppendLine("}");
            if (model.Namespace is not null)
                sb.AppendLine("}");
            spc.AddSource(HintName(model).Replace(".SpoMetadata.g.cs", ".SpoBaseClass.g.cs"), sb.ToString());
        }
    }

    private static string HintName(EntityModel model)
    {
        var name = new StringBuilder();
        foreach (var ch in model.DisplayName)
            name.Append(char.IsLetterOrDigit(ch) ? ch : '_');
        // Sanitizing maps different names to the same text (A.B_C, A_B.C); the hash of the real name keeps them apart.
        return name + "_" + StableHash(model.DisplayName) + ".SpoMetadata.g.cs";
    }

    private static string StableHash(string text)
    {
        var hash = 2166136261u;
        foreach (var ch in text)
            hash = unchecked((hash ^ ch) * 16777619u);
        return hash.ToString("x8");
    }

    private static string Render(EntityModel model, Guid id)
    {
        var sb = new StringBuilder();
        sb.AppendLine("// <auto-generated/>");
        sb.AppendLine("#nullable enable");
        if (model.Namespace is not null)
            sb.Append("namespace ").Append(model.Namespace).AppendLine(" {");
        foreach (var container in model.Containers.Items)
            sb.Append("partial ").Append(container.Keyword).Append(' ').Append(container.Name).AppendLine(" {");

        sb.Append("partial class ").Append(model.Name).AppendLine(" {");
        sb.Append("    /// <summary>Generated metadata of this entity.</summary>").AppendLine();
        // A class below a persistent parent hides the parent's static metadata (D-84).
        sb.Append(model.ParentDisplayName is null ? "    public static " : "    public static new ").Append(MetadataNamespace).Append(".EntityMetadata SpoMetadata { get; } = new ")
          .Append(MetadataNamespace).AppendLine(".EntityMetadata(");
        sb.Append("        new ").Append(MetadataNamespace).Append(".EntityId(new global::System.Guid(\"").Append(id.ToString("D")).AppendLine("\")),");
        sb.Append("        ").Append(SymbolDisplay.FormatLiteral(model.DisplayName, quote: true)).AppendLine(",");
        sb.Append("        new ").Append(MetadataNamespace).AppendLine(".PropertyMetadata[]");
        sb.AppendLine("        {");
        foreach (var p in model.Properties.Items)
        {
            if (p.DeclaringType is not null)
            {
                // A parent's reference (D-84) or numbered field (card P1.F2b.10): the parent's own metadata entry, whose delegates reach the
                // parent's private storage and which carries the number's settings.
                sb.Append("            global::System.Linq.Enumerable.First(").Append(p.DeclaringType).Append(".SpoMetadata.Properties, static p => p.Number == ")
                  .Append(p.Number).AppendLine("),");
                continue;
            }
            sb.Append("            new ").Append(MetadataNamespace).Append(".PropertyMetadata(")
              .Append(p.Number).Append(", ").Append(SymbolDisplay.FormatLiteral(p.Name, quote: true))
              .Append(", typeof(").Append(p.ClrTypeExpression).Append("), ").Append(p.IsNullable ? "true" : "false")
              .Append(", ").Append(p.EnumUnderlyingTypeExpression is null ? "null" : "typeof(" + p.EnumUnderlyingTypeExpression + ")").AppendLine(",");
            var storedType = p.ClrTypeExpression + (p.IsNullable ? "?" : string.Empty);
            var suppress = p.IsNullable ? string.Empty : "!";
            if (p.Reference is not null)
            {
                // The boxed path moves the stored key; the setter also takes the target object (D-83).
                var field = "((" + model.Name + ")o)." + ReferenceField(p.Name);
                sb.Append("                static o => ").Append(field).AppendLine(".KeyObject,");
                if (p.Reference.BackingField is { } backing)
                    // D-180: the field the class keeps the target in follows the stored reference (a key leaves the target unknown, a rollback puts one back).
                    sb.Append("                static (o, v) => { ((").Append(model.Name).Append(")o).SpoStoreReference(").Append(p.Slot).Append(", ")
                      .Append(SymbolDisplay.FormatLiteral(p.Name, quote: true)).Append(", ref ").Append(field).Append(", v, ").Append(p.Reference.AssociationLiteral).Append("); ")
                      .Append(BackingSync(model.Name, p.Name, backing)).Append(" }");
                else
                    sb.Append("                static (o, v) => ((").Append(model.Name).Append(")o).SpoStoreReference(").Append(p.Slot).Append(", ")
                      .Append(SymbolDisplay.FormatLiteral(p.Name, quote: true)).Append(", ref ").Append(field).Append(", v, ").Append(p.Reference.AssociationLiteral).Append(')');
            }
            else if (p.DatabaseValue is not null)
            {
                var self = "((" + model.Name + ")o)";
                var backing = self + "." + p.Access!.BackingField;
                sb.Append("                static o => (object?)").Append(backing).AppendLine(",")
                  .Append("                static (o, v) => ").Append(self).Append(".SpoStoreDatabaseValue(").Append(p.Slot).Append(", ")
                  .Append(SymbolDisplay.FormatLiteral(p.Name, quote: true)).Append(", ref ").Append(backing).Append(", (")
                  .Append(storedType).Append(")v").Append(suppress).Append(')');
            }
            else
                sb.Append("                static o => (object?)((").Append(model.Name).Append(")o).").Append(SetterCalls.Identifier(p.Name)).AppendLine(",")
                  .Append("                static (o, v) => ((").Append(model.Name).Append(")o).").Append(SetterCalls.Identifier(p.Name))
                  .Append(" = (").Append(storedType).Append(")v").Append(suppress);
            sb
              .Append(p.EnumMembersExpression is null ? string.Empty : ", enumMembers: " + p.EnumMembersExpression)
              .Append(p.ColumnName is null ? string.Empty : ", columnName: " + SymbolDisplay.FormatLiteral(p.ColumnName, quote: true))
              .Append(Initializer(p, model.Name)).AppendLine(",");
        }
        sb.Append("        }, ").Append(model.CanCreateInstance ? "static () => new " + model.Name + "()" : "null")
          .Append(", ").Append(model.TableName is null ? "null" : SymbolDisplay.FormatLiteral(model.TableName, quote: true))
          .Append(model.BaseObjectExpression is null ? string.Empty : ", " + model.BaseObjectExpression)
          .Append(model.TablePrefix is null ? string.Empty : ", tablePrefix: " + SymbolDisplay.FormatLiteral(model.TablePrefix, quote: true)).AppendLine(")");
        sb.AppendLine("    {");
        if (model.IsNonPersistent)
            sb.AppendLine("        IsPersistent = false,");
        if (model.Associations.Items.Length > 0 || model.ParentType is not null)
            RenderAssociationMetadata(sb, model);
        RenderHooks(sb, model);
        // The literal name, read by nothing at run time through reflection (D-101).
        if (model.DatabaseSchema is not null)
            sb.Append("        Schema = ").Append(SymbolDisplay.FormatLiteral(model.DatabaseSchema, quote: true)).AppendLine(",");
        if (model.DatabaseKey)
            sb.AppendLine("        KeyGeneration = " + MetadataNamespace + ".SpoKeyGeneration.Database,");
        if (model.CompanyOwned)
            sb.AppendLine("        CompanyOwned = true,");
        if (model.LegacyTypeExpression is not null)
            sb.Append("        LegacyTypeColumn = ").Append(model.LegacyTypeExpression).AppendLine(",");
        if (model.SecurityRelevant)
            sb.AppendLine("        SecurityRelevant = true,");
        if (model.IsDataSubject)
            sb.AppendLine("        IsDataSubject = true,");
        if (model.AuditLevel is { } auditLevel)
            sb.AppendLine("        AuditLevel = " + AuditLevelExpression(auditLevel) + ",");
        if (model.RootTypeName is not null)
            sb.Append("        TypeName = ").Append(SymbolDisplay.FormatLiteral(model.RootTypeName, quote: true)).AppendLine(",");
        if (model.Hierarchy is { } hierarchy)
        {
            sb.Append("        Hierarchy = new ").Append(MetadataNamespace).Append(".HierarchyMetadata(")
              .Append("new ").Append(MetadataNamespace).Append(".EntityId(new global::System.Guid(\"").Append(hierarchy.RootId.ToString("D")).Append("\")), ")
              .Append("new ").Append(MetadataNamespace).Append(".EntityId(new global::System.Guid(\"").Append(hierarchy.ParentId.ToString("D")).Append("\")), ")
              .Append(MetadataNamespace).Append(".SpoInheritance.").Append(hierarchy.Mode == 1 ? "OwnTable" : "ParentTable").Append(", ")
              .Append("new ").Append(MetadataNamespace).Append(".EntityId(new global::System.Guid(\"").Append(hierarchy.TableId.ToString("D")).Append("\")), ")
              .Append(hierarchy.ParentSlotEnd).Append(", new int[] { ").Append(string.Join(", ", hierarchy.ParentFieldNumbers.Items)).Append(" }")
              .Append(hierarchy.TypeName is null ? string.Empty : ", " + SymbolDisplay.FormatLiteral(hierarchy.TypeName, quote: true)).AppendLine("),");
        }
        if (model.DefaultProperty is not null)
            sb.Append("        DefaultProperty = ").Append(SymbolDisplay.FormatLiteral(model.DefaultProperty, quote: true)).AppendLine(",");
        if (model.FileStore is { } fileStore)
            sb.Append("        FileStore = ").Append(fileStore).AppendLine(",");
        if (model.FileLimits.Items.Length > 0)
            sb.Append("        FileLimits = new ").Append(MetadataNamespace).Append(".SpoFileLimitMetadata[] { ")
              .Append(string.Join(", ", model.FileLimits.Items)).AppendLine(" },");
        RenderIndexMetadata(sb, model);
        RenderGlobalFilterMetadata(sb, model);
        RenderAliasMetadata(sb, model);
        RenderRowAccess(sb, model);
        sb.AppendLine("    };");
        RenderNavigations(sb, model);
        RenderSeriesHelpers(sb, model);
        RenderRows(sb, model);
        RenderAliasesOf(sb, model);
        sb.AppendLine("}");

        foreach (var _ in model.Containers.Items)
            sb.AppendLine("}");
        if (model.Namespace is not null)
            sb.AppendLine("}");
        return sb.ToString();
    }
}
