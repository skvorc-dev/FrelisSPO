using Xunit;

namespace Frelis.SPO.Tests.Generators;

/// <summary>The key of a base-class entity is always its Id, typed by TKey (D-110).</summary>
public sealed class BaseKeyTests
{
    private const string Usings = "using Frelis.SPO.Abstractions.Metadata;\nusing Frelis.SPO.Abstractions.Entities;\n";
    private const string Id1 = "3f2504e0-4f89-11d3-9a0c-0305e82c3301";
    private const string Id2 = "3f2504e0-4f89-11d3-9a0c-0305e82c3302";
    private const string PropertyMetadata = "new global::Frelis.SPO.Abstractions.Metadata.PropertyMetadata(";

    [Theory]
    [InlineData("string")]
    [InlineData("int")]
    [InlineData("long")]
    public void AnSPOObjectIsKeyedByItsIdOfTheTypeArgument(string type)
    {
        var run = GeneratorHarness.Run(Usings + $"[SpoEntity(\"{Id1}\")] public partial class Country : SPOObject<{type}> {{ [SpoField(1)] public string Name {{ get; set; }} = \"\"; }}");

        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
        var code = run.GeneratedTrees.Single().ToString();
        Assert.Contains(PropertyMetadata + $"1000001, \"Id\", typeof({type}), false", code);
        Assert.Contains("\"Name\"", code);
    }

    [Theory]
    [InlineData("SPOObject<double>")]
    [InlineData("SPOObject<string?>")]
    [InlineData("SPOObject<int?>")]
    [InlineData("SPOObject<byte[]>")]
    public void AnSPOObjectKeyTypeThatIsNotGuidStringIntOrLongIsReported(string baseClass)
    {
        var run = GeneratorHarness.Run(Usings + $"[SpoEntity(\"{Id1}\")] public partial class Country : {baseClass} {{ [SpoField(1)] public string Name {{ get; set; }} = \"\"; }}");

        Assert.Equal(["SPO0017"], run.GeneratorDiagnosticIds);
    }

    [Theory]
    [InlineData("string", "string?")]
    [InlineData("int", "int?")]
    [InlineData("long", "long?")]
    public void AReferenceToAnSPOObjectUsesItsKeyType(string keyType, string foreignKeyType)
    {
        var run = GeneratorHarness.Run(Usings + $@"
[SpoEntity(""{Id1}"")] public partial class Country : SPOObject<{keyType}> {{ [SpoField(1)] public string Name {{ get; set; }} = """"; }}
[SpoEntity(""{Id2}"")] public partial class City : SPOBaseObject
{{
    [SpoField(1), SpoAssociation(""City-Country"")] public partial Country? Country {{ get; set; }}
    [SpoKeyOf(nameof(Country))] public partial {foreignKeyType} CountryId {{ get; }}
}}");

        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
        var city = run.GeneratedTrees.Single(t => t.ToString().Contains("partial class City")).ToString();
        Assert.Contains($"SpoReference<global::Country, {keyType}> __spoRef_Country", city);
        Assert.Contains($"typeof({keyType}), true", city); // the reference's column stores the target's key type
    }

    [Fact]
    public void AGuidKeyPropertyForAStringKeyedSPOObjectIsReported()
    {
        var run = GeneratorHarness.Run(Usings + $@"
[SpoEntity(""{Id1}"")] public partial class Country : SPOObject<string> {{ [SpoField(1)] public string Name {{ get; set; }} = """"; }}
[SpoEntity(""{Id2}"")] public partial class City : SPOBaseObject
{{
    [SpoField(1), SpoAssociation(""City-Country"")] public partial Country? Country {{ get; set; }}
    [SpoKeyOf(nameof(Country))] public partial System.Guid? CountryId {{ get; }}
}}");

        Assert.Equal(["SPO0050"], run.GeneratorDiagnosticIds);
    }
}
