using Xunit;

namespace Frelis.SPO.Tests.Generators;

/// <summary>The module initializer that registers referenced provider factories (card P1.F9.2).</summary>
public sealed class ProviderRegistryGenerationTests
{
    private const string FileName = "SpoProviderFactories.g.cs";

    // Stands in for Core in these compilations: the generator emits only where the registry type exists.
    private const string CoreStub = """
        namespace Frelis.SPO.Core.Model
        {
            public static class SpoProviderRegistry
            {
                public static void Register(Frelis.SPO.Abstractions.Providers.ISpoProviderFactory factory) { }
            }
        }
        """;

    private static string Provider(string ns, string key, string accessibility = "public", string constructor = "") => $$"""
        using Frelis.SPO.Abstractions.Providers;
        [assembly: SpoProviderFactory(typeof({{ns}}.Factory))]
        namespace {{ns}};
        {{accessibility}} sealed class Factory : ISpoProviderFactory
        {
            {{constructor}}
            public string Key => "{{key}}";
            public ISpoProvider Create(SpoProviderSettings settings) => throw new System.NotSupportedException();
        }
        """;

    private static string? Emitted(GeneratorRun run) =>
        run.AllGeneratedTrees.SingleOrDefault(t => t.FilePath.EndsWith(FileName, StringComparison.Ordinal))?.GetText().ToString();

    [Fact]
    public void AReferencedProviderIsRegisteredByAModuleInitializer()
    {
        var provider = GeneratorHarness.NamedReferenceOf("Acme.Provider", Provider("Acme", "acme"));

        var run = GeneratorHarness.RunAs("App", [provider], CoreStub);

        var source = Emitted(run);
        Assert.NotNull(source);
        Assert.Contains("[global::System.Runtime.CompilerServices.ModuleInitializer]", source, StringComparison.Ordinal);
        Assert.Contains("global::Frelis.SPO.Core.Model.SpoProviderRegistry.Register(new global::Acme.Factory());", source, StringComparison.Ordinal);
        Assert.Empty(run.CompilationErrors);
    }

    [Fact]
    public void EachReferencedProviderIsRegisteredOnceInKeyIndependentOrder()
    {
        var zeta = GeneratorHarness.NamedReferenceOf("Zeta.Provider", Provider("Zeta", "zeta"));
        var alpha = GeneratorHarness.NamedReferenceOf("Alpha.Provider", Provider("Alpha", "alpha"));

        var source = Emitted(GeneratorHarness.RunAs("App", [zeta, alpha], CoreStub))!;

        Assert.Equal(1, Count(source, "new global::Alpha.Factory()"));
        Assert.Equal(1, Count(source, "new global::Zeta.Factory()"));
        Assert.True(source.IndexOf("Alpha.Factory", StringComparison.Ordinal) < source.IndexOf("Zeta.Factory", StringComparison.Ordinal));
    }

    [Fact]
    public void NoProviderReferencedEmitsNoInitializer()
    {
        Assert.Null(Emitted(GeneratorHarness.RunAs("App", [], CoreStub)));
    }

    [Fact]
    public void WithoutCoreNothingIsEmitted()
    {
        var provider = GeneratorHarness.NamedReferenceOf("Acme.Provider", Provider("Acme", "acme"));

        Assert.Null(Emitted(GeneratorHarness.RunAs("App", [provider], "public class Program { }")));
    }

    [Theory]
    [InlineData("internal", "")]
    [InlineData("public", "private Factory() { }")]
    public void AFactoryTheAppCannotCreateIsSkipped(string accessibility, string constructor)
    {
        var provider = GeneratorHarness.NamedReferenceOf("Acme.Provider", Provider("Acme", "acme", accessibility, constructor));

        var run = GeneratorHarness.RunAs("App", [provider], CoreStub);

        Assert.Null(Emitted(run));
        Assert.Empty(run.CompilationErrors);
    }

    private static int Count(string text, string part)
    {
        var count = 0;
        for (var i = text.IndexOf(part, StringComparison.Ordinal); i >= 0; i = text.IndexOf(part, i + part.Length, StringComparison.Ordinal))
            count++;
        return count;
    }
}
