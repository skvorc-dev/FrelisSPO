using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Frelis.SPO.Generators;

/// <summary>
/// Warns when <c>CommitChanges</c> or <c>CommitChangesAsync</c> of an ObjectSpace runs on every pass of a loop (SPO0090, D-105 (5), card P1.F18.8).
/// </summary>
/// <remarks>
/// One commit per object is one transaction, one round trip and one set of hooks per object. The call is reported in the body of a
/// <c>for</c>, <c>foreach</c> (also <c>await foreach</c>), <c>while</c> or <c>do</c> loop. It is <b>not</b> reported when
/// the ObjectSpace it is called on is made inside the loop (one ObjectSpace per pass is a different pattern), when the call is followed by a
/// <c>break</c>, <c>return</c> or <c>throw</c> in the same block or is itself returned (a retry loop commits once and leaves), or when it is not
/// on a variable (a call result, which cannot be followed), or when it sits under an <c>if</c> or <c>switch</c> inside the loop (taken as batching:
/// commit every N objects). The search stops at a lambda or local function: a commit in a local function that a loop
/// calls, or in a lambda a loop passes on, is not seen (a documented limit); a commit after the loop is never reported.
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class CommitInLoopAnalyzer : DiagnosticAnalyzer
{
    /// <inheritdoc/>
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = [Diagnostics.CommitInLoop];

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
        if (method.Name is not ("CommitChanges" or "CommitChangesAsync") || !IsObjectSpace(method.ContainingType) || call.Instance is not { } receiver)
            return;
        var variable = Unwrap(receiver);
        if (variable is not (ILocalReferenceOperation or IParameterReferenceOperation or IFieldReferenceOperation or IPropertyReferenceOperation or IInstanceReferenceOperation))
            return;
        if (LeavesAfterwards(call))
            return;
        var conditional = false;
        for (var parent = call.Parent; parent is not null; parent = parent.Parent)
        {
            if (parent is IAnonymousFunctionOperation or ILocalFunctionOperation)
                return;
            // A commit under an if or a switch of the loop is taken as batching (every N objects, when a buffer is full): nothing to say.
            conditional |= parent is IConditionalOperation or ISwitchOperation or ISwitchExpressionOperation;
            if (parent is not ILoopOperation loop || !Contains(loop.Body, call) || DeclaredInside(variable, loop))
                continue;
            if (conditional)
                return;
            context.ReportDiagnostic(Diagnostic.Create(Diagnostics.CommitInLoop, call.Syntax.GetLocation(), method.Name));
            return;
        }
    }

    private static bool IsObjectSpace(INamedTypeSymbol? type) =>
        type is { Name: "ISpoObjectSpace", ContainingNamespace: { Name: "ObjectSpace", ContainingNamespace: { Name: "Abstractions", ContainingNamespace: { Name: "SPO", ContainingNamespace: { Name: "Frelis" } } } } };

    private static IOperation Unwrap(IOperation operation)
    {
        while (true)
        {
            switch (operation)
            {
                case IConversionOperation conversion:
                    operation = conversion.Operand;
                    break;
                case IParenthesizedOperation parenthesized:
                    operation = parenthesized.Operand;
                    break;
                default:
                    return operation;
            }
        }
    }

    private static bool Contains(IOperation? outer, IOperation inner)
    {
        for (var node = inner; node is not null; node = node.Parent)
            if (ReferenceEquals(node, outer))
                return true;
        return false;
    }

    // An ObjectSpace that is a local made inside the loop (or the loop's own variable) is one per pass.
    private static bool DeclaredInside(IOperation variable, ILoopOperation loop)
    {
        if (variable is not ILocalReferenceOperation { Local: var local })
            return false;
        var span = loop.Syntax.Span;
        return local.DeclaringSyntaxReferences.Any(r => r.SyntaxTree == loop.Syntax.SyntaxTree && span.Contains(r.Span));
    }

    // The statement of the call is the last that runs on this pass: a break, return or throw follows it in its block, or it is returned itself.
    private static bool LeavesAfterwards(IInvocationOperation call)
    {
        IOperation? statement = call;
        while (statement is not null && statement.Parent is { } up && up is not (IBlockOperation or IAnonymousFunctionOperation or ILocalFunctionOperation or ILoopOperation))
        {
            if (up is IReturnOperation or IThrowOperation)
                return true;
            statement = up;
        }
        if (statement?.Parent is not IBlockOperation block)
            return false;
        var seen = false;
        foreach (var next in block.Operations)
        {
            if (seen && next is IBranchOperation { BranchKind: BranchKind.Break or BranchKind.GoTo } or IReturnOperation or IThrowOperation)
                return true;
            seen |= ReferenceEquals(next, statement);
        }
        return false;
    }
}
