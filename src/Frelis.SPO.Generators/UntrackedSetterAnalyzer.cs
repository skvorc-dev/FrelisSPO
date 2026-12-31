using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Frelis.SPO.Generators;

/// <summary>Reports a persistent property whose changes would not be tracked (SPO0042, D-76): a hand-written setter that does not call
/// <c>SetPropertyValue</c> for that property, or a non-<c>partial</c> auto-property, whose compiler-written setter tracks nothing. Complex values require the backing-field form (SPO0193).</summary>
/// <remarks>
/// Checks only <c>[SpoField]</c> properties of a <c>[SpoEntity]</c> class. The generator handles defining partial declarations;
/// get-only properties are skipped. An untracked property would lose its changes silently, so it is an error (fail closed). A <c>propertyName</c> argument that is not a compile-time constant is accepted, because
/// its value cannot be known. It does not check that the call is reached on every path.
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class UntrackedSetterAnalyzer : DiagnosticAnalyzer
{
    private const string EntityAttribute = "Frelis.SPO.Abstractions.Metadata.SpoEntityAttribute";
    private const string NonPersistentAttribute = "Frelis.SPO.Abstractions.Metadata.SpoNonPersistentAttribute";
    private const string FieldAttribute = "Frelis.SPO.Abstractions.Metadata.SpoFieldAttribute";

    /// <inheritdoc/>
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        [Diagnostics.SetterDoesNotTrackChange, Diagnostics.GeneratedValueProperty];

    /// <inheritdoc/>
    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSyntaxNodeAction(Analyze, SyntaxKind.SetAccessorDeclaration, SyntaxKind.InitAccessorDeclaration);
    }

    private static void Analyze(SyntaxNodeAnalysisContext context)
    {
        var accessor = (AccessorDeclarationSyntax)context.Node;
        if (accessor.Parent?.Parent is not PropertyDeclarationSyntax declaration
            || context.SemanticModel.GetDeclaredSymbol(declaration, context.CancellationToken) is not { } property
            || !HasAttribute(property.GetAttributes(), FieldAttribute)
            || !IsEntity(property.ContainingType))
        {
            return;
        }

        var complex = SpoMetadataGenerator.ValueTypeSymbolOf(property.Type) is not null;
        if (accessor.Body is null && accessor.ExpressionBody is null)
        {
            // The generator diagnoses defining partial value properties.
            if (!declaration.Modifiers.Any(SyntaxKind.PartialKeyword))
                Report();
            return;
        }

        foreach (var invocation in accessor.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (CallsWithName(context, invocation, property.Name)
                && (!complex || invocation.ArgumentList.Arguments.Any(static arg => arg.RefKindKeyword.IsKind(SyntaxKind.RefKeyword))))
                return;
        }

        Report();

        void Report() => context.ReportDiagnostic(complex
            ? Diagnostic.Create(Diagnostics.GeneratedValueProperty, accessor.Keyword.GetLocation(),
                property.ContainingType.Name, property.Name, SetterCalls.Identifier(property.Name))
            : Diagnostic.Create(Diagnostics.SetterDoesNotTrackChange, accessor.Keyword.GetLocation(), property.ContainingType.Name, property.Name));
    }

    // A name that is not a compile-time constant is accepted, because its value cannot be known.
    private static bool CallsWithName(SyntaxNodeAnalysisContext context, InvocationExpressionSyntax invocation, string propertyName) =>
        SetterCalls.TargetOf(context.SemanticModel, invocation, propertyName, context.CancellationToken)
            is SetterCalls.Target.ThisProperty or SetterCalls.Target.Unknown;

    private static bool IsEntity(INamedTypeSymbol? type)
    {
        for (; type is not null; type = type.BaseType)
        {
            if (HasAttribute(type.GetAttributes(), EntityAttribute) || HasAttribute(type.GetAttributes(), NonPersistentAttribute))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasAttribute(ImmutableArray<AttributeData> attributes, string fullName) =>
        attributes.Any(a => a.AttributeClass?.ToDisplayString() == fullName);
}
