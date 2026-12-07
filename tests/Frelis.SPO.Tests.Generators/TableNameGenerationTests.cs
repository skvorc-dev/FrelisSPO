using Xunit;

namespace Frelis.SPO.Tests.Generators;

public sealed class TableNameGenerationTests
{
    [Fact]
    public void ExplicitTableNameIsEmittedIntoMetadata()
    {
        var run = GeneratorHarness.Run(
            "using Frelis.SPO.Abstractions.Metadata;\n" +
            "[SpoEntity(\"3f2504e0-4f89-11d3-9a0c-0305e82c3301\", Table = \"media_items\")] public partial class MediaItem : Frelis.SPO.Abstractions.Entities.SPOBaseObject { [SpoField(1)] public string Title { get; set; } = \"\"; }");
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
        var generated = string.Concat(run.GeneratedTrees.Select(t => t.ToString()));
        Assert.Contains("\"media_items\")" + MetadataEnd, generated);
    }

    [Fact]
    public void MissingTableNameIsEmittedAsNull()
    {
        var run = GeneratorHarness.Run(
            "using Frelis.SPO.Abstractions.Metadata;\n" +
            "[SpoEntity(\"3f2504e0-4f89-11d3-9a0c-0305e82c3301\")] public partial class MediaItem : Frelis.SPO.Abstractions.Entities.SPOBaseObject { [SpoField(1)] public string Title { get; set; } = \"\"; }");
        var generated = string.Concat(run.GeneratedTrees.Select(t => t.ToString()));
        Assert.Contains("null)" + MetadataEnd, generated);
    }

    [Fact]
    public void TablePrefixIsEmittedIntoMetadata()
    {
        var run = GeneratorHarness.Run(
            "using Frelis.SPO.Abstractions.Metadata;\n" +
            "[SpoEntity(\"3f2504e0-4f89-11d3-9a0c-0305e82c3301\", TablePrefix = \"crm_\")] public partial class MediaItem : Frelis.SPO.Abstractions.Entities.SPOBaseObject { [SpoField(1)] public string Title { get; set; } = \"\"; }");
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
        var generated = string.Concat(run.GeneratedTrees.Select(t => t.ToString()));
        Assert.Contains("tablePrefix: \"crm_\")" + MetadataEnd, generated);
    }

    [Fact]
    public void BothTableNameAndTablePrefixAreEmittedIntoMetadata()
    {
        var run = GeneratorHarness.Run(
            "using Frelis.SPO.Abstractions.Metadata;\n" +
            "[SpoEntity(\"3f2504e0-4f89-11d3-9a0c-0305e82c3301\", Table = \"custom_table\", TablePrefix = \"crm_\")] public partial class MediaItem : Frelis.SPO.Abstractions.Entities.SPOBaseObject { [SpoField(1)] public string Title { get; set; } = \"\"; }");
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
        var generated = string.Concat(run.GeneratedTrees.Select(t => t.ToString()));
        Assert.Contains("\"custom_table\", tablePrefix: \"crm_\")" + MetadataEnd, generated);
    }

    // The metadata constructor call ends the line; its object initializer (associations, typed row access) follows.
    private static readonly string MetadataEnd = Environment.NewLine + "    {";
}
