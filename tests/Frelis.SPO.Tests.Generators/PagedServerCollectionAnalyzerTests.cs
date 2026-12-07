using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Generators;
using Xunit;

namespace Frelis.SPO.Tests.Generators;

/// <summary>SPO0091: the definition of a server-mode collection pages or materializes the query (card P1.F18.8, D-105 (5)).</summary>
public sealed class PagedServerCollectionAnalyzerTests
{
    // The test compilation does not reference Core: these stand in for the two types of its namespace the analyzer recognizes by name.
    private const string Stubs = """
        using System;
        using System.Linq;
        using System.Linq.Expressions;
        using Frelis.SPO.Abstractions.ObjectSpace;
        namespace Frelis.SPO.Core.Query
        {
            public static class SpoServerCollectionExtensions
            {
                public static object CreateServerCollection<T>(this ISpoObjectSpace space, Func<IQueryable<T>, IQueryable<T>> definition, int pageSize = 100) where T : class => definition;
            }
            public static class SpoQueryableExtensions
            {
                public static object ToPage<T>(this IQueryable<T> source, int page, int size, bool count = true) => source;
                public static IQueryable<T> IncludeDeleted<T>(this IQueryable<T> source) => source;
            }
        }
        namespace App
        {
            using Frelis.SPO.Core.Query;
            public class Row { public int Score { get; set; } public string Name { get; set; } = ""; }
            public static class Mine { public static IQueryable<T> Take<T>(this IQueryable<T> q, string what) => q; public static IQueryable<T> ToList<T>(this IQueryable<T> q, string what) => q; }
            public class C
            {
                private static IQueryable<Row> Common(IQueryable<Row> q) => q.Where(r => r.Score > 1);
                public void M(ISpoObjectSpace space, int n)
                {
        """;

    private static async Task<ImmutableArray<Diagnostic>> AnalyzeAsync(string body)
    {
        var tree = CSharpSyntaxTree.ParseText(Stubs + "\n" + body + "\n} } }", new CSharpParseOptions(LanguageVersion.Latest));
        var compilation = GeneratorHarness.CreateCompilation(tree)
            .AddReferences(MetadataReference.CreateFromFile(typeof(ISpoObjectSpace).Assembly.Location));
        var diagnostics = await compilation.WithAnalyzers([new PagedServerCollectionAnalyzer()]).GetAnalyzerDiagnosticsAsync();
        Assert.DoesNotContain(compilation.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error);
        return [.. diagnostics.Where(d => d.Id == "SPO0091")];
    }

    [Theory]
    [InlineData("q => q.Skip(10)", "Skip")]
    [InlineData("q => q.Take(10)", "Take")]
    [InlineData("q => q.OrderBy(r => r.Score).Skip(5).Take(5)", null)]
    [InlineData("q => q.SkipWhile(r => r.Score < 1)", "SkipWhile")]
    [InlineData("q => q.TakeWhile(r => r.Score < 1)", "TakeWhile")]
    [InlineData("q => q.SkipLast(1)", "SkipLast")]
    [InlineData("q => q.TakeLast(1)", "TakeLast")]
    [InlineData("q => q.ToList().AsQueryable()", "ToList")]
    [InlineData("q => q.ToArray().AsQueryable()", "ToArray")]
    [InlineData("q => q.AsEnumerable().AsQueryable()", "AsEnumerable")]
    [InlineData("q => q.ToHashSet().AsQueryable()", "ToHashSet")]
    [InlineData("q => q.ToDictionary(r => r.Name).Values.AsQueryable()", "ToDictionary")]
    [InlineData("q => q.Where(r => r.Score > 1).Take(3).OrderBy(r => r.Name)", "Take")]
    [InlineData("q => { var page = q.Where(r => r.Score > 1).Take(3); return page; }", "Take")]
    [InlineData("q => { return q.Skip(1); }", "Skip")]
    [InlineData("q => q.Where(r => r.Score > 1).IncludeDeleted().Take(1)", "Take")]
    [InlineData("(IQueryable<Row> q) => q.Take(2)", "Take")]
    [InlineData("q => Common(q).Skip(2)", "Skip")]
    public async Task APagingOrMaterializingCallInTheDefinitionIsReported(string definition, string? name)
    {
        var found = await AnalyzeAsync($"space.CreateServerCollection<Row>({definition});");
        Assert.NotEmpty(found);
        Assert.All(found, d => Assert.Equal(DiagnosticSeverity.Warning, d.Severity));
        if (name is not null)
            Assert.Contains(name, Assert.Single(found).GetMessage(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ToPageIsReported()
    {
        var found = await AnalyzeAsync("space.CreateServerCollection<Row>(q => { q.ToPage(1, 10); return q; });");
        Assert.Contains("ToPage", Assert.Single(found).GetMessage(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task EachOffendingCallIsReportedOnceWithTheNamedArgumentToo()
    {
        var found = await AnalyzeAsync("space.CreateServerCollection<Row>(pageSize: 20, definition: q => q.Skip(1).Take(2));");
        Assert.Equal(2, found.Length);
    }

    [Theory]
    [InlineData("q => q")]
    [InlineData("q => q.Where(r => r.Score > 1)")]
    [InlineData("q => q.Where(r => r.Score > 1 && r.Name != \"x\").OrderBy(r => r.Name).ThenByDescending(r => r.Score)")]
    [InlineData("q => q.IncludeDeleted().OrderBy(r => r.Name)")]
    [InlineData("q => Common(q)")]
    [InlineData("q => q.Where(r => new[] { 1, 2 }.Take(1).Contains(r.Score))")]
    [InlineData("q => q.Where(r => r.Name.Take(1).Any())")]
    [InlineData("q => q.Where(r => new[] { 1, 2 }.ToList().Contains(r.Score))")]
    [InlineData("q => q.Take(\"my own extension\")")]
    [InlineData("q => q.ToList(\"my own extension\")")]
    public async Task AFilterAndSortOnlyDefinitionAndUnrelatedCallsAreNotReported(string definition) =>
        Assert.Empty(await AnalyzeAsync($"space.CreateServerCollection<Row>({definition});"));

    [Theory]
    [InlineData("var rows = new[] { new Row() }; var n2 = rows.Take(1).ToList();")]
    [InlineData("var q2 = new[] { new Row() }.AsQueryable().Take(1);")]
    [InlineData("space.CreateServerCollection<Row>(Common);")]
    [InlineData("Func<IQueryable<Row>, IQueryable<Row>> built = q => q.Take(1); space.CreateServerCollection<Row>(built);")]
    public async Task CallsOutsideALambdaDefinitionAreNotSeen(string body) =>
        Assert.Empty(await AnalyzeAsync(body));

    [Fact]
    public async Task ThePageSizeArgumentIsNotADefinition() =>
        Assert.Empty(await AnalyzeAsync("space.CreateServerCollection<Row>(q => q.Where(r => r.Score > n), Math.Min(n, 50));"));
}
