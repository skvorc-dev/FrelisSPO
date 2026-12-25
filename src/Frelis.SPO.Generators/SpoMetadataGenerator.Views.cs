using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Frelis.SPO.Generators;

public sealed partial class SpoMetadataGenerator
{
    private const string ViewAttribute = "Frelis.SPO.Abstractions.Metadata.SpoViewAttribute";
    private const string ViewFilterAttribute = "Frelis.SPO.Abstractions.Metadata.SpoViewFilterAttribute";
    private const string ViewUnrestrictedAttribute = "Frelis.SPO.Abstractions.Metadata.SpoViewUnrestrictedAttribute";
    private const string FilterContextType = "Frelis.SPO.Abstractions.Query.SpoFilterContext";
    internal const string ViewTrackingName = "SpoViews";
    private const string ViewSource = EntitiesNamespace + ".ISpoViewSource";

    private static ViewModel AnalyzeView(GeneratorAttributeSyntaxContext context, CancellationToken ct)
    {
        var view = (INamedTypeSymbol)context.TargetSymbol;
        var declaration = (TypeDeclarationSyntax)context.TargetNode;
        var displayName = view.ToDisplayString();
        var location = LocationInfo.From(declaration.Identifier.GetLocation());
        var attribute = context.Attributes[0];
        var model = new ViewModel(displayName, null, view.Name, null, null,
            location, default, default, null);
        ViewModel Error(DiagnosticDescriptor descriptor, params string[] args) =>
            model with { Diagnostic = new(descriptor, location, Args([displayName, .. args])) };

        if (view is not { TypeKind: TypeKind.Class, IsRecord: false, IsAbstract: false }
            || IsGenericChain(view) || !IsPartialChain(view, declaration)
            || view.GetMembers("Id").Length > 0 || view.GetMembers("SpoMetadata").Length > 0
            || !view.InstanceConstructors.Any(static constructor => constructor.Parameters.Length == 0))
            return Error(Diagnostics.ViewClass);

        var declaredDefault = view.GetMembers().OfType<IPropertySymbol>().FirstOrDefault(static property => DefaultAttributeOf(property) is not null);
        if (declaredDefault is not null)
            return model with { Diagnostic = new(Diagnostics.ColumnDefaultPlacement, location, Args(displayName + "." + declaredDefault.Name)) };

        var parent = view.BaseType;
        if (parent is null || parent.ContainingNamespace.ToDisplayString() != EntitiesNamespace
            || parent.MetadataName is not ("SPOBaseView" or "SPOBaseView`1"))
            return Error(Diagnostics.ViewBase);
        var rowBase = parent.Arity == 0 ? parent.BaseType : parent;
        if (rowBase is null || rowBase.TypeArguments.Length != 1 || !IsSupportedKeyType(rowBase.TypeArguments[0]))
            return Error(Diagnostics.ViewBase);

        var raw = attribute.ConstructorArguments.FirstOrDefault().Value as string;
        if (!Guid.TryParse(raw, out var id) || id == Guid.Empty)
            return Error(Diagnostics.ViewId);

        model = model with
        {
            Id = id,
            Namespace = view.ContainingNamespace.IsGlobalNamespace ? null : view.ContainingNamespace.ToDisplayString(),
            Containers = new([.. ViewContainers(view)]),
            Name = attribute.NamedArguments.FirstOrDefault(a => a.Key == "Name").Value.Value as string,
            Prefix = attribute.NamedArguments.FirstOrDefault(a => a.Key == "ViewPrefix").Value.Value as string,
            Existing = attribute.NamedArguments.FirstOrDefault(a => a.Key == "Existing").Value.Value is true,
            Schema = attribute.NamedArguments.FirstOrDefault(a => a.Key == "Schema").Value.Value as string,
            IdColumn = attribute.NamedArguments.FirstOrDefault(a => a.Key == "IdColumn").Value.Value as string,
        };
        if (model.Existing)
        {
            if (!IsViewIdentifier(model.IdColumn))
                return Error(Diagnostics.ExistingViewIdColumn);
            if (view.GetMembers("Define").Length > 0)
                return Error(Diagnostics.ExistingViewDefinition);
            if (model.Name is not null && !IsViewIdentifier(model.Name))
                return Error(Diagnostics.ExistingViewIdentifier, nameof(model.Name));
            if (model.Schema is not null && !IsViewIdentifier(model.Schema))
                return Error(Diagnostics.ExistingViewIdentifier, nameof(model.Schema));
        }

        var properties = new List<ViewProperty> { ViewPropertyOf("Id", rowBase.TypeArguments[0], null) };
        foreach (var property in view.GetMembers().OfType<IPropertySymbol>().Where(static p => !p.IsStatic))
        {
            ct.ThrowIfCancellationRequested();
            if (property is not { IsPartialDefinition: true, PartialImplementationPart: null, IsIndexer: false,
                    GetMethod: not null, SetMethod.IsInitOnly: true }
                || property.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(ct) is not PropertyDeclarationSyntax { AccessorList: { } accessors } syntax
                || syntax.Modifiers.Any(SyntaxKind.AbstractKeyword) || property.ReturnsByRef || property.ReturnsByRefReadonly)
                return Error(Diagnostics.ViewProperty, property.Name);

            var member = ViewPropertyOf(property.Name, property.Type, syntax.Modifiers.ToString());
            if (model.Existing && ColumnNameOf(property) is { } column)
            {
                if (!IsViewIdentifier(column))
                    return Error(Diagnostics.ExistingViewIdentifier, property.Name);
                member = member with { ColumnName = column };
            }
            if (member.EnumType is null && !RowMethods.ContainsKey(member.Type))
                return Error(Diagnostics.ViewProperty, property.Name);
            properties.Add(member with
            {
                Accessors = "{ " + string.Join(" ", accessors.Accessors.Select(accessor =>
                    (accessor.Modifiers.Count > 0 ? accessor.Modifiers + " " : string.Empty)
                    + (accessor.IsKind(SyntaxKind.GetAccessorDeclaration) ? "get => field;" : "init => field = value;"))) + " }",
            });
        }
        // Stable slot order even when a view is split across multiple source files.
        properties.Sort(1, properties.Count - 1, Comparer<ViewProperty>.Create(static (a, b) => StringComparer.Ordinal.Compare(a.Name, b.Name)));

        if (!model.Existing)
        {
            var contract = view.Interfaces.FirstOrDefault(i => i.OriginalDefinition.MetadataName == "ISpoView`1"
                && i.ContainingNamespace.ToDisplayString() == EntitiesNamespace
                && SymbolEqualityComparer.Default.Equals(i.TypeArguments[0], view));
            var method = contract?.GetMembers("Define").SingleOrDefault() is { } definition
                ? view.FindImplementationForInterfaceMember(definition) as IMethodSymbol
                : null;
            if (method is not { IsStatic: true, Name: "Define" }
                || method.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(ct) is not MethodDeclarationSyntax syntaxMethod)
                return Error(Diagnostics.ViewDefinition);

            var expression = syntaxMethod.ExpressionBody?.Expression;
            if (syntaxMethod.Body is { Statements.Count: 1 } block && block.Statements[0] is ReturnStatementSyntax singleReturn)
                expression = singleReturn.Expression;
            if (expression is null)
                return Error(Diagnostics.ViewDefinition);

            var semantic = context.SemanticModel.Compilation.GetSemanticModel(expression.SyntaxTree);
            if (Unparenthesized(expression) is not InvocationExpressionSyntax select
                || (select.ArgumentList.Arguments.FirstOrDefault(static a => a.NameColon?.Name.Identifier.ValueText == "selector")
                    ?? select.ArgumentList.Arguments.LastOrDefault())?.Expression is not LambdaExpressionSyntax { ExpressionBody: { } projection }
                || Unparenthesized(projection) is not BaseObjectCreationExpressionSyntax
                    { Initializer: { } initializer } creation
                || !SymbolEqualityComparer.Default.Equals(semantic.GetTypeInfo(creation, ct).Type, view))
                return Error(Diagnostics.ViewProjection);

            var assignments = new Dictionary<string, ExpressionSyntax>(StringComparer.Ordinal);
            foreach (var entry in initializer.Expressions)
            {
                if (entry is not AssignmentExpressionSyntax { RawKind: (int)SyntaxKind.SimpleAssignmentExpression, Left: IdentifierNameSyntax target } assignment
                    || assignments.ContainsKey(target.Identifier.ValueText))
                    return Error(Diagnostics.ViewAssignment, entry.ToString());
                assignments.Add(target.Identifier.ValueText, assignment.Right);
            }

            if (!assignments.TryGetValue("Id", out var key) || !IsNonNullableKey(semantic.GetTypeInfo(key, ct)))
                return Error(Diagnostics.ViewKey);
            foreach (var property in properties)
                if (!assignments.ContainsKey(property.Name))
                    return Error(Diagnostics.ViewAssignment, property.Name);
            foreach (var name in assignments.Keys)
                if (!properties.Any(property => property.Name == name))
                    return Error(Diagnostics.ViewAssignment, name);

            if (!IsQueryableSelect(semantic.GetSymbolInfo(select, ct)))
                return Error(Diagnostics.ViewProjection);

            if (semantic.GetOperation(expression, ct) is { } operation
                && InvalidViewValue(operation, method.Parameters[0], creation) is { } invalid)
                return Error(invalid.Descriptor, invalid.Expression);
        }

        var (defaultProperty, _) = DefaultPropertyOf(view);
        if (defaultProperty is not null && !properties.Any(p => p.Name == defaultProperty))
            return Error(Diagnostics.DefaultPropertyNotPersistent, defaultProperty);

        string? unrestrictedReason = null;
        if (view.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == ViewUnrestrictedAttribute) is { } unrestrictedAttr)
        {
            unrestrictedReason = unrestrictedAttr.ConstructorArguments.FirstOrDefault().Value as string;
            if (string.IsNullOrWhiteSpace(unrestrictedReason))
                return Error(Diagnostics.ViewClass);
        }

        var filters = new List<GlobalFilterModel>();
        foreach (var member in view.GetMembers().OfType<IPropertySymbol>())
        {
            if (member.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == ViewFilterAttribute) is not { } filterAttr)
                continue;
            if (!member.IsStatic || member.GetMethod is null || member.Type.ToDisplayString() != SpoFilterType)
                return Error(Diagnostics.ViewProperty, member.Name);
            var filterName = filterAttr.ConstructorArguments.FirstOrDefault().Value as string ?? member.Name;
            if (string.IsNullOrWhiteSpace(filterName))
                return Error(Diagnostics.ViewProperty, member.Name);
            filters.Add(new GlobalFilterModel(filterName, false, member.Name));
        }

        return model with
        {
            Properties = new([.. properties]),
            DefaultProperty = defaultProperty,
            Filters = new([.. filters]),
            UnrestrictedReason = unrestrictedReason,
        };
    }

    private static bool IsViewIdentifier(string? value) =>
        !string.IsNullOrEmpty(value) && (ViewIdentifierLetter(value![0]) || value[0] == '_')
        && value.All(static c => ViewIdentifierLetter(c) || c is >= '0' and <= '9' or '_');

    private static bool ViewIdentifierLetter(char value) => value is >= 'A' and <= 'Z' or >= 'a' and <= 'z';

    private static IEnumerable<ContainerInfo> ViewContainers(INamedTypeSymbol view)
    {
        var containers = new Stack<ContainerInfo>();
        for (var container = view.ContainingType; container is not null; container = container.ContainingType)
        {
            var keyword = container.TypeKind switch
            {
                TypeKind.Interface => "interface",
                TypeKind.Struct => container.IsRecord ? "record struct" : "struct",
                _ => container.IsRecord ? "record" : "class",
            };
            containers.Push(new(keyword, SetterCalls.Identifier(container.Name)));
        }
        return containers;
    }

    private static ViewProperty ViewPropertyOf(string name, ITypeSymbol type, string? modifiers)
    {
        var nullableValue = type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T };
        var isNullable = nullableValue || type.NullableAnnotation == NullableAnnotation.Annotated;
        if (nullableValue && type is INamedTypeSymbol nullable)
            type = nullable.TypeArguments[0];
        var bare = type.WithNullableAnnotation(NullableAnnotation.None).ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        return new(name, bare, isNullable, type.TypeKind == TypeKind.Enum ? bare : null, modifiers);
    }

    private static ExpressionSyntax Unparenthesized(ExpressionSyntax expression)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized)
            expression = parenthesized.Expression;
        return expression;
    }

    private static bool IsQueryableSelect(SymbolInfo info) =>
        info.Symbol is { } symbol ? IsSelect(symbol) : info.CandidateSymbols.Any(IsSelect);

    private static bool IsSelect(ISymbol symbol) =>
        symbol is IMethodSymbol { Name: "Select" } method && method.ContainingType.ToDisplayString() == "System.Linq.Queryable";

    private static bool IsNonNullableKey(TypeInfo key) =>
        key.Type is { } type && IsSupportedKeyType(type)
            && key.Nullability.FlowState != NullableFlowState.MaybeNull;

    private static (DiagnosticDescriptor Descriptor, string Expression)? InvalidViewValue(IOperation operation, IParameterSymbol source,
        BaseObjectCreationExpressionSyntax projection)
    {
        foreach (var item in operation.DescendantsAndSelf())
        {
            switch (item)
            {
                case ILocalReferenceOperation:
                case IInstanceReferenceOperation { ReferenceKind: not InstanceReferenceKind.ImplicitReceiver }:
                    return (Diagnostics.ViewCapture, item.Syntax.ToString());
                case IParameterReferenceOperation parameter when !IsViewParameter(parameter, source):
                    return (Diagnostics.ViewCapture, item.Syntax.ToString());
                case IFieldReferenceOperation { Field.IsConst: false, Instance: null }:
                case IPropertyReferenceOperation { Property.IsStatic: true } prop when !IsRowCompanyMarker(prop):
                case IMethodReferenceOperation:
                    return (Diagnostics.ViewConstant, item.Syntax.ToString());
                case IInvocationOperation invocation when !IsViewQueryCall(invocation) && !UsesRow(invocation):
                case IObjectCreationOperation creation when creation.Syntax.Span != projection.Span && !UsesRow(creation):
                    return (Diagnostics.ViewConstant, item.Syntax.ToString());
            }
        }
        return null;
    }

    private static bool IsRowCompanyMarker(IPropertyReferenceOperation prop) =>
        prop.Property.Name == "RowCompany" && prop.Property.ContainingType?.ToDisplayString() == FilterContextType;

    private static bool IsViewParameter(IParameterReferenceOperation parameter, IParameterSymbol source)
    {
        if (SymbolEqualityComparer.Default.Equals(parameter.Parameter, source))
            return parameter.Parent is IInvocationOperation call && call.Instance == parameter
                && call.TargetMethod.Name == "Query" && call.TargetMethod.ContainingType.ToDisplayString() == ViewSource;

        for (var parent = parameter.Parent; parent is not null; parent = parent.Parent)
            if (parent is IAnonymousFunctionOperation lambda)
                return SymbolEqualityComparer.Default.Equals(parameter.Parameter.ContainingSymbol, lambda.Symbol);
        return false;
    }

    private static bool UsesRow(IOperation operation) =>
        operation.Descendants().OfType<IParameterReferenceOperation>().Any(static p =>
            p.Parameter.ContainingSymbol is IMethodSymbol { MethodKind: MethodKind.AnonymousFunction });

    private static bool IsViewQueryCall(IInvocationOperation invocation) =>
        invocation.TargetMethod.ContainingType.ToDisplayString() is "System.Linq.Queryable" or "System.Linq.Enumerable"
        || (invocation.TargetMethod.Name == "Query" && invocation.TargetMethod.ContainingType.ToDisplayString() == ViewSource)
        // Card P1.F19.2: IncludeDeleted() per source keeps the rows soft delete hides (the main source's filter is part of the definition otherwise).
        || (invocation.TargetMethod.Name == "IncludeDeleted" && invocation.TargetMethod.ContainingType.ToDisplayString() == "Frelis.SPO.Core.Query.SpoQueryableExtensions");

    private static void EmitView(SourceProductionContext context, ViewModel model)
    {
        if (model.Diagnostic is { } diagnostic)
        {
            context.ReportDiagnostic(diagnostic.ToDiagnostic());
            return;
        }
        if (model.Id is not { } id)
            return;

        var sb = new StringBuilder("// <auto-generated/>\n#nullable enable\n");
        if (model.Namespace is not null)
            sb.Append("namespace ").Append(model.Namespace).AppendLine(" {");
        foreach (var container in model.Containers.Items)
            sb.Append("partial ").Append(container.Keyword).Append(' ').Append(container.Name).AppendLine(" {");
        var className = SetterCalls.Identifier(model.TypeName);
        sb.Append("partial class ").Append(className).AppendLine(" {");
        foreach (var property in model.Properties.Items.Skip(1))
        {
            // Every generated reader and valid projection initializes all properties (CS9264 checks only constructors).
            sb.AppendLine("#pragma warning disable CS9264");
            sb.Append("    ").Append(property.Modifiers).Append(' ').Append(property.Type)
                .Append(property.IsNullable ? "? " : " ").Append(SetterCalls.Identifier(property.Name)).Append(' ')
                .AppendLine(property.Accessors);
            sb.AppendLine("#pragma warning restore CS9264");
        }

        sb.AppendLine("    /// <summary>Gets the generated metadata for this view.</summary>");
        sb.Append("    ").AppendLine(HiddenAttribute);
        sb.Append("    public static ").Append(MetadataNamespace).Append(".ViewMetadata SpoMetadata { get; } = ");
        if (model.Existing)
            sb.Append(MetadataNamespace).AppendLine(".ViewMetadata.ForExisting(");
        else
            sb.Append("new ").Append(MetadataNamespace).AppendLine(".ViewMetadata(");
        sb.Append("        new ").Append(MetadataNamespace).Append(".EntityId(new global::System.Guid(\"").Append(id.ToString("D")).AppendLine("\")),");
        sb.Append("        ").Append(Literal(model.DisplayName)).AppendLine(",");
        sb.AppendLine("        [");
        foreach (var property in model.Properties.Items)
            sb.Append("            (").Append(Literal(property.Name)).Append(", typeof(").Append(property.Type).Append("), ")
                .Append(property.IsNullable ? "true" : "false").AppendLine("),");
        sb.AppendLine("        ],");
        if (!model.Existing)
            sb.AppendLine("        static source => Define(source),");
        sb.Append("        static reader => new ").AppendLine(className);
        sb.AppendLine("        {");
        for (var slot = 0; slot < model.Properties.Items.Length; slot++)
        {
            var property = model.Properties.Items[slot];
            sb.Append("            ").Append(SetterCalls.Identifier(property.Name)).Append(" = ");
            if (property.IsNullable)
                sb.Append("reader.IsNull(").Append(slot).Append(") ? null : ");
            sb.Append(property.EnumType is { } enumType ? $"reader.GetEnum<{enumType}>" : "reader.Get" + RowMethods[property.Type]);
            sb.Append('(').Append(slot).AppendLine("),");
        }
        sb.AppendLine("        },");
        sb.Append("        ").Append(Literal(model.Name));
        if (model.Existing)
        {
            sb.Append(", ").Append(Literal(model.Schema)).Append(", ").Append(Literal(model.IdColumn)).Append(", [");
            sb.Append(string.Join(", ", model.Properties.Items.Select(property => Literal(property.ColumnName)))).Append(']');
        }
        else
            sb.Append(", ").Append(Literal(model.Prefix));
        if (model.Existing || model.DefaultProperty is not null || model.Filters.Items.Length > 0 || model.UnrestrictedReason is not null)
        {
            sb.Append(", ").Append(Literal(model.DefaultProperty));
            if (model.Existing || model.Filters.Items.Length > 0 || model.UnrestrictedReason is not null)
            {
                if (model.Filters.Items.Length > 0)
                {
                    sb.Append(", [");
                    foreach (var f in model.Filters.Items)
                        sb.Append("new ").Append(MetadataNamespace).Append(".GlobalFilterMetadata(")
                            .Append(Literal(f.Name)).Append(", false, static () => ").Append(className).Append('.').Append(SetterCalls.Identifier(f.PropertyName)).Append("), ");
                    sb.Append(']');
                }
                else
                {
                    sb.Append(", null");
                }
                if (model.Existing || model.UnrestrictedReason is not null)
                    sb.Append(", ").Append(Literal(model.UnrestrictedReason));
            }
        }
        sb.Append(").WithRowType(typeof(").Append(className).AppendLine("));");
        sb.AppendLine("}");
        foreach (var _ in model.Containers.Items)
            sb.AppendLine("}");
        if (model.Namespace is not null)
            sb.AppendLine("}");

        var hint = string.Concat(model.DisplayName.Select(static c => char.IsLetterOrDigit(c) ? c : '_'));
        context.AddSource(hint + "_" + StableHash(model.DisplayName) + ".SpoView.g.cs", sb.ToString());

        static string Literal(string? value) => value is null ? "null" : SymbolDisplay.FormatLiteral(value, quote: true);
    }
}
