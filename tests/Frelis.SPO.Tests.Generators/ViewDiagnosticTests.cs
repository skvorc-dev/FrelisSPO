using System.Globalization;
using Xunit;

namespace Frelis.SPO.Tests.Generators;

public sealed class ViewDiagnosticTests
{
    private const string ViewId = "537f3ea3-0000-4000-8000-000000000001";
    private const string Usings = """
        using System;
        using System.Linq;
        using Frelis.SPO.Abstractions.Entities;
        using Frelis.SPO.Abstractions.Metadata;

        """;
    private const string Entity = """
        [SpoEntity("537f3ea3-0000-4000-8000-000000000001")]
        public partial class Source : SPOBaseObject { }
        """;
    private const string View = """
        [SpoView("537f3ea3-0000-4000-8000-000000000001")]
        public partial class TestView : SPOBaseView, ISpoView<TestView>
        {
            private static readonly Guid Value = Guid.Empty;
            public partial Guid Other { get; init; }
            public static IQueryable<TestView> Define(ISpoViewSource s) =>
                s.Query<Source>().Select(row => new TestView { Id = row.Id, Other = row.Id });
        }
        """;
    private const string Projection = "s.Query<Source>().Select(row => new TestView { Id = row.Id, Other = row.Id })";

    private static string Source(string view) => Usings + Entity.Replace(ViewId, "537f3ea3-0000-4000-8000-000000000002", StringComparison.Ordinal) + "\n" + view;

    [Theory]
    [InlineData("partial class TestView", "class TestView", "SPO0098")]
    [InlineData("SPOBaseView, ISpoView", "ViewParent, ISpoView", "SPO0099")]
    [InlineData(ViewId, "invalid", "SPO0100")]
    [InlineData("get; init;", "get; set;", "SPO0101")]
    [InlineData("=>\n        " + Projection + ";", "{ var local = s; return " + Projection + "; }", "SPO0102")]
    [InlineData(Projection, "s.Query<TestView>()", "SPO0103")]
    [InlineData("Id = row.Id, ", "", "SPO0104")]
    [InlineData("Id = row.Id", "Id = (Guid?)row.Id", "SPO0104")]
    [InlineData("Id = row.Id", "Id = s is null ? row.Id : row.Id", "SPO0106")]
    [InlineData(", Other = row.Id", "", "SPO0105")]
    [InlineData(", Other = row.Id", ", Other = row.Id, Other = row.Id", "SPO0105")]
    [InlineData(Projection, "s.Query<Source>().Select(row => { var local = row.Id; return new { row, local }; }).Select(x => new TestView { Id = x.row.Id, Other = x.local })", "SPO0106")]
    [InlineData("Other = row.Id", "Other = Value", "SPO0107")]
    [InlineData("Other = row.Id", "Other = Guid.NewGuid()", "SPO0107")]
    [InlineData("Other = row.Id", "Other = new Guid(\"00000000-0000-0000-0000-000000000000\")", "SPO0107")]
    [InlineData("Other = row.Id", "Other = DateTime.UtcNow == default ? row.Id : row.Id", "SPO0107")]
    public void InvalidViewReportsOneShapeError(string before, string after, string id)
    {
        var normalized = View.ReplaceLineEndings("\n");
        Assert.Contains(before, normalized, StringComparison.Ordinal);
        var view = normalized.Replace(before, after, StringComparison.Ordinal);
        var result = GeneratorHarness.Run(Source(view) + "\npublic class ViewParent : SPOBaseView { }");
        Assert.Equal(id, Assert.Single(result.GeneratorDiagnosticIds));
        Assert.DoesNotContain(result.GeneratedTrees, t => t.FilePath.EndsWith(".SpoView.g.cs", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("", "", "SPO0197")]
    [InlineData(", IdColumn = \"not-an-identifier\"", "", "SPO0197")]
    [InlineData(", IdColumn = \"key\", Name = \"bad.name\"", "", "SPO1003")]
    [InlineData(", IdColumn = \"key\", Schema = \"bad.name\"", "", "SPO1003")]
    [InlineData(", IdColumn = \"key\"", "public static void Define() { }", "SPO0198")]
    public void AnExistingViewRefusesInvalidDeclarations(string options, string member, string code)
    {
        var result = GeneratorHarness.Run(Usings + $$"""
            [SpoView("{{ViewId}}", Existing = true{{options}})]
            public partial class Existing : SPOBaseView<int> { {{member}} }
            """);
        Assert.Equal(code, Assert.Single(result.GeneratorDiagnosticIds));
    }

    [Fact]
    public void AnExistingViewGeneratesItsReaderWithoutADefinition()
    {
        var result = GeneratorHarness.Run(Usings + $$"""
            [SpoView("{{ViewId}}", Existing = true, Name = "v_items", Schema = "reports", IdColumn = "external_id")]
            public partial class Existing : SPOBaseView<int>
            {
                [SpoColumn("raw_amount")]
                public partial int Amount { get; init; }
            }
            """);
        Assert.Empty(result.GeneratorDiagnostics);
        Assert.Empty(result.CompilationErrors);
        var generated = Assert.Single(result.GeneratedTrees, static t => t.FilePath.EndsWith(".SpoView.g.cs", StringComparison.Ordinal)).ToString();
        Assert.Contains("external_id", generated, StringComparison.Ordinal);
        Assert.Contains("raw_amount", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("Define(source)", generated, StringComparison.Ordinal);
    }

    [Fact]
    public void LambdaCannotCaptureItsLocalThroughAnotherLambda()
    {
        var bad = View.Replace(Projection,
            "s.Query<Source>().Where(row => { var local = row.Id; return s.Query<Source>().Any(inner => inner.Id == local); }).Select(row => new TestView { Id = row.Id, Other = row.Id })",
            StringComparison.Ordinal);
        Assert.Equal("SPO0106", Assert.Single(GeneratorHarness.Run(Source(bad)).GeneratorDiagnosticIds));
    }

    [Fact]
    public void EntityAndViewShareTheIdSpaceInOneCompilation() =>
        Assert.Equal("SPO0003", Assert.Single(GeneratorHarness.Run(Usings + Entity + "\n" + View).GeneratorDiagnosticIds));

    [Fact]
    public void AViewConflictsWithAnEntityIdFromAReference()
    {
        var entity = GeneratorHarness.NamedReferenceOf("ViewEntityLibrary", Usings + Entity);
        var run = GeneratorHarness.RunAs("ViewConsumer", [entity], Usings + View);
        Assert.Equal("SPO0043", Assert.Single(run.GeneratorDiagnosticIds));
    }

    [Fact]
    public void AViewPublishesItsIdToReferencingEntityBuilds()
    {
        var view = GeneratorHarness.NamedReferenceOf("ViewLibrary", Source(View));
        const string consumerEntity = """
            [SpoEntity("537f3ea3-0000-4000-8000-000000000001")]
            public partial class ConsumerEntity : SPOBaseObject { }
            """;
        var run = GeneratorHarness.RunAs("EntityConsumer", [view], Usings + consumerEntity);
        Assert.Equal("SPO0043", Assert.Single(run.GeneratorDiagnosticIds));
    }

    [Theory]
    [InlineData("en", "non-nullable key")]
    [InlineData("de", "Schlüsselausdruck")]
    [InlineData("hr", "ne dopušta null")]
    [InlineData("es", "no anulable")]
    public void ShapeDiagnosticsAreLocalized(string culture, string expected)
    {
        var diagnostic = Assert.Single(GeneratorHarness.Run(Source(View.Replace("Id = row.Id, ", "", StringComparison.Ordinal))).GeneratorDiagnostics);
        Assert.Contains(expected, diagnostic.GetMessage(CultureInfo.GetCultureInfo(culture)), StringComparison.Ordinal);
    }
}
