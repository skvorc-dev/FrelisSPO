using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Frelis.SPO.Generators;

/// <summary>
/// Warns when the definition of <c>CreateServerCollection</c> pages or materializes the query (SPO0091, D-105 (5), card P1.F18.8).
/// </summary>
/// <remarks>
/// A server-mode collection pages by itself, one statement per page and one for the count; a definition that already calls
/// <c>Skip</c>, <c>Take</c>, <c>ToPage</c>, <c>ToList</c> or the like would load everything first or be refused at run time. Only a
/// <b>lambda</b> definition is read, and only the calls on the chain that starts at its query parameter (or a local made from it); a method group, a
/// definition built elsewhere and a call inside a nested lambda are not seen.
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class PagedServerCollectionAnalyzer : DiagnosticAnalyzer
{
    private static readonly ImmutableHashSet<string> Paging = ImmutableHashSet.Create(StringComparer.Ordinal,
        "Skip", "SkipWhile", "SkipLast", "Take", "TakeWhile", "TakeLast", "Chunk",
        "ToPage", "ToPageAsync", "ToPageAfter", "ToPageAfterAsync",
        "ToList", "ToListAsync", "ToArray", "ToArrayAsync", "ToDictionary", "ToDictionaryAsync", "ToHashSet", "ToLookup",
        "AsEnumerable", "AsAsyncEnumerable", "ToAsyncEnumerable");

    private static readonly ImmutableHashSet<string> Owners = ImmutableHashSet.Create(StringComparer.Ordinal,
        "Queryable", "Enumerable", "AsyncEnumerable", "SpoQueryableExtensions");

    private const int MaxDepth = 16;

    /// <inheritdoc/>
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = [Diagnostics.PagedServerCollection];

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
        if (call.TargetMethod is not { Name: "CreateServerCollection", ContainingType: { Name: "SpoServerCollectionExtensions" } owner }
            || owner.ContainingNamespace is not { Name: "Query", ContainingNamespace: { Name: "Core", ContainingNamespace: { Name: "SPO", ContainingNamespace: { Name: "Frelis" } } } })
            return;
        var definition = call.Arguments.FirstOrDefault(static a => a.Parameter?.Name == "definition");
        if (definition is null || Strip(definition.Value) is not IAnonymousFunctionOperation { Symbol.Parameters.Length: 1 } lambda)
            return;
        var query = lambda.Symbol.Parameters[0];
        foreach (var invocation in lambda.Body.Descendants().OfType<IInvocationOperation>())
        {
            if (!Paging.Contains(invocation.TargetMethod.Name) || !Owners.Contains(invocation.TargetMethod.ContainingType.Name) || InNestedLambda(invocation, lambda))
                continue;
            if (!StartsAt(invocation, query))
                continue;
            context.ReportDiagnostic(Diagnostic.Create(Diagnostics.PagedServerCollection, invocation.Syntax.GetLocation(), invocation.TargetMethod.Name));
        }
    }

    private static IOperation Strip(IOperation operation)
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
                case IDelegateCreationOperation creation:
                    operation = creation.Target;
                    break;
                default:
                    return operation;
            }
        }
    }

    private static bool InNestedLambda(IOperation operation, IAnonymousFunctionOperation outer)
    {
        for (var node = operation.Parent; node is not null && !ReferenceEquals(node, outer); node = node.Parent)
            if (node is IAnonymousFunctionOperation or ILocalFunctionOperation)
                return true;
        return false;
    }

    // The call is on the query: its receiver chain ends at the lambda's parameter, or at a local (made from it, as far as the analyzer cares).
    private static bool StartsAt(IInvocationOperation call, IParameterSymbol query)
    {
        IOperation? receiver = call.Instance ?? call.Arguments.FirstOrDefault()?.Value;
        for (var depth = 0; depth < MaxDepth && receiver is not null; depth++)
        {
            receiver = Strip(receiver);
            switch (receiver)
            {
                case IParameterReferenceOperation reference:
                    return SymbolEqualityComparer.Default.Equals(reference.Parameter, query);
                case ILocalReferenceOperation:
                    return true;
                case IInvocationOperation inner:
                    receiver = inner.Instance ?? inner.Arguments.FirstOrDefault()?.Value;
                    break;
                default:
                    return false;
            }
        }
        return false;
    }
}
