using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Frelis.SPO.Generators;

/// <summary>Reports an update script whose <c>Id</c> is not a constant (D-187, SPO0124).</summary>
/// <remarks>
/// The id is stored in the run record and decides whether a script ran. An id made at run time (<c>Guid.NewGuid()</c>, a clock, a counter)
/// is different at every start, so the script would run on every start. Only a literal, a <c>const</c> or a concatenation of constants is accepted,
/// as an expression body, a getter that returns one, or an initializer. A property from another assembly has no syntax here and is not checked.
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class UpdateScriptIdAnalyzer : DiagnosticAnalyzer
{
    private const string UpdatesNamespace = "Frelis.SPO.Abstractions.Updates";
    private const string ScriptInterface = "ISpoUpdateScript";

    /// <inheritdoc/>
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        [Diagnostics.UpdateScriptIdMustBeConstant];

    /// <inheritdoc/>
    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSyntaxNodeAction(Analyze, SyntaxKind.PropertyDeclaration);
    }

    private static void Analyze(SyntaxNodeAnalysisContext context)
    {
        var syntax = (PropertyDeclarationSyntax)context.Node;
        if (context.SemanticModel.GetDeclaredSymbol(syntax, context.CancellationToken) is not { IsAbstract: false } property
            || property.ContainingType is not { TypeKind: TypeKind.Class } type || !type.AllInterfaces.Any(IsScriptInterface))
        {
            return;
        }

        var isId = property.ExplicitInterfaceImplementations.Any(p => p.Name == "Id" && IsScriptInterface(p.ContainingType))
            || (property.Name == "Id" && property.ExplicitInterfaceImplementations.IsEmpty);
        if (isId && !ReturnsConstant(syntax, context.SemanticModel, context.CancellationToken))
        {
            context.ReportDiagnostic(Diagnostic.Create(Diagnostics.UpdateScriptIdMustBeConstant, syntax.Identifier.GetLocation(), type.Name));
        }
    }

    private static bool ReturnsConstant(PropertyDeclarationSyntax syntax, SemanticModel model, CancellationToken token)
    {
        if (syntax.ExpressionBody is { } body)
        {
            return IsConstant(body.Expression, model, token);
        }

        if (syntax.AccessorList is { } accessors)
        {
            var getter = accessors.Accessors.FirstOrDefault(static a => a.IsKind(SyntaxKind.GetAccessorDeclaration));
            if (getter is null)
            {
                return true;
            }

            if (getter.ExpressionBody is { } getterBody)
            {
                return IsConstant(getterBody.Expression, model, token);
            }

            if (getter.Body is { } block)
            {
                // A getter with anything but a single return is not a constant: a local, a branch or a call can make the value vary.
                return block.Statements.Count == 1 && block.Statements[0] is ReturnStatementSyntax { Expression: { } returned } && IsConstant(returned, model, token);
            }

            // An auto-property: the id is its initializer.
            return syntax.Initializer is { } initializer && IsConstant(initializer.Value, model, token);
        }

        return true;
    }

    private static bool IsConstant(ExpressionSyntax expression, SemanticModel model, CancellationToken token) =>
        model.GetConstantValue(expression, token).HasValue;

    private static bool IsScriptInterface(INamedTypeSymbol symbol) =>
        symbol.Name == ScriptInterface && symbol.ContainingNamespace.ToDisplayString() == UpdatesNamespace;
}
