using System.Collections.Immutable;
using System.Composition;
using Frelis.SPO.CodeFixes.Resources;
using Frelis.SPO.Generators;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Formatting;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace Frelis.SPO.CodeFixes;

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(UntrackedSetterCodeFix)), Shared]
internal sealed class UntrackedSetterCodeFix : CodeFixProvider
{
    public UntrackedSetterCodeFix() { }

    public override ImmutableArray<string> FixableDiagnosticIds { get; } = ["SPO0042", "SPO0193"];

    public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var ct = context.CancellationToken;
        var document = context.Document;
        var root = await document.GetSyntaxRootAsync(ct).ConfigureAwait(false);
        var model = await document.GetSemanticModelAsync(ct).ConfigureAwait(false);
        var property = root?.FindToken(context.Span.Start).Parent?.FirstAncestorOrSelf<PropertyDeclarationSyntax>();
        if (root is null || model is null || property?.AccessorList is not { } accessors
            || model.GetDeclaredSymbol(property, ct) is not { } propertySymbol
            || property.Modifiers.Any(static modifier => modifier.Kind() is SyntaxKind.AbstractKeyword or SyntaxKind.ExternKeyword or SyntaxKind.StaticKeyword)
            || property.Type is RefTypeSyntax)
            return;

        var getter = accessors.Accessors.FirstOrDefault(static accessor => accessor.IsKind(SyntaxKind.GetAccessorDeclaration));
        var setter = accessors.Accessors.FirstOrDefault(static accessor => accessor.Kind() is SyntaxKind.SetAccessorDeclaration or SyntaxKind.InitAccessorDeclaration);
        if (getter is null || setter is null || CannotReplace(setter)
            || (setter.IsKind(SyntaxKind.InitAccessorDeclaration) && MustStayInit(propertySymbol)))
            return;

        var read = AccessorValue(getter);
        var write = AccessorValue(setter);
        var replaceGetter = IsAuto(getter);
        ExpressionSyntax field;
        if (IsAuto(setter) && (replaceGetter || read is FieldExpressionSyntax))
        {
            field = FieldExpression();
        }
        else if (IsStoredPropertyPair(model, property, read, write, ct) && !CannotReplace(getter))
        {
            field = FieldExpression();
            replaceGetter = true;
        }
        else if (BackingField(model, write, ct) is { } backing
            && (replaceGetter ? backing is FieldExpressionSyntax : SameField(model, read, backing, ct)))
        {
            field = backing.WithoutTrivia();
        }
        else
        {
            return; // A custom setter or getter can contain behavior the action cannot safely rewrite.
        }

        var value = IdentifierName("value");
        var name = ParseExpression($"nameof({property.Identifier.Text})");
        var store = InvocationExpression(IdentifierName(SetterCalls.MethodName), ArgumentList(SeparatedList<ArgumentSyntax>([
            Argument(name), Argument(field).WithRefKindKeyword(Token(SyntaxKind.RefKeyword)), Argument(value),
        ])));
        AccessorDeclarationSyntax[] replacedAccessors = replaceGetter ? [getter, setter] : [setter];
        var replacements = accessors.ReplaceNodes(replacedAccessors, (original, current) =>
            WithAccessorExpression(current, original.IsKind(SyntaxKind.GetAccessorDeclaration) ? FieldExpression() : store));

        // The generator no longer supplies the implementation of a partial value property (D-199).
        var modifiers = propertySymbol is { IsPartialDefinition: true, PartialImplementationPart: null }
            ? TokenList(property.Modifiers.Where(static modifier => !modifier.IsKind(SyntaxKind.PartialKeyword)))
            : property.Modifiers;
        var updated = property.WithModifiers(modifiers).WithAccessorList(replacements).WithAdditionalAnnotations(Formatter.Annotation);
        context.RegisterCodeFix(CodeAction.Create(CodeFixMessages.Get("TrackSetter"), _ =>
            Task.FromResult(document.WithSyntaxRoot(root.ReplaceNode(property, updated))), nameof(UntrackedSetterCodeFix)), context.Diagnostics);
    }

    // A set accessor cannot implement or override an init accessor (CS8804), so the rewrite would trade the diagnostic for a build error.
    private static bool MustStayInit(IPropertySymbol property) =>
        property.ExplicitInterfaceImplementations.Any(static member => member.SetMethod?.IsInitOnly == true)
        || property.OverriddenProperty?.SetMethod?.IsInitOnly == true
        || property.ContainingType.AllInterfaces.Any(contract => contract.GetMembers().OfType<IPropertySymbol>().Any(member =>
            member.SetMethod?.IsInitOnly == true
            && SymbolEqualityComparer.Default.Equals(property.ContainingType.FindImplementationForInterfaceMember(member), property)));

    private static bool IsAuto(AccessorDeclarationSyntax accessor) => accessor.Body is null && accessor.ExpressionBody is null;

    private static ExpressionSyntax? AccessorValue(AccessorDeclarationSyntax accessor) => accessor.ExpressionBody?.Expression
        ?? (accessor.Body?.Statements is { Count: 1 } statements ? statements[0] switch
        {
            ExpressionStatementSyntax statement => statement.Expression,
            ReturnStatementSyntax statement => statement.Expression,
            _ => null,
        } : null);

    private static bool CannotReplace(AccessorDeclarationSyntax accessor) => accessor.ContainsDirectives
        || (accessor.Body ?? (SyntaxNode?)accessor.ExpressionBody)?.DescendantTrivia().Any(static trivia =>
            trivia.Kind() is SyntaxKind.SingleLineCommentTrivia or SyntaxKind.MultiLineCommentTrivia) == true;

    private static bool IsValue(ExpressionSyntax expression) => expression is IdentifierNameSyntax name && name.Identifier.ValueText == "value";

    private static ExpressionSyntax? BackingField(SemanticModel model, ExpressionSyntax? expression, CancellationToken ct)
    {
        var field = expression switch
        {
            AssignmentExpressionSyntax assignment when assignment.IsKind(SyntaxKind.SimpleAssignmentExpression) && IsValue(assignment.Right) => assignment.Left,
            InvocationExpressionSyntax invocation when IsStorageCall(model, invocation, SetterCalls.MethodName, ct)
                && invocation.ArgumentList.Arguments.Any(static argument => IsValue(argument.Expression))
                && invocation.ArgumentList.Arguments.All(argument => argument.RefKindKeyword.IsKind(SyntaxKind.RefKeyword)
                    || IsValue(argument.Expression) || model.GetConstantValue(argument.Expression, ct).HasValue) =>
                invocation.ArgumentList.Arguments.FirstOrDefault(static argument => argument.RefKindKeyword.IsKind(SyntaxKind.RefKeyword))?.Expression,
            _ => null,
        };
        return field is FieldExpressionSyntax || (field is IdentifierNameSyntax or MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax }
            && model.GetSymbolInfo(field, ct).Symbol is IFieldSymbol { IsStatic: false, IsReadOnly: false, IsVolatile: false }) ? field : null;
    }

    private static bool SameField(SemanticModel model, ExpressionSyntax? getter, ExpressionSyntax setter, CancellationToken ct) =>
        setter is FieldExpressionSyntax ? getter is FieldExpressionSyntax
            : getter is not null && SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(getter, ct).Symbol, model.GetSymbolInfo(setter, ct).Symbol);

    private static bool IsStoredPropertyPair(SemanticModel model, PropertyDeclarationSyntax property, ExpressionSyntax? read,
        ExpressionSyntax? write, CancellationToken ct) => read is InvocationExpressionSyntax getter && write is InvocationExpressionSyntax setter
        && getter.ArgumentList.Arguments.Count <= 1 && setter.ArgumentList.Arguments.Count == 2
        && setter.ArgumentList.Arguments.Any(static argument => IsValue(argument.Expression))
        && setter.ArgumentList.Arguments.All(static argument => argument.RefKindKeyword.IsKind(SyntaxKind.None))
        && IsStorageCall(model, getter, "GetPropertyValue", ct) && IsStorageCall(model, setter, SetterCalls.MethodName, ct)
        && SetterCalls.TargetOf(model, getter, property.Identifier.ValueText, "GetPropertyValue", out _, ct) == SetterCalls.Target.ThisProperty
        && SetterCalls.TargetOf(model, setter, property.Identifier.ValueText, ct) == SetterCalls.Target.ThisProperty;

    private static bool IsStorageCall(SemanticModel model, InvocationExpressionSyntax invocation, string name, CancellationToken ct) =>
        (invocation.Expression is SimpleNameSyntax or MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax or BaseExpressionSyntax })
        && model.GetSymbolInfo(invocation, ct).Symbol is IMethodSymbol method && method.Name == name
        && method.ContainingType.ToDisplayString() == "Frelis.SPO.Abstractions.Entities.SPOLiteObject";

    private static AccessorDeclarationSyntax WithAccessorExpression(AccessorDeclarationSyntax accessor, ExpressionSyntax expression)
    {
        // Frelis SPO needs a setter to materialize the property after construction.
        var updated = accessor.IsKind(SyntaxKind.InitAccessorDeclaration)
            ? AccessorDeclaration(SyntaxKind.SetAccessorDeclaration).WithAttributeLists(accessor.AttributeLists).WithModifiers(accessor.Modifiers)
                .WithKeyword(Token(SyntaxKind.SetKeyword).WithTriviaFrom(accessor.Keyword))
            : accessor;
        return updated.WithBody(null).WithExpressionBody(ArrowExpressionClause(expression))
            .WithSemicolonToken(accessor.SemicolonToken.IsKind(SyntaxKind.SemicolonToken) ? accessor.SemicolonToken : Token(SyntaxKind.SemicolonToken))
            .WithTrailingTrivia(accessor.GetTrailingTrivia());
    }
}
