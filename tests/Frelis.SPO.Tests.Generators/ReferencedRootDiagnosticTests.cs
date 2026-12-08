using Microsoft.CodeAnalysis;
using Xunit;

namespace Frelis.SPO.Tests.Generators;

/// <summary>
/// An application class that derives from a persistent root of a referenced assembly, as an application's file class derives from a
/// built-in one (card P1.F5d.1a, D-84, D-90): the root's family settings cannot be set again on the subclass.
/// </summary>
public sealed class ReferencedRootDiagnosticTests
{
    private const string Usings = "using Frelis.SPO.Abstractions.Metadata;\nusing Frelis.SPO.Abstractions.Entities;\n";

    private static readonly MetadataReference Library = GeneratorHarness.NamedReferenceOf("BuiltInLibrary", Usings +
        "namespace BuiltIn;\n[SpoEntity(\"3f2504e0-4f89-11d3-9a0c-0305e82c3341\")] public partial class Document : SPOBaseObject " +
        "{ [SpoField(1)] public long Size { get => field; protected set => SetPropertyValue(nameof(Size), ref field, value); } }");

    private static GeneratorRun Derive(string attributes) => GeneratorHarness.RunAs("Application", [Library], Usings +
        attributes + "[SpoMapInheritance(SpoInheritance.ParentTable)][SpoEntity(\"3f2504e0-4f89-11d3-9a0c-0305e82c3342\")] " +
        "public partial class Contract : BuiltIn.Document { [SpoField(1000)] public int Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); } }");

    [Fact]
    public void ASubclassOfAReferencedRootCompilesWithItsProtectedSystemProperties()
    {
        var run = Derive("");

        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
    }

    [Theory]
    [InlineData("[SpoSoftDelete(false)]")]
    [InlineData("[SpoSoftDelete]")]
    [InlineData("[SpoVersioning(false)]")]
    public void SoftDeleteAndVersioningOnASubclassOfAReferencedRootAreSpo0079(string attribute)
    {
        var run = Derive(attribute);

        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal(("SPO0079", DiagnosticSeverity.Error), (diagnostic.Id, diagnostic.Severity));
    }
}
