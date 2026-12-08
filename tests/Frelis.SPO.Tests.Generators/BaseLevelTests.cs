using Xunit;

namespace Frelis.SPO.Tests.Generators;

/// <summary>The three base classes and the generator's walk over the base chain (D-110, P1.F3.1).</summary>
public sealed class BaseLevelTests
{
    private const string Usings = "using Frelis.SPO.Abstractions.Metadata;\nusing Frelis.SPO.Abstractions.Entities;\n";
    private const string Id1 = "3f2504e0-4f89-11d3-9a0c-0305e82c3401";
    private const string Id2 = "3f2504e0-4f89-11d3-9a0c-0305e82c3402";
    private const string PropertyMetadata = "new global::Frelis.SPO.Abstractions.Metadata.PropertyMetadata(";

    private static string Entity(string baseClass, string body = "[SpoField(1)] public string Name { get; set; } = \"\";") =>
        Usings + $"[SpoEntity(\"{Id1}\")] public partial class Item : {baseClass} {{ {body} }}";

    // ---- D-125: what FrankenSPO fills has no public setter ----

    private static string[] SetterErrors(string baseClass, string statement)
    {
        var source = Entity(baseClass, "[SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = null!; public void Import(Item other) { " + InsideTheEntity + " }")
            + "\npublic static class Outside { public static void Touch(Item item) { " + statement + " } }";
        return [.. GeneratorHarness.Run(source).CompilationErrors.Select(d => d.Id)];
    }

    // Inside the class the same assignments compile: they stand for an application's own import method.
    private const string InsideTheEntity = "other.Name = \"x\";";

    [Theory]
    [InlineData("SPOObject<string>", "item.Id = \"A\";")]
    [InlineData("SPOObject<int>", "item.Id = 5;")]
    [InlineData("SPOObject<long>", "item.Id = 5L;")]
    [InlineData("SPOObject<System.Guid>", "item.Id = System.Guid.NewGuid();")]
    [InlineData("SPOBaseObject", "item.Id = System.Guid.NewGuid();")]
    [InlineData("SPOBaseObject", "var created = new Item { Id = System.Guid.NewGuid() };")]
    [InlineData("SPOBaseObject", "item.CreatedAt = System.DateTime.UtcNow;")]
    [InlineData("SPOBaseObject", "item.ModifiedAt = System.DateTime.UtcNow;")]
    [InlineData("SPOBaseObject", "item.CreatedBy = \"me\";")]
    [InlineData("SPOBaseObject", "item.ModifiedBy = \"me\";")]
    [InlineData("SPOBaseObject", "item.IsDeleted = true;")]
    [InlineData("SPOBaseObject", "item.DeletedAt = null;")]
    [InlineData("SPOBaseObject", "item.DeletedBy = \"me\";")]
    [InlineData("SPOBaseObject", "item.Version = 7;")]
    [InlineData("SPOObject<string>", "item.Version++;")]
    public void IdAndSystemFieldsOfAFullLevelEntityCannotBeAssignedFromOutsideTheEntity(string baseClass, string statement) =>
        // CS0272: the set accessor is inaccessible.
        Assert.Equal(["CS0272"], SetterErrors(baseClass, statement));

    [Theory]
    [InlineData("SPOLiteObject<string>", "item.Id = \"A\";")]
    [InlineData("SPOLiteObject<int>", "item.Id = 5;")]
    [InlineData("SPOLiteObject<long>", "item.Id = 5L;")]
    [InlineData("SPOLiteObject<System.Guid>", "item.Id = System.Guid.NewGuid();")]
    [InlineData("SPOLiteObject<string>", "var created = new Item { Id = \"A\" };")]
    [InlineData("SPOBaseObject", "item.Name = \"still public\";")]
    [InlineData("SPOBaseObject", "var read = (item.Id, item.CreatedAt, item.Version, item.IsDeleted);")]
    public void TheIdOfALiteLevelEntityAndEveryOtherPropertyStayPublic(string baseClass, string statement) =>
        Assert.Empty(SetterErrors(baseClass, statement));

    [Fact]
    public void TheEntitysOwnCodeMaySetItsIdAndSystemFields()
    {
        var source = Entity("SPOObject<string>",
            "[SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = null!; " +
            "public void Import(string id, System.DateTime created, long version) { Id = id; CreatedAt = created; ModifiedAt = created; Version = version; IsDeleted = false; }");

        Assert.Empty(GeneratorHarness.Run(source).CompilationErrors);
    }

    [Theory]
    [InlineData("SPOLiteObject<System.Guid>", "global::System.Guid")]
    [InlineData("SPOLiteObject<string>", "string")]
    [InlineData("SPOLiteObject<int>", "int")]
    [InlineData("SPOLiteObject<long>", "long")]
    public void ALiteLevelEntityGetsIdOfItsKeyTypeAndNoSystemFields(string baseClass, string keyType)
    {
        var run = GeneratorHarness.Run(Entity(baseClass));

        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
        var code = run.GeneratedTrees.Single().ToString();
        Assert.Contains(PropertyMetadata + $"1000001, \"Id\", typeof({keyType}), false", code);
        Assert.DoesNotContain("\"CreatedAt\"", code);
        Assert.DoesNotContain("\"Version\"", code);
        Assert.Contains("\"Name\"", code);
    }

    [Theory]
    [InlineData("SPOObject<System.Guid>", "global::System.Guid")]
    [InlineData("SPOObject<string>", "string")]
    [InlineData("SPOObject<int>", "int")]
    [InlineData("SPOObject<long>", "long")]
    [InlineData("SPOBaseObject", "global::System.Guid")]
    public void AFullLevelEntityGetsIdOfItsKeyTypeAndEverySystemField(string baseClass, string keyType)
    {
        var run = GeneratorHarness.Run(Entity(baseClass));

        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
        var code = run.GeneratedTrees.Single().ToString();
        Assert.Contains(PropertyMetadata + $"1000001, \"Id\", typeof({keyType}), false", code);
        foreach (var (number, name) in new[] { (1000002, "CreatedAt"), (1000003, "ModifiedAt"), (1000004, "IsDeleted"), (1000005, "DeletedAt"), (1000006, "Version") })
            Assert.Contains(PropertyMetadata + $"{number}, \"{name}\"", code);
    }

    [Fact]
    public void SPOObjectOfGuidAsDirectBaseGeneratesTheSameMetadataAsSPOBaseObject()
    {
        var viaBase = GeneratorHarness.Run(Entity("SPOBaseObject")).GeneratedTrees.Single().ToString();
        var viaGeneric = GeneratorHarness.Run(Entity("SPOObject<System.Guid>")).GeneratedTrees.Single().ToString();

        Assert.Equal(viaBase, viaGeneric);
    }

    [Fact]
    public void TheBaseFieldsComeFirstInFieldNumberOrderThenTheOwnFields()
    {
        var code = GeneratorHarness.Run(Entity("SPOObject<string>")).GeneratedTrees.Single().ToString();

        var order = new[] { "\"Id\"", "\"CreatedAt\"", "\"ModifiedAt\"", "\"IsDeleted\"", "\"DeletedAt\"", "\"Version\"", "\"Name\"" }
            .Select(name => code.IndexOf(name, StringComparison.Ordinal)).ToList();
        Assert.DoesNotContain(-1, order);
        Assert.Equal(order.OrderBy(i => i), order);
    }

    [Theory]
    [InlineData("object")]
    [InlineData("SPOLiteObject")] // the non-generic root (its constructor is internal, so C# refuses it as well)
    [InlineData("System.Exception")] // another base, outside the framework
    public void AnEntityNotOnAFrameworkLevelIsReported(string baseClass)
    {
        var run = GeneratorHarness.Run(Entity(baseClass));

        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("SPO0010", diagnostic.Id);
        Assert.Contains("'Item'", diagnostic.GetMessage());
        Assert.Contains($"{baseClass}'", diagnostic.GetMessage()); // the root is shown with its namespace
        Assert.Empty(run.GeneratedTrees);
    }

    [Fact]
    public void AnEntityOnAPersistentParentNeedsItsMappingMode()
    {
        // D-84: a persistent parent is allowed; the derived class must say where its fields are stored (SPO0078).
        var run = GeneratorHarness.Run(Usings + $@"
[SpoEntity(""{Id1}"")] public partial class Parent : SPOObject<string> {{ }}
[SpoEntity(""{Id2}"")] public partial class Child : Parent {{ }}");

        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("SPO0078", diagnostic.Id);
        Assert.Contains("'Child'", diagnostic.GetMessage());
        Assert.Contains("'Parent'", diagnostic.GetMessage());
        Assert.Single(run.GeneratedTrees); // Parent only
    }

    [Fact]
    public void AnEntityOnAClassBetweenItAndALevelIsReported()
    {
        var run = GeneratorHarness.Run(Usings + $@"
public abstract class Middle : SPOBaseObject {{ }}
[SpoEntity(""{Id1}"")] public partial class Item : Middle {{ }}");

        Assert.Equal(["SPO0010"], run.GeneratorDiagnosticIds);
    }

    [Fact]
    public void TheUnsupportedBaseClassMessageNamesTheThreeLevels()
    {
        var message = Assert.Single(GeneratorHarness.Run(Entity("object")).GeneratorDiagnostics).GetMessage();

        Assert.Contains("SPOLiteObject<TKey>", message);
        Assert.Contains("SPOObject<TKey>", message);
        Assert.Contains("SPOBaseObject", message);
    }

    [Theory]
    [InlineData("SPOObject<decimal>", "decimal")]
    [InlineData("SPOObject<string?>", "string?")]
    [InlineData("SPOObject<int?>", "int?")]
    [InlineData("SPOObject<long?>", "long?")]
    [InlineData("SPOObject<System.Guid?>", "System.Guid?")]
    [InlineData("SPOLiteObject<double>", "double")]
    [InlineData("SPOLiteObject<System.DateTime>", "System.DateTime")]
    public void AKeyTypeThatIsNotANonNullableGuidStringIntOrLongIsReported(string baseClass, string shown)
    {
        var run = GeneratorHarness.Run(Entity(baseClass));

        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("SPO0017", diagnostic.Id);
        Assert.Contains($"'{shown}'", diagnostic.GetMessage());
        Assert.Contains("'Item'", diagnostic.GetMessage());
        Assert.Empty(run.GeneratedTrees);
    }

    [Theory]
    [InlineData("SPOObject<string>", "public int Id { get; set; }")] // Id is two levels up, on SPOLiteObject<TKey>
    [InlineData("SPOObject<int>", "public new long Version { get; set; }")]
    [InlineData("SPOLiteObject<long>", "public void Id() { }")]
    public void AMemberHidingAFieldAnywhereInTheChainIsReported(string baseClass, string member)
    {
        var run = GeneratorHarness.Run(Entity(baseClass, member));

        Assert.Equal(["SPO0013"], run.GeneratorDiagnosticIds);
    }

    [Theory]
    [InlineData("SPOLiteObject<string>")]
    [InlineData("SPOObject<long>")]
    public void OwnFieldNumbersFromOneMillionUpStayReservedOnEveryLevel(string baseClass)
    {
        var run = GeneratorHarness.Run(Entity(baseClass, "[SpoField(1000100)] public string Code { get; set; } = \"\";"));

        Assert.Equal(["SPO0011"], run.GeneratorDiagnosticIds);
    }

    [Theory]
    [InlineData("SPOObject<string>", "string?")]
    [InlineData("SPOObject<string>", "string")]
    [InlineData("SPOObject<int>", "int?")]
    [InlineData("SPOObject<long>", "long")]
    [InlineData("SPOLiteObject<int>", "int?")]
    [InlineData("SPOBaseObject", "System.Guid?")]
    [InlineData("SPOObject<System.Guid>", "System.Guid")]
    public void AReferenceTakesTheKeyTypeFromTheTargetsBaseClassAndStoresThatKey(string targetBase, string foreignKeyType)
    {
        var run = GeneratorHarness.Run(Usings + $@"
[SpoEntity(""{Id1}"")] public partial class Country : {targetBase} {{ }}
[SpoEntity(""{Id2}"")] public partial class City : SPOBaseObject
{{
    [SpoField(1), SpoAssociation(""City-Country"")] public partial Country{(foreignKeyType.EndsWith('?') ? "?" : string.Empty)} Country {{ get; set; }}
    [SpoKeyOf(nameof(Country))] public partial {foreignKeyType} CountryId {{ get; }}
}}");

        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
        var city = run.GeneratedTrees.Single(t => t.ToString().Contains("partial class City")).ToString();
        var keyType = foreignKeyType.TrimEnd('?').Replace("System.Guid", "global::System.Guid");
        Assert.Contains($"SpoReference<global::Country, {keyType}> __spoRef_Country", city);
        Assert.Contains("SpoSetReference(12, nameof(Country), ref __spoRef_Country, value, \"City-Country\")", city);
        Assert.Contains("__spoRef_Country.Key", city); // the row writer writes the target's Id
    }

    [Theory]
    [InlineData("SPOObject<string>", "System.Guid?", "string")]
    [InlineData("SPOObject<int>", "long?", "int")]
    [InlineData("SPOObject<long>", "int?", "long")]
    [InlineData("SPOBaseObject", "string?", "System.Guid")]
    public void AKeyPropertyOfAnotherTypeThanTheTargetsKeyIsReported(string targetBase, string foreignKeyType, string keyType)
    {
        var run = GeneratorHarness.Run(Usings + $@"
[SpoEntity(""{Id1}"")] public partial class Country : {targetBase} {{ }}
[SpoEntity(""{Id2}"")] public partial class City : SPOBaseObject
{{
    [SpoField(1), SpoAssociation(""City-Country"")] public partial Country? Country {{ get; set; }}
    [SpoKeyOf(nameof(Country))] public partial {foreignKeyType} CountryId {{ get; }}
}}");

        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("SPO0050", diagnostic.Id);
        Assert.Contains("'CountryId'", diagnostic.GetMessage());
        Assert.NotEqual(keyType, foreignKeyType.TrimEnd('?'));
    }

    [Fact]
    public void ACollectionOnANonGuidParentPairsWithAReferenceThatStoresTheParentsKeyType()
    {
        var source = (string fk) => Usings + $@"
[SpoEntity(""{Id1}"")] public partial class Rank : SPOObject<int>
{{
    [SpoAssociation(""Member-Rank"")] public partial SpoCollection<Member> Members {{ get; }}
}}
[SpoEntity(""{Id2}"")] public partial class Member : SPOLiteObject<long>
{{
    [SpoField(1), SpoAssociation(""Member-Rank"")] public partial Rank? Rank {{ get; set; }}
    [SpoKeyOf(nameof(Rank))] public partial {fk} RankId {{ get; }}
}}";

        var valid = GeneratorHarness.Run(source("int?"));
        Assert.Empty(valid.GeneratorDiagnostics);
        Assert.Empty(valid.CompilationErrors);
        Assert.Contains("SpoReference<global::Rank, int> __spoRef_Rank", valid.GeneratedTrees.Single(t => t.ToString().Contains("partial class Member")).ToString());

        // The child's own key type (long) is not the type of the key its reference stores (int).
        Assert.Equal(["SPO0050"], GeneratorHarness.Run(source("long?")).GeneratorDiagnosticIds);
    }

    [Fact]
    public void ATargetWithAnUnsupportedKeyTypeIsNotAnAssociationTarget()
    {
        var run = GeneratorHarness.Run(Usings + $@"
[SpoEntity(""{Id1}"")] public partial class Country : SPOObject<decimal> {{ }}
[SpoEntity(""{Id2}"")] public partial class City : SPOBaseObject
{{
    [SpoField(1), SpoAssociation(""City-Country"")] public partial Country? Country {{ get; set; }}
}}");

        Assert.Equal(["SPO0017", "SPO0053"], run.GeneratorDiagnosticIds.Order());
    }
}
