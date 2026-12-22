using System.Collections.Immutable;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Emit;
using Microsoft.CodeAnalysis.Text;
using Frelis.SPO.Generators;

namespace Frelis.SPO.Tests.Generators;

internal sealed record GeneratorRun(Compilation Output, ImmutableArray<Diagnostic> GeneratorDiagnostics, ImmutableArray<SyntaxTree> AllGeneratedTrees)
{
    private const string EntityIdFile = "SpoEntityIds.g.cs";

    /// <summary>The per-entity metadata trees; the assembly-level entity id file is separate (<see cref="EntityIdTrees"/>).</summary>
    public ImmutableArray<SyntaxTree> GeneratedTrees => [.. AllGeneratedTrees.Where(t => !t.FilePath.EndsWith(EntityIdFile, StringComparison.Ordinal))];

    public IEnumerable<SyntaxTree> EntityIdTrees => AllGeneratedTrees.Where(t => t.FilePath.EndsWith(EntityIdFile, StringComparison.Ordinal));

    public IEnumerable<string> GeneratorDiagnosticIds => GeneratorDiagnostics.Select(d => d.Id);

    public IEnumerable<Diagnostic> CompilationErrors =>
        Output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error && !d.Id.StartsWith("SPO", StringComparison.Ordinal));
}

internal static class GeneratorHarness
{
    // The test sources compile without Core, which this project references only to run activation over generated metadata: the
    // generator and the analyzers behave differently where Core is referenced, and some tests declare stand-ins for its types.
    // Providers are left out too: the generator registers a referenced provider, and the tests add the ones they need.
    private static readonly ImmutableArray<MetadataReference> References =
        [.. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Where(path => Path.GetFileName(path) != "Frelis.SPO.Core.dll"
                && !Path.GetFileName(path).StartsWith("Frelis.SPO.Provider.", StringComparison.Ordinal))
            .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path))];

    private const string DefaultAssemblyName = "GeneratorTestAssembly";

    public static CSharpCompilation CreateCompilation(params SyntaxTree[] trees) =>
        CreateCompilation(DefaultAssemblyName, [], trees);

    public static CSharpCompilation CreateCompilation(string assemblyName, IEnumerable<MetadataReference> extraReferences, IEnumerable<SyntaxTree> trees) =>
        CSharpCompilation.Create(
            assemblyName,
            trees,
            References.AddRange(extraReferences),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

    public static GeneratorRun Run(params string[] sources) => RunAs(DefaultAssemblyName, [], sources);

    /// <summary>Runs the generator with additional files and compiler options (the id registry and its mode, card P1.F2c-2.1a).</summary>
    public static GeneratorRun RunWith(ImmutableArray<AdditionalText> additional, AnalyzerConfigOptionsProvider? options, params string[] sources)
    {
        var parseOptions = new CSharpParseOptions(LanguageVersion.Latest);
        var compilation = CreateCompilation(DefaultAssemblyName, [], sources.Select(s => CSharpSyntaxTree.ParseText(s, parseOptions)));
        // The driver is immutable: the additional files and the options are set on it before the run.
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new SpoMetadataGenerator());
        if (additional.Length > 0)
            driver = driver.AddAdditionalTexts(additional);
        if (options is not null)
            driver = driver.WithUpdatedAnalyzerConfigOptions(options);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);
        return new GeneratorRun(output, diagnostics, driver.GetRunResult().GeneratedTrees);
    }

    /// <summary>Runs the generator with one registry file and its mode (card P1.F2c-2.1a); a null mode is no MSBuild property at all.</summary>
    public static GeneratorRun RunWithRegistry(string registry, string? mode = null, params string[] sources)
    {
        var additional = ImmutableArray.Create<AdditionalText>(new InMemoryAdditionalText("spo-ids.json", registry));
        var options = mode is null ? null : new TestAnalyzerOptions(new Dictionary<string, string> { ["build_property.SpoIdRegistry"] = mode });
        return RunWith(additional, options, sources);
    }

    /// <summary>Runs the generator on a compilation with its own assembly name and extra references (for example <see cref="ReferenceOf(string[])"/> images).</summary>
    public static GeneratorRun RunAs(string assemblyName, IEnumerable<MetadataReference> extraReferences, params string[] sources)
    {
        var options = new CSharpParseOptions(LanguageVersion.Latest);
        var compilation = CreateCompilation(assemblyName, extraReferences, sources.Select(s => CSharpSyntaxTree.ParseText(s, options)));

        GeneratorDriver driver = CSharpGeneratorDriver.Create(new SpoMetadataGenerator());
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);
        return new GeneratorRun(output, diagnostics, driver.GetRunResult().GeneratedTrees);
    }

    /// <summary>Compiles the sources with the generator and returns a metadata-only reference image, so only what survives in a real reference is visible.</summary>
    public static MetadataReference ReferenceOf(params string[] sources) => ReferenceImage(DefaultAssemblyName, metadataOnly: true, sources);

    /// <summary>Like <see cref="ReferenceOf(string[])"/>, with an assembly name of its own so several images can be referenced together.</summary>
    public static MetadataReference NamedReferenceOf(string assemblyName, params string[] sources) => ReferenceImage(assemblyName, metadataOnly: true, sources);

    /// <summary>A complete assembly image, as a built library on disk would be.</summary>
    public static MetadataReference BuiltLibraryOf(string assemblyName, params string[] sources) => ReferenceImage(assemblyName, metadataOnly: false, sources);

    private static MetadataReference ReferenceImage(string assemblyName, bool metadataOnly, string[] sources)
    {
        var output = RunAs(assemblyName, [], sources).Output;
        using var stream = new MemoryStream();
        var result = output.Emit(stream, options: new EmitOptions(metadataOnly: metadataOnly, includePrivateMembers: !metadataOnly));
        if (!result.Success)
            throw new InvalidOperationException("Reference image failed: " + string.Join("; ", result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
        return MetadataReference.CreateFromImage(stream.ToArray());
    }
}

/// <summary>An additional file held in memory: the registry file of the id-registry tests, or any other text.</summary>
internal sealed class InMemoryAdditionalText(string path, string text) : AdditionalText
{
    public override string Path { get; } = path;

    public override SourceText? GetText(CancellationToken cancellationToken) => SourceText.From(text, Encoding.UTF8);
}

/// <summary>The compiler options of one test run: the MSBuild properties the generator reads, as <c>build_property.</c> keys.</summary>
internal sealed class TestAnalyzerOptions(IReadOnlyDictionary<string, string> global) : AnalyzerConfigOptionsProvider
{
    private readonly TestConfigOptions options = new(global);

    public override AnalyzerConfigOptions GlobalOptions => options;

    // Only the global options carry MSBuild properties; the per-file ones are never asked for a property.
    public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => options;

    public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => options;

    private sealed class TestConfigOptions(IReadOnlyDictionary<string, string> values) : AnalyzerConfigOptions
    {
        public override bool TryGetValue(string key, out string value)
        {
            if (values.TryGetValue(key, out var read))
            {
                value = read;
                return true;
            }
            value = string.Empty;
            return false;
        }
    }
}
