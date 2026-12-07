using System.Globalization;
using Xunit;

namespace Frelis.SPO.Tests.Generators;

/// <summary>A lite entity (<c>SPOLiteObject&lt;TKey&gt;</c>) keeps only <c>Id</c>: switches and system column names other than <c>IdColumn</c> are SPO0041 (D-110).</summary>
public sealed class LiteObjectDiagnosticTests
{
    private const string Usings = "using Frelis.SPO.Abstractions.Metadata;\nusing Frelis.SPO.Abstractions.Entities;\n";
    private const string Id1 = "3f2504e0-4f89-11d3-9a0c-0305e82c3301";
    private const string PropertyMetadata = "new global::Frelis.SPO.Abstractions.Metadata.PropertyMetadata(";

    private static string Lite(string attributes, string keyType = "string") =>
        Usings + $"[SpoEntity(\"{Id1}\")] {attributes} public partial class Tag : SPOLiteObject<{keyType}> {{ [SpoField(1)] public string Name {{ get; set; }} = \"\"; }}";

    [Theory]
    [InlineData("System.Guid")]
    [InlineData("string")]
    [InlineData("int")]
    [InlineData("long")]
    public void ALiteEntityCarriesOnlyIdAndItsOwnFields(string keyType)
    {
        var run = GeneratorHarness.Run(Lite("", keyType));

        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
        var code = run.GeneratedTrees.Single().ToString();
        Assert.Contains(PropertyMetadata + "1000001, \"Id\"", code);
        Assert.Contains(PropertyMetadata + "1, \"Name\"", code);
        foreach (var system in new[] { "CreatedAt", "ModifiedAt", "IsDeleted", "DeletedAt", "Version" })
            Assert.DoesNotContain($"\"{system}\"", code);
        Assert.DoesNotContain("SpoBaseObjectSettings", code);
    }

    [Theory]
    [InlineData("[SpoSoftDelete]", "[SpoSoftDelete]")]
    [InlineData("[SpoSoftDelete(false)]", "[SpoSoftDelete]")]
    [InlineData("[SpoVersioning]", "[SpoVersioning]")]
    [InlineData("[SpoVersioning(false)]", "[SpoVersioning]")]
    public void ASwitchOnALiteEntityIsReportedOnTheAttribute(string attribute, string named)
    {
        var source = Lite(attribute);
        var run = GeneratorHarness.Run(source);

        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("SPO0041", diagnostic.Id);
        Assert.Contains("'Tag'", diagnostic.GetMessage(CultureInfo.InvariantCulture));
        Assert.Contains($"'{named}'", diagnostic.GetMessage(CultureInfo.InvariantCulture));
        Assert.Equal(attribute.Trim('[', ']'), source.Substring(diagnostic.Location.SourceSpan.Start, diagnostic.Location.SourceSpan.Length));
        Assert.Empty(run.GeneratedTrees);
    }

    [Theory]
    [InlineData("CreatedAtColumn")]
    [InlineData("ModifiedAtColumn")]
    [InlineData("IsDeletedColumn")]
    [InlineData("DeletedAtColumn")]
    [InlineData("VersionColumn")]
    public void ASystemColumnNameOnALiteEntityIsReportedOnTheNamedArgument(string property)
    {
        var argument = $"{property} = \"x\"";
        var source = Lite($"[SpoBaseObject(IdColumn = \"tag_id\", {argument})]");
        var run = GeneratorHarness.Run(source);

        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("SPO0041", diagnostic.Id);
        Assert.Contains($"'{property}'", diagnostic.GetMessage(CultureInfo.InvariantCulture));
        Assert.Equal(argument, source.Substring(diagnostic.Location.SourceSpan.Start, diagnostic.Location.SourceSpan.Length));
    }

    [Fact]
    public void EverySettingOnALiteEntityIsReportedOnce()
    {
        var run = GeneratorHarness.Run(Lite("[SpoSoftDelete] [SpoVersioning(false)] [SpoBaseObject(CreatedAtColumn = \"a\", VersionColumn = \"b\")]"));

        Assert.Equal(["SPO0041", "SPO0041", "SPO0041", "SPO0041"], run.GeneratorDiagnosticIds);
    }

    [Theory]
    [InlineData("[SpoBaseObject(IdColumn = \"tag_id\")]", "SpoBaseObjectSettings(null, null, \"tag_id\", null, null, null, null, null)")]
    [InlineData("[SpoBaseObject]", "SpoBaseObjectSettings(null, null)")]
    public void IdColumnAndABareSpoBaseObjectAreAllowedOnALiteEntity(string attribute, string expected)
    {
        var run = GeneratorHarness.Run(Lite(attribute));

        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
        Assert.Contains(expected, run.GeneratedTrees.Single().ToString());
    }

    [Theory]
    [InlineData("SPOObject<string>")]
    [InlineData("SPOBaseObject")]
    public void TheSameSettingsOnAFullEntityAreNotReported(string baseClass)
    {
        var run = GeneratorHarness.Run(Usings + $"[SpoEntity(\"{Id1}\")] [SpoSoftDelete(false)] [SpoVersioning] [SpoBaseObject(CreatedAtColumn = \"a\")] public partial class Tag : {baseClass} {{ [SpoField(1)] public string Name {{ get; set; }} = \"\"; }}");

        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
    }

    [Fact]
    public void ALiteEntityMayOwnAPropertyNamedLikeASystemField()
    {
        var run = GeneratorHarness.Run(Usings + $"[SpoEntity(\"{Id1}\")] public partial class Tag : SPOLiteObject<int> {{ [SpoField(1)] public System.DateTimeOffset CreatedAt {{ get; set; }} }}");

        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Contains(PropertyMetadata + "1, \"CreatedAt\"", run.GeneratedTrees.Single().ToString());
    }

    [Theory]
    [InlineData("en", "keeps only Id")]
    [InlineData("de", "nur Id")]
    [InlineData("es", "solo tiene Id")]
    [InlineData("hr", "samo Id")]
    public void TheMessageIsTranslated(string culture, string expected)
    {
        var diagnostic = Assert.Single(GeneratorHarness.Run(Lite("[SpoSoftDelete]")).GeneratorDiagnostics);

        Assert.Contains(expected, diagnostic.GetMessage(new CultureInfo(culture)));
    }
}
