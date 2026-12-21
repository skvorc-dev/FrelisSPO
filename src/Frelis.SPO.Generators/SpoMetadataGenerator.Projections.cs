using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Frelis.SPO.Generators;

public sealed partial class SpoMetadataGenerator
{
    private const string ProjectionRegistry = "Frelis.SPO.Abstractions.Metadata.SpoGeneratedProjections";
    private const string ExpressionOfT = "System.Linq.Expressions.Expression`1";

    private static void InitializeProjections(IncrementalGeneratorInitializationContext context)
    {
        var projections = context.SyntaxProvider.CreateSyntaxProvider(
            static (node, _) => node is LambdaExpressionSyntax
            {
                ExpressionBody: BaseObjectCreationExpressionSyntax or AnonymousObjectCreationExpressionSyntax,
            },
            static (syntax, ct) => ProjectionFactory(syntax, ct))
            .Where(static factory => factory is not null)
            .Collect();
        context.RegisterSourceOutput(projections, static (spc, factories) => EmitProjections(spc, factories));
    }

    private sealed record ProjectionFactories(string Boxed, string? Typed);

    private static ProjectionFactories? ProjectionFactory(GeneratorSyntaxContext syntax, CancellationToken ct)
    {
        var model = syntax.SemanticModel;
        var lambda = (LambdaExpressionSyntax)syntax.Node;
        var compilation = model.Compilation;
        if (compilation.GetTypeByMetadataName(ProjectionRegistry) is not { } registry
            || model.GetTypeInfo(lambda, ct).ConvertedType is not INamedTypeSymbol target
            || !SymbolEqualityComparer.Default.Equals(target.OriginalDefinition, compilation.GetTypeByMetadataName(ExpressionOfT)))
            return null;

        var operation = model.GetOperation(lambda.ExpressionBody!, ct);
        var boxed = ProjectionExpression(operation, compilation, typed: false);
        var supportsDirectReader = registry.GetMembers("Register").OfType<IMethodSymbol>().Any(static method => method.Parameters.Length == 3);
        return boxed is null ? null : new(boxed, supportsDirectReader ? ProjectionExpression(operation, compilation, typed: true) : null);
    }

    private static string? ProjectionExpression(IOperation? operation, Compilation compilation, bool typed)
    {
        if (operation is IAnonymousObjectCreationOperation anonymous)
        {
            if (ProjectionAssignments(anonymous.Initializers, compilation, 0, typed) is not { } assignments)
                return null;
            return "new { " + string.Join(", ", assignments) + " }";
        }
        if (operation is not IObjectCreationOperation { Type: INamedTypeSymbol type, Constructor: { } constructor } creation
            || !SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, compilation.Assembly)
            || !CanNameProjectionType(type, compilation)
            || !compilation.IsSymbolAccessibleWithin(constructor, compilation.Assembly)
            || creation.Arguments.Any(static argument => argument.IsImplicit || argument.ArgumentKind != ArgumentKind.Explicit)
            || constructor.Parameters.Any(parameter => parameter.RefKind != RefKind.None || !CanNameProjectionType(parameter.Type, compilation)))
            return null;

        var arguments = constructor.Parameters.Select(parameter => ProjectionArgument(parameter.Type, parameter.Ordinal, typed)).ToArray();
        if (arguments.Any(static argument => argument is null))
            return null;
        var result = "new " + type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + "(" + string.Join(", ", arguments) + ")";
        if (creation.Initializer is null)
            return result;
        return ProjectionAssignments(creation.Initializer.Initializers, compilation, constructor.Parameters.Length, typed) is { } initializers
            ? result + " { " + string.Join(", ", initializers) + " }"
            : null;
    }

    private static List<string>? ProjectionAssignments(ImmutableArray<IOperation> initializers, Compilation compilation, int slot, bool typed)
    {
        var assignments = new List<string>(initializers.Length);
        foreach (var initializer in initializers)
        {
            if (initializer is not ISimpleAssignmentOperation assignment)
                return null;
            var member = assignment.Target switch
            {
                IPropertyReferenceOperation property => (ISymbol)property.Property,
                IFieldReferenceOperation field => field.Field,
                _ => null,
            };
            if (member is null || assignment.Target.Type is not { } type || !CanNameProjectionType(type, compilation))
                return null;
            if (member.ContainingType is { IsAnonymousType: false }
                && (!compilation.IsSymbolAccessibleWithin(member, compilation.Assembly)
                    || member is IPropertySymbol propertyMember && (propertyMember.SetMethod is null
                        || !compilation.IsSymbolAccessibleWithin(propertyMember.SetMethod, compilation.Assembly))))
                return null;
            if (ProjectionArgument(type, slot++, typed) is not { } argument)
                return null;
            assignments.Add("@" + member.Name + " = " + argument);
        }
        return assignments;
    }

    private static bool CanNameProjectionType(ITypeSymbol type, Compilation compilation) => type switch
    {
        IArrayTypeSymbol array => CanNameProjectionType(array.ElementType, compilation),
        INamedTypeSymbol named => !named.IsAnonymousType && !named.IsFileLocal && !named.IsRefLikeType
            && named.TypeKind != TypeKind.Error && compilation.IsSymbolAccessibleWithin(named, compilation.Assembly)
            && (named.ContainingType is null || CanNameProjectionType(named.ContainingType, compilation))
            && named.TypeArguments.All(argument => CanNameProjectionType(argument, compilation)),
        _ => false,
    };

    private static string? ProjectionArgument(ITypeSymbol type, int slot, bool typed)
    {
        var index = slot.ToString(CultureInfo.InvariantCulture);
        if (!typed)
            return "(" + type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + ")values[" + index + "]!";
        var getter = type.SpecialType switch
        {
            SpecialType.System_Int16 => "GetInt16",
            SpecialType.System_Int32 => "GetInt32",
            SpecialType.System_Int64 => "GetInt64",
            SpecialType.System_Double => "GetDouble",
            SpecialType.System_Single => "GetSingle",
            SpecialType.System_Decimal => "GetDecimal",
            SpecialType.System_Boolean => "GetBoolean",
            SpecialType.System_Byte => "GetByte",
            SpecialType.System_DateTime => "GetDateTime",
            SpecialType.System_String => "GetString",
            _ => type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) switch
            {
                "global::System.Guid" => "GetGuid",
                "global::System.DateTimeOffset" => "GetDateTimeOffset",
                "global::System.DateOnly" => "GetDateOnly",
                "global::System.TimeOnly" => "GetTimeOnly",
                "byte[]" => "GetBytes",
                _ => null,
            },
        };
        return getter is null ? null : "row." + getter + "(slots[" + index + "])";
    }

    private static void EmitProjections(SourceProductionContext context, ImmutableArray<ProjectionFactories?> factories)
    {
        var expressions = factories.OfType<ProjectionFactories>().Distinct().OrderBy(static factory => factory.Boxed, StringComparer.Ordinal).ToArray();
        if (expressions.Length == 0)
            return;

        var source = new StringBuilder("""
            // <auto-generated/>
            #nullable enable
            #pragma warning disable CA2255 // Register factories emitted by the generator when this assembly loads.
            #pragma warning disable CS0618 // The selector was written by the caller, who may have suppressed an obsolete member there; the copy repeats that use.
            namespace Frelis.SPO.Generated;

            internal static class SpoProjectionRegistration
            {
                [global::System.Runtime.CompilerServices.ModuleInitializer]
                [global::System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "The generated shape names every constructor and accessor with compiler-emitted member handles, and the paired factory directly calls the constructor and assignments.")]
                internal static void Register()
                {

            """);
        foreach (var expression in expressions)
        {
            source.Append("        global::").Append(ProjectionRegistry).Append(".Register(")
                .Append("values => ").Append(expression.Boxed).Append(", static values => ").Append(expression.Boxed);
            if (expression.Typed is { } typed)
                source.Append(", static (row, slots) => ").Append(typed);
            source.AppendLine(");");
        }
        source.AppendLine("    }");
        source.AppendLine("}");
        context.AddSource("SpoProjections.g.cs", source.ToString());
    }
}
