using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;
using Microsoft.CodeAnalysis.Text;

namespace Frelis.SPO.Generators;

/// <summary>Reports <c>new</c> on an entity class (SPO0047, D-80): an object made that way belongs to no ObjectSpace and is never
/// tracked or saved; <c>CreateObject&lt;T&gt;()</c> is the way to make one.</summary>
/// <remarks>
/// An entity class is any class that derives from <c>SPOLiteObject</c>, directly or through a shared base class. Covered: <c>new T()</c>,
/// target-typed <c>new()</c>, both with or without an initializer, and <c>new T()</c> on a type parameter constrained to an entity
/// class. Generated code is not analyzed (a file ending in <c>.g.cs</c>, or a member marked <c>[GeneratedCode]</c>): the generated
/// factory is how the ObjectSpace itself creates objects. It does not see reflection or <c>Activator.CreateInstance</c>. There is no
/// exemption for test projects.
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class NewEntityAnalyzer : DiagnosticAnalyzer
{
    private const string EntityNamespace = "Frelis.SPO.Abstractions.Entities";
    private const string EntityBase = "SPOLiteObject";

    /// <inheritdoc/>
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        [Diagnostics.EntityCreatedWithNew];

    /// <inheritdoc/>
    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterOperationAction(Analyze, OperationKind.ObjectCreation, OperationKind.TypeParameterObjectCreation);
    }

    private static void Analyze(OperationAnalysisContext context)
    {
        var type = context.Operation.Type;
        if (type is null || !IsEntity(type))
        {
            return;
        }

        context.ReportDiagnostic(Diagnostic.Create(
            Diagnostics.EntityCreatedWithNew, LocationOf(context.Operation.Syntax), type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)));
    }

    // `new T` without the arguments and the initializer, so a long initializer is not underlined as a whole.
    private static Location LocationOf(SyntaxNode syntax) => syntax switch
    {
        ObjectCreationExpressionSyntax creation =>
            Location.Create(syntax.SyntaxTree, TextSpan.FromBounds(creation.NewKeyword.SpanStart, creation.Type.Span.End)),
        ImplicitObjectCreationExpressionSyntax creation => creation.NewKeyword.GetLocation(),
        _ => syntax.GetLocation(),
    };

    private static bool IsEntity(ITypeSymbol type)
    {
        if (type is ITypeParameterSymbol parameter)
        {
            foreach (var constraint in parameter.ConstraintTypes)
            {
                if (IsEntity(constraint))
                {
                    return true;
                }
            }

            return false;
        }

        for (var current = type as INamedTypeSymbol; current is not null; current = current.BaseType)
        {
            if (current is { Name: EntityBase, Arity: 0 } && current.ContainingNamespace?.ToDisplayString() == EntityNamespace)
            {
                return true;
            }
        }

        return false;
    }
}
