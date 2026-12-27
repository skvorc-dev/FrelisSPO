using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Generators;
using Xunit;

namespace Frelis.SPO.Tests.Generators;

/// <summary>SPO0077: the string overload of a raw SQL call is given text with values mixed into it (card P1.F21.3b).</summary>
public sealed class RawSqlStringAnalyzerTests
{
    private const string Usings = "using System;\nusing Frelis.SPO.Abstractions.ObjectSpace;\nusing Frelis.SPO.Abstractions.Query;\n";

    private static async Task<ImmutableArray<Diagnostic>> AnalyzeAsync(string body, string members = "", string declarations = "")
    {
        var code = Usings + declarations + "\npublic class C { public const string Fixed = \"SELECT 1\"; public static readonly string Shared = \"SELECT 2\";\n" + members +
            "public void M(ISpoObjectSpace space, string param, int id) {\n" + body + "\n} }";
        var tree = CSharpSyntaxTree.ParseText(code, new CSharpParseOptions(LanguageVersion.Latest));
        var compilation = GeneratorHarness.CreateCompilation(tree)
            .AddReferences(MetadataReference.CreateFromFile(typeof(ISpoObjectSpace).Assembly.Location));
        var diagnostics = await compilation.WithAnalyzers([new RawSqlStringAnalyzer()]).GetAnalyzerDiagnosticsAsync();
        Assert.DoesNotContain(compilation.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error);
        return [.. diagnostics.Where(d => d.Id == "SPO0077")];
    }

    [Theory]
    [InlineData("""space.SqlQuery<int>("SELECT " + param, new SpoSqlParameters());""")]
    [InlineData("""space.SqlQuery<int>("SELECT " + id, new SpoSqlParameters());""")]
    [InlineData("""space.SqlQuery<int>("SELECT a FROM t WHERE b = " + param + " AND c = 1", new SpoSqlParameters());""")]
    [InlineData("""space.SqlQuery<int>(string.Format("SELECT {0}", param), new SpoSqlParameters());""")]
    [InlineData("""space.SqlQuery<int>(string.Concat("SELECT ", param), new SpoSqlParameters());""")]
    [InlineData("""space.SqlQuery<int>($"SELECT {param}", new SpoSqlParameters());""")]
    [InlineData("""space.SqlQuery<int>($"SELECT {id}", new SpoSqlParameters(), new SpoSqlOptions());""")]
    [InlineData("""var sql = "SELECT " + param; space.SqlQuery<int>(sql, new SpoSqlParameters());""")]
    [InlineData("""var sql = $"SELECT {param}"; space.SqlQuery<int>(sql, new SpoSqlParameters());""")]
    [InlineData("""var sql = "SELECT 1"; sql += param; space.SqlQuery<int>(sql, new SpoSqlParameters());""")]
    [InlineData("""var sql = "SELECT 1"; sql = sql + " WHERE a = " + param; space.SqlQuery<int>(sql, new SpoSqlParameters());""")]
    [InlineData("""var sql = "SELECT 1"; sql = "SELECT " + id; space.SqlQuery<int>(sql, new SpoSqlParameters());""")]
    [InlineData("""var part = param; var sql = "SELECT " + part; space.SqlQuery<int>(sql, new SpoSqlParameters());""")]
    [InlineData("""space.ExecuteSql("DELETE FROM t WHERE a = " + param, new SpoSqlParameters());""")]
    [InlineData("""space.ExecuteSqlAsync($"DELETE FROM t WHERE a = {id}", new SpoSqlParameters());""")]
    public async Task TextWithValuesMixedInIsReported(string body)
    {
        var diagnostic = Assert.Single(await AnalyzeAsync(body));
        Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);
    }

    [Theory]
    [InlineData("""space.SqlQuery<int>("SELECT 1", new SpoSqlParameters());""")]
    [InlineData("""space.SqlQuery<int>(Fixed, new SpoSqlParameters());""")]
    [InlineData("""space.SqlQuery<int>("SELECT " + "1", new SpoSqlParameters());""")]
    [InlineData("""space.SqlQuery<int>(Fixed + " WHERE a = @a", new SpoSqlParameters().Add("a", param));""")]
    [InlineData("""space.SqlQuery<int>($"{Fixed} WHERE a = @a", new SpoSqlParameters().Add("a", param));""")]
    [InlineData("""space.SqlQuery<int>(param, new SpoSqlParameters());""")]
    [InlineData("""space.SqlQuery<int>(Shared, new SpoSqlParameters());""")]
    [InlineData("""space.SqlQuery<int>(Shared + " WHERE a = @a", new SpoSqlParameters().Add("a", param));""")]
    [InlineData("""var sql = "SELECT 1"; space.SqlQuery<int>(sql, new SpoSqlParameters());""")]
    [InlineData("""var sql = Fixed + " WHERE a = @a"; space.SqlQuery<int>(sql, new SpoSqlParameters().Add("a", id));""")]
    [InlineData("""var sql = "SELECT 1"; sql += " WHERE a = @a"; space.SqlQuery<int>(sql, new SpoSqlParameters().Add("a", id));""")]
    [InlineData("""var sql = param; space.SqlQuery<int>(sql, new SpoSqlParameters());""")]
    [InlineData("""space.SqlQuery<int>(Build(), new SpoSqlParameters());""")]
    [InlineData("""space.SqlQuery<int>($"SELECT {id}");""")]
    [InlineData("""space.SqlQuery<int>($"SELECT {id}", new SpoSqlOptions());""")]
    [InlineData("""space.ExecuteSql($"DELETE FROM t WHERE a = {id}");""")]
    [InlineData("""space.ExecuteSql("DELETE FROM t WHERE a = @a", new SpoSqlParameters().Add("a", id));""")]
    [InlineData("""space.SqlQuery<int>("SELECT * FROM " + SpoSql.Identifier("t") + " WHERE a = @a", new SpoSqlParameters().Add("a", id));""")]
    [InlineData("""var table = SpoSql.Identifier("t"); space.SqlQuery<int>("SELECT * FROM " + table, new SpoSqlParameters());""")]
    public async Task ConstantsHelpersUnseenOriginsAndTheInterpolatedOverloadAreNotReported(string body) =>
        Assert.Empty(await AnalyzeAsync(body, "private static string Build() => \"SELECT 1\";"));

    [Theory]
    [InlineData("OtherQuery")]
    [InlineData("OtherQuery.Frelis.SPO.Abstractions.Query")]
    public async Task SQLHelperNamesInAnotherNamespaceAreNotTrusted(string foreignNamespace)
    {
        var declarations = $$"""
            namespace {{foreignNamespace}}
            {
                public static class SpoSql { public static string Text() => "1"; }
                public readonly struct SpoSqlIdentifier { }
            }
            """;
        var body = $$"""
            space.SqlQuery<int>("SELECT " + {{foreignNamespace}}.SpoSql.Text(), new SpoSqlParameters());
            space.SqlQuery<int>("SELECT " + new {{foreignNamespace}}.SpoSqlIdentifier(), new SpoSqlParameters());
            """;

        var diagnostics = await AnalyzeAsync(body, declarations: declarations);
        Assert.Equal(2, diagnostics.Length);
    }

    [Fact]
    public async Task AnotherMethodWithTheSameNameIsNotChecked() =>
        Assert.Empty(await AnalyzeAsync("""new Other().SqlQuery("SELECT " + param);""", "private sealed class Other { public void SqlQuery(string sql) { } }"));

    [Fact]
    public async Task TheMessageNamesTheMethodAndTheWayOut()
    {
        var diagnostic = Assert.Single(await AnalyzeAsync("""space.ExecuteSql("DELETE FROM t WHERE a = " + param, new SpoSqlParameters());"""));
        var message = diagnostic.GetMessage();
        Assert.Contains("'ExecuteSql'", message, StringComparison.Ordinal);
        Assert.Contains("SpoSqlParameters", message, StringComparison.Ordinal);
    }
}
