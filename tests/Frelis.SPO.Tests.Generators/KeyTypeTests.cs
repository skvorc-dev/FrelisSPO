using Xunit;

namespace Frelis.SPO.Tests.Generators;

public sealed class KeyTypeTests
{
    private const string Usings = "using Frelis.SPO.Abstractions.Metadata;\n";
    private const string Id1 = "3f2504e0-4f89-11d3-9a0c-0305e82c3301";
    private const string Id2 = "3f2504e0-4f89-11d3-9a0c-0305e82c3302";

    [Theory]
    [InlineData("string")]
    [InlineData("int")]
    [InlineData("long")]
    [InlineData("System.Guid")]
    public void AnEntityMayHaveAKeyOfTheSupportedTypes(string type)
    {
        var run = GeneratorHarness.Run(Usings + $"[SpoEntity(\"{Id1}\")] public partial class Setting : Frelis.SPO.Abstractions.Entities.SPOLiteObject<{type}> {{ [SpoField(1)] public string Value {{ get; set; }} = \"\"; }}");

        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
        Assert.Contains("\"Id\"", run.GeneratedTrees.Single().ToString());
    }

    [Theory]
    [InlineData("string", "string?")]
    [InlineData("int", "int?")]
    [InlineData("long", "long?")]
    public void AReferenceToAnEntityWithThatKeyTypeStoresAKeyOfThatType(string keyType, string foreignKeyType)
    {
        var run = GeneratorHarness.Run(Usings + $@"
[SpoEntity(""{Id1}"")] public partial class Setting : Frelis.SPO.Abstractions.Entities.SPOLiteObject<{keyType}> {{ }}
[SpoEntity(""{Id2}"")] public partial class Usage : Frelis.SPO.Abstractions.Entities.SPOBaseObject
{{
    [SpoField(1), SpoAssociation(""Usage-Setting"")] public partial Setting? Setting {{ get; set; }}
    [SpoKeyOf(nameof(Setting))] public partial {foreignKeyType} SettingKey {{ get; }}
}}");

        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
        var usage = run.GeneratedTrees.Select(t => t.ToString()).First(t => t.Contains("partial class Usage"));
        Assert.Contains($"SpoReference<global::Setting, {keyType}> __spoRef_Setting", usage);
        Assert.Contains($"__spoRef_Setting.HasKey ? __spoRef_Setting.Key : ({keyType}?)null", usage); // the key property reads the stored key
    }

    [Fact]
    public void AKeyPropertyOfAnotherTypeThanTheTargetKeyIsReported()
    {
        var run = GeneratorHarness.Run(Usings + $@"
[SpoEntity(""{Id1}"")] public partial class Setting : Frelis.SPO.Abstractions.Entities.SPOLiteObject<string> {{ }}
[SpoEntity(""{Id2}"")] public partial class Usage : Frelis.SPO.Abstractions.Entities.SPOBaseObject
{{
    [SpoField(1), SpoAssociation(""Usage-Setting"")] public partial Setting? Setting {{ get; set; }}
    [SpoKeyOf(nameof(Setting))] public partial System.Guid? SettingKey {{ get; }}
}}");

        var diagnostic = Assert.Single(run.GeneratorDiagnostics, d => d.Id == "SPO0050");
        Assert.Contains("'SettingKey'", diagnostic.GetMessage());
        Assert.Contains("'Setting'", diagnostic.GetMessage());
    }

    [Fact]
    public void ACollectionOnAStringKeyedOwnerPairsWithAReferenceThatStoresAString()
    {
        var run = GeneratorHarness.Run(Usings + $@"
[SpoEntity(""{Id1}"")] public partial class Setting : Frelis.SPO.Abstractions.Entities.SPOLiteObject<string> {{ [SpoAssociation(""Item-Setting"")] public partial Frelis.SPO.Abstractions.Entities.SpoCollection<Item> Items {{ get; }} }}
[SpoEntity(""{Id2}"")] public partial class Item : Frelis.SPO.Abstractions.Entities.SPOBaseObject {{ [SpoField(1), SpoAssociation(""Item-Setting"")] public partial Setting Setting {{ get; set; }} }}");
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
        var item = run.GeneratedTrees.Select(t => t.ToString()).First(t => t.Contains("partial class Item"));
        Assert.Contains("typeof(string), false", item); // a required reference to a string-keyed entity: a NOT NULL text column
        Assert.Contains("reader.GetString(12)", item);
    }
}
