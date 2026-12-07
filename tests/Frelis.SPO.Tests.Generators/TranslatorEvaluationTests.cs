using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace Frelis.SPO.Tests.Generators;

/// <summary>
/// The query cache's safety net (cards P1.F6b.3, P1.F6.5): a value the translator evaluates to decide SQL text, or to bind, must be one the shape scan
/// read and recorded in the plan key. Both read through <c>ValueTape</c>, so the tape is the only place that evaluates an expression for them: a new
/// direct evaluation in the translator or in a scan would be a value the key knows nothing about, and it fails this test until it goes through the tape.
/// </summary>
public sealed class TranslatorEvaluationTests
{
    // The tape's own sites: the read of a caller without a tape, the scan's read, and the translator's fallback read of a value the scan did not see.
    private static readonly (string Method, int Calls)[] TapeSites = [("ReadFrom", 1), ("TryScan", 1)];

    // Evaluate's own recursion for the member chain of a captured variable.
    private static readonly (string Method, int Calls)[] TranslatorSites = [("ReadMember", 1)];

    /// <summary>The methods of a source text that call <c>Evaluate</c>, with the number of calls, and those that compile or invoke an expression other than <c>Evaluate</c>.</summary>
    internal static (List<(string Method, int Calls)> Evaluations, List<string> Compilers) Sites(string source)
    {
        var root = CSharpSyntaxTree.ParseText(source).GetRoot();
        var evaluations = new Dictionary<string, int>(StringComparer.Ordinal);
        var compilers = new List<string>();
        foreach (var call in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            var method = call.Ancestors().OfType<MethodDeclarationSyntax>().FirstOrDefault()?.Identifier.Text ?? "<outside a method>";
            var name = call.Expression switch
            {
                IdentifierNameSyntax identifier => identifier.Identifier.Text,
                MemberAccessExpressionSyntax member => member.Name.Identifier.Text,
                _ => string.Empty,
            };
            if (name == "Evaluate" && method != "Evaluate")
                evaluations[method] = evaluations.GetValueOrDefault(method) + 1;
            else if (name is "Compile" or "DynamicInvoke" && method != "Evaluate")
                compilers.Add(method);
        }

        return ([.. evaluations.Select(e => (e.Key, e.Value)).OrderBy(e => e.Key, StringComparer.Ordinal)], compilers);
    }

    private static string Source(string file)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "FrankenSPO.slnx")))
            directory = directory.Parent;
        Assert.NotNull(directory);
        return File.ReadAllText(Path.Combine(directory.FullName, "src", "Frelis.SPO.Core", "Query", file));
    }

    [Fact]
    public void TheTapeIsTheOnlySiteThatEvaluatesForTheTranslatorAndTheScans()
    {
        var (translator, translatorCompilers) = Sites(Source("QueryTranslator.cs"));
        Assert.Equal(TranslatorSites, translator);
        Assert.Empty(translatorCompilers); // an expression is compiled and invoked in Evaluate alone

        // The grouping part compiles the shape of a projection (a delegate that builds the result), never a value; it evaluates nothing.
        Assert.Empty(Sites(Source("QueryTranslator.Grouping.cs")).Evaluations);

        // The scans of FindObject (FindPlan.cs) and of a simple query (SimpleShape.cs) read through the tape.
        foreach (var scan in new[] { "FindPlan.cs", "SimpleShape.cs" })
        {
            var (evaluations, compilers) = Sites(Source(scan));
            Assert.Empty(evaluations);
            Assert.Empty(compilers);
        }

        var (tape, tapeCompilers) = Sites(Source("ValueTape.cs"));
        // Read is an expression-bodied static method: its call is counted under the method it is in.
        Assert.Equal([("Read", 1), .. TapeSites], tape);
        Assert.Empty(tapeCompilers);
    }

    [Fact]
    public void ANewDirectEvaluationInTheTranslatorIsFound()
    {
        var original = Source("QueryTranslator.cs");
        var changed = original.Replace("private int Count(Expression expression)", "private static object? Sneaky(Expression e) => Evaluate(e);\n\n    private int Count(Expression expression)", StringComparison.Ordinal);
        Assert.NotEqual(original, changed);

        var (evaluations, _) = Sites(changed);

        Assert.NotEqual(TranslatorSites, evaluations);
        Assert.Contains(("Sneaky", 1), evaluations);
    }

    [Fact]
    public void ANewDirectEvaluationInAScanIsFound()
    {
        var original = Source("SimpleShape.cs");
        var changed = original.Replace("private bool MarkPaged(ref bool paged)", "private static object? Sneaky(System.Linq.Expressions.Expression e) => QueryTranslator.Evaluate(e);\n\n    private bool MarkPaged(ref bool paged)", StringComparison.Ordinal);
        Assert.NotEqual(original, changed);

        var (evaluations, _) = Sites(changed);

        Assert.Contains(("Sneaky", 1), evaluations);
    }

    [Fact]
    public void ADirectCompileOutsideTheHelperIsFound()
    {
        var (_, compilers) = Sites("class C { void M(System.Linq.Expressions.Expression e) { System.Linq.Expressions.Expression.Lambda(e).Compile(); } }");

        Assert.Equal(["M"], compilers);
    }
}
