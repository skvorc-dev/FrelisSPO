using Xunit;

namespace Frelis.SPO.Tests.Generators;

/// <summary>The generated readers of <c>[SpoSqlResult]</c> types (card P1.F21.2, D-136): shape, no reflection, and the build errors SPO0074 to SPO0076.</summary>
public sealed class SqlResultGenerationTests
{
    private const string Usings = "using Frelis.SPO.Abstractions.Metadata;\n";

    private static GeneratorRun Run(string code) => GeneratorHarness.Run(Usings + code);

    private static string Reader(GeneratorRun run) =>
        run.AllGeneratedTrees.Single(t => t.FilePath.EndsWith(".SpoSqlResult.g.cs", StringComparison.Ordinal)).ToString();

    [Fact]
    public void ARecordWithAPrimaryConstructorGetsAReaderThatBuildsItByPosition()
    {
        var run = Run("namespace App { [SpoSqlResult] public partial record Open(string Number, System.DateOnly Due, int Lines, long? Extra); }");

        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
        var source = Reader(run);
        Assert.Contains("partial record Open", source, StringComparison.Ordinal);
        Assert.Contains("ModuleInitializer", source, StringComparison.Ordinal);
        Assert.Contains("new(\"Number\", typeof(string), false)", source, StringComparison.Ordinal);
        Assert.Contains("new(\"Extra\", typeof(long), true)", source, StringComparison.Ordinal);
        Assert.Contains("new Open((string)v[0]!, (global::System.DateOnly)v[1]!, (int)v[2]!, (long?)v[3])", source, StringComparison.Ordinal);
        Assert.DoesNotContain("Reflection", source, StringComparison.Ordinal);
        Assert.DoesNotContain("Activator", source, StringComparison.Ordinal);
    }

    [Fact]
    public void AClassWithSettablePropertiesGetsAnInitializerReader()
    {
        var run = Run("[SpoSqlResult] public partial class Bag { public string Name { get; set; } = \"\"; public int? Count { get; init; } public byte[]? Data { get; set; } public int Ignored { get; } }");

        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
        var source = Reader(run);
        Assert.Contains("new Bag { Name = (string)v[0]!, Count = (int?)v[1], Data = (byte[]?)v[2] }", source, StringComparison.Ordinal);
        Assert.DoesNotContain("Ignored", source, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("public partial class Outer { [SpoSqlResult] public partial class Inner { public int A { get; set; } } }", "SPO0074")]
    [InlineData("[SpoSqlResult] public class NotPartial { public int A { get; set; } }", "SPO0074")]
    [InlineData("[SpoSqlResult] public partial class Generic<T> { public int A { get; set; } }", "SPO0074")]
    [InlineData("[SpoSqlResult] public abstract partial class Abstract { public int A { get; set; } }", "SPO0074")]
    [InlineData("[SpoSqlResult] public partial class Bad { public object A { get; set; } = new(); }", "SPO0075")]
    [InlineData("[SpoSqlResult] public partial record Bad(short A);", "SPO0075")]
    [InlineData("[SpoSqlResult] public partial class Two { public Two(int a) { } public Two(string b) { } }", "SPO0076")]
    [InlineData("[SpoSqlResult] public partial class Empty { }", "SPO0076")]
    public void AnInvalidResultTypeIsABuildErrorAndEmitsNothing(string code, string id)
    {
        var run = Run(code);

        Assert.Contains(id, run.GeneratorDiagnosticIds);
        Assert.DoesNotContain(run.AllGeneratedTrees, t => t.FilePath.EndsWith(".SpoSqlResult.g.cs", StringComparison.Ordinal));
    }
}
