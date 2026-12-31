using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Frelis.SPO.Generators;

/// <summary>
/// Warns when the <c>string</c> overload of a raw SQL call is given text that mixes values into it (SPO0077, D-118 (3), card P1.F21.3b).
/// </summary>
/// <remarks>
/// Raw SQL is a trust boundary: the text is the application's and every value is a parameter. The <c>string</c> overloads exist for text built
/// at run time from constants, with <c>@name</c> parameters. A concatenation with a non-constant part, an interpolated string converted to
/// <c>string</c>, <c>string.Format</c>, <c>string.Concat</c> or a local that is only ever assigned from these puts values into the text.
/// A constant, a <c>const</c> field, and text made of constants and <c>SpoSql</c> helpers are fine, and so is a <c>string</c> the analyzer
/// cannot see the origin of (a parameter, a field, a method result): warning on every such use would get the rule switched off. The rule
/// covers the methods in <see cref="Methods"/>.
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class RawSqlStringAnalyzer : DiagnosticAnalyzer
{
    private static readonly ImmutableHashSet<string> Methods = ImmutableHashSet.Create("SqlQuery", "ExecuteSql", "ExecuteSqlAsync");

    private const int MaxDepth = 8;

    /// <inheritdoc/>
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = [Diagnostics.RawSqlTextFromValues];

    /// <inheritdoc/>
    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterOperationAction(Analyze, OperationKind.Invocation);
    }

    private static void Analyze(OperationAnalysisContext context)
    {
        var call = (IInvocationOperation)context.Operation;
        var method = call.TargetMethod;
        if (!Methods.Contains(method.Name) || method.ContainingType is not { Name: "ISpoObjectSpace" } owner || !IsSpoNamespace(owner.ContainingNamespace))
            return;
        var sql = call.Arguments.FirstOrDefault(static a => a.Parameter is { Name: "sql", Type.SpecialType: SpecialType.System_String });
        if (sql is null || !MixesValues(sql.Value, 0))
            return;
        context.ReportDiagnostic(Diagnostic.Create(Diagnostics.RawSqlTextFromValues, sql.Value.Syntax.GetLocation(), method.Name));
    }

    private static bool IsSpoNamespace(INamespaceSymbol? ns) =>
        ns is { Name: "ObjectSpace", ContainingNamespace: { Name: "Abstractions", ContainingNamespace: { Name: "SPO", ContainingNamespace: { Name: "Frelis" } } } };

    // True when the text certainly has a value (or something that is not constant text) mixed into it; false when it is constant,
    // made only of constants and SpoSql helpers, or of an origin that cannot be seen.
    private static bool MixesValues(IOperation? operation, int depth)
    {
        if (operation is null || depth > MaxDepth || operation.ConstantValue.HasValue)
            return false;
        switch (operation)
        {
            case IConversionOperation conversion:
                return MixesValues(conversion.Operand, depth + 1);
            case IParenthesizedOperation parenthesized:
                return MixesValues(parenthesized.Operand, depth + 1);
            case IInterpolatedStringOperation:
                return true;
            case IBinaryOperation { OperatorKind: BinaryOperatorKind.Add } add:
                return !IsText(add.LeftOperand, depth + 1) || !IsText(add.RightOperand, depth + 1);
            case IInvocationOperation { TargetMethod: { ContainingType.SpecialType: SpecialType.System_String, Name: "Format" or "Concat" } } invocation:
                return invocation.Arguments.Any(a => !IsText(a.Value, depth + 1));
            case ILocalReferenceOperation local:
                return LocalMixesValues(local, depth);
            default:
                return false;
        }
    }

    // A part of a concatenation that is fine: constant text, a SpoSql helper or identifier, or text made of such parts. Any other value (a
    // variable of unknown origin, a call, a parameter) is a value being put into the text.
    private static bool IsText(IOperation operand, int depth)
    {
        while (operand is IConversionOperation { Operand: var inner })
            operand = inner;
        if (depth > MaxDepth)
            return false;
        return operand.ConstantValue.HasValue
            || IsSpoSql(operand)
            || operand is IFieldReferenceOperation { Field: { IsStatic: true, IsReadOnly: true } } // a static readonly field holds text fixed at start-up
            || operand is IParenthesizedOperation { Operand: var wrapped } && IsText(wrapped, depth + 1)
            || operand is IBinaryOperation { OperatorKind: BinaryOperatorKind.Add } add && IsText(add.LeftOperand, depth + 1) && IsText(add.RightOperand, depth + 1)
            || operand is ILocalReferenceOperation local && Assignments(local).All(v => IsText(v.Value, depth + 1));
    }

    private static bool IsSpoSql(IOperation operand) =>
        operand.Type is { Name: "SpoSqlIdentifier", ContainingType: null } identifier && IsSpoQueryNamespace(identifier.ContainingNamespace)
        || operand is IInvocationOperation { TargetMethod.ContainingType: { Name: "SpoSql", ContainingType: null } helper }
            && IsSpoQueryNamespace(helper.ContainingNamespace);

    private static bool IsSpoQueryNamespace(INamespaceSymbol? ns) =>
        ns is { Name: "Query", ContainingNamespace: { Name: "Abstractions", ContainingNamespace: { Name: "SPO",
            ContainingNamespace: { Name: "Frelis", ContainingNamespace.IsGlobalNamespace: true } } } };

    // Every value a local gets: its initializer and each assignment (a compound += contributes its right side). A local with no value in view
    // (a foreach variable, an out argument) yields a value that is not text.
    private static List<(IOperation Value, bool Appended)> Assignments(ILocalReferenceOperation reference)
    {
        var local = reference.Local;
        var values = new List<(IOperation Value, bool Appended)>();
        var root = reference.Parent;
        while (root?.Parent is not null)
            root = root.Parent;
        var seen = false;
        foreach (var operation in root?.DescendantsAndSelf() ?? [])
        {
            switch (operation)
            {
                case IVariableDeclaratorOperation { Initializer: { } initializer } declarator when SymbolEqualityComparer.Default.Equals(declarator.Symbol, local):
                    values.Add((initializer.Value, false));
                    seen = true;
                    break;
                case ISimpleAssignmentOperation { Target: ILocalReferenceOperation target } assignment when SymbolEqualityComparer.Default.Equals(target.Local, local):
                    values.Add((assignment.Value, false));
                    seen = true;
                    break;
                case ICompoundAssignmentOperation { Target: ILocalReferenceOperation target, OperatorKind: BinaryOperatorKind.Add } compound when SymbolEqualityComparer.Default.Equals(target.Local, local):
                    values.Add((compound.Value, true));
                    seen = true;
                    break;
                case IArgumentOperation { Value: ILocalReferenceOperation target, Parameter.RefKind: RefKind.Out or RefKind.Ref } when SymbolEqualityComparer.Default.Equals(target.Local, local):
                    values.Add((operation, false)); // not text: an out argument is a value from elsewhere
                    seen = true;
                    break;
            }
        }
        if (!seen)
            values.Add((reference, false)); // no value in view: not text (the reference itself is neither constant nor a helper)
        return values;
    }

    // A local is judged by every value it gets: one that mixes values warns. A local of unseen origin does not (a parameter, a field).
    private static bool LocalMixesValues(ILocalReferenceOperation reference, int depth) =>
        Assignments(reference).Any(v => !ReferenceEquals(v.Value, reference) && v.Value is not IArgumentOperation
            && (v.Appended ? !IsText(v.Value, depth + 1) : MixesValues(v.Value, depth + 1)));
}
