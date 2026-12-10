using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace Frelis.SPO.Tests.Generators;

public sealed class ParameterFieldCoverageTests
{
    // These are paging, scale helpers, counts, generated trim characters, and untyped registered-function arguments.
    private static readonly (string Method, int Count)[] Unlinked =
    [
        ("Collection", 3), ("RenderRegisteredOperand", 1), ("RenderValue", 1),
        ("RenderValueScaled", 1), ("Select", 1), ("TakeNumbers", 1),
    ];

    [Fact]
    public void TheRenderersAndTranslatorRequireExplicitParameterOrigins()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "FrankenSPO.slnx")))
            root = root.Parent;
        Assert.NotNull(root);
        var source = Path.Combine(root.FullName, "src");
        var core = Path.Combine(source, "Frelis.SPO.Core");
        var files = Directory.EnumerateFiles(Path.Combine(core, "Sql"), "SqlRenderer*.cs")
            .Concat(Directory.EnumerateFiles(Path.Combine(core, "Query"), "QueryTranslator*.cs"))
            .Concat(new[] { "SQLite", "PostgreSQL", "SqlServer" }.SelectMany(provider =>
                Directory.EnumerateFiles(Path.Combine(source, "Frelis.SPO.Provider." + provider, "Data"), "*SpoConnection.Rows.cs")))
            .ToArray();
        var sites = files.SelectMany(file => Inspect(File.ReadAllText(file))).ToArray();
        Assert.True(sites.Count(site => site.Kind == "field") >= 30);
        Assert.Equal(2, sites.Count(site => site.Kind == "raw"));
        Assert.Equal(Unlinked, sites.Where(site => site.Kind == "unlinked").GroupBy(site => site.Method)
            .Select(group => (group.Key, group.Count())).OrderBy(site => site.Key, StringComparer.Ordinal));
        Assert.DoesNotContain(sites, site => site.Kind == "missing");
    }

    [Fact]
    public void ANewUnclassifiedParameterIsDetected()
    {
        var sites = Inspect("class C { string Compare(object value) => AddParameter(value); }");
        Assert.Contains(("Compare", "missing"), sites);
    }

    private static IEnumerable<(string Method, string Kind)> Inspect(string source)
    {
        var tree = CSharpSyntaxTree.ParseText(source);
        foreach (var node in tree.GetRoot().DescendantNodes())
        {
            var method = node.Ancestors().OfType<MethodDeclarationSyntax>().FirstOrDefault()?.Identifier.ValueText ?? "<outside a method>";
            if (node is InvocationExpressionSyntax invocation)
            {
                var name = invocation.Expression switch
                {
                    IdentifierNameSyntax direct => direct.Identifier.ValueText,
                    MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
                    _ => string.Empty,
                };
                var arguments = invocation.ArgumentList.Arguments;
                if (name == "AddParameter")
                    yield return (method, arguments.Count != 2 ? "missing" : Unspecified(arguments[1].Expression) ? "unlinked" : "field");
                if (name == "AddRawParameter")
                    yield return (method, method == "Raw" && arguments.Count == 2 ? "raw" : "missing");
                if (name == "BindParameter" && method is not ("AddParameter" or "AddRawParameter"))
                    yield return (method, "missing");
            }
            if (node is ObjectCreationExpressionSyntax { Type: IdentifierNameSyntax type, ArgumentList: { } args })
            {
                if (type.Identifier.ValueText == "StatementParameter")
                    yield return (method, args.Arguments.Any(arg => arg.NameColon?.Name.Identifier.ValueText == "Field"
                        && !Unspecified(arg.Expression)) ? "field" : "missing");
                if (type.Identifier.ValueText is "SpoComparisonPredicate" or "SpoStringMatchPredicate" or "SpoKeysetComparisonPredicate")
                    yield return (method, args.Arguments.Count > 0 && !Unspecified(args.Arguments[0].Expression) ? "field" : "missing");
            }
        }
    }

    private static bool Unspecified(ExpressionSyntax expression) => expression.IsKind(SyntaxKind.NullLiteralExpression)
        || expression.IsKind(SyntaxKind.DefaultLiteralExpression) || expression.IsKind(SyntaxKind.DefaultExpression)
        || expression is LiteralExpressionSyntax literal && literal.IsKind(SyntaxKind.StringLiteralExpression) && literal.Token.ValueText.Length == 0;
}
