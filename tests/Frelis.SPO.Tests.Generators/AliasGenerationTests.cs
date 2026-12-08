using System.ComponentModel;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Generators;
using Xunit;

namespace Frelis.SPO.Tests.Generators;

/// <summary>
/// Alias properties (card P1.F5e.2a, D-83): the generator writes each <c>[SpoAlias]</c> body again as a lambda literal over the entity, so the
/// compiler builds the expression tree, and names the aliases of each input so <c>PropertyChanged</c> reaches them.
/// </summary>
public sealed class AliasGenerationTests
{
    private const string Id1 = "3f2504e0-4f89-11d3-9a0c-0305e82c3601";

    // The enum lives in a namespace the generated file does not import, so a short name copied from the source would not compile there.
    private static string Source(string aliases, string modifiers = "public sealed partial") => $$"""
        using Frelis.SPO.Abstractions.Entities;
        using Frelis.SPO.Abstractions.Metadata;
        using Shop.Kinds;
        namespace Shop.Kinds { public enum OrderStatus { Open, Paid, Cancelled } }
        namespace Shop.Model
        {
            [SpoEntity("{{Id1}}")]
            {{modifiers}} class Order : SPOLiteObject<int>
            {
                public const int Limit = 100;
                [SpoField(1)] public OrderStatus Status { get => field; set => SetPropertyValue(nameof(Status), ref field, value); }
                [SpoField(2)] public System.DateTime? Due { get => field; set => SetPropertyValue(nameof(Due), ref field, value); }
                [SpoField(3)] public int Quantity { get => field; set => SetPropertyValue(nameof(Quantity), ref field, value); }
                [SpoField(4)] public int Reserved { get => field; set => SetPropertyValue(nameof(Reserved), ref field, value); }
                [SpoField(5)] public bool IsActive { get => field; set => SetPropertyValue(nameof(IsActive), ref field, value); }
                [SpoField(6)] public string? Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); }
                [SpoField(7)] public decimal Total { get => field; set => SetPropertyValue(nameof(Total), ref field, value); }
                {{aliases}}
            }
            public static class Probe { public static EntityMetadata Get() => Order.SpoMetadata; }
        }
        """;

    private const string Aliases = """
        [SpoAlias] public bool IsOpen => Status == OrderStatus.Open;
        [SpoAlias] public bool IsNotCancelled => Status != Shop.Kinds.OrderStatus.Cancelled;
        [SpoAlias] public bool IsOverdue => Status == OrderStatus.Open && Due != null;
        [SpoAlias] public bool IsShort => Reserved < Quantity;
        [SpoAlias] public bool IsLive => IsActive;
        [SpoAlias] public bool IsIdle => !IsActive;
        [SpoAlias] public bool IsBig => (Quantity > Limit || Total >= 1000.5m) && !(Note == null);
        [SpoAlias] public bool IsNegative => this.Quantity <= -1;
        """;

    private static (Assembly Assembly, EntityMetadata Metadata) Load(string source)
    {
        var run = GeneratorHarness.Run(source);
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
        Assert.Empty(run.Output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Warning));
        using var stream = new MemoryStream();
        var emit = run.Output.Emit(stream);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));
        var assembly = Assembly.Load(stream.ToArray());
        return (assembly, assembly.GetType("Shop.Model.Probe")!.GetMethod("Get")!.CreateDelegate<Func<EntityMetadata>>()());
    }

    private static string Generated(string source) => string.Concat(GeneratorHarness.Run(source).GeneratedTrees.Select(t => t.ToString()));

    [Fact]
    public void TheMetadataListsEachAliasWithItsInputsInOrderOfFirstUse()
    {
        var aliases = Load(Source(Aliases)).Metadata.Aliases;

        Assert.Equal(["IsOpen", "IsNotCancelled", "IsOverdue", "IsShort", "IsLive", "IsIdle", "IsBig", "IsNegative"], aliases.Select(a => a.Name));
        Assert.All(aliases, a => Assert.Equal(typeof(bool), a.Type));
        var inputs = aliases.ToDictionary(a => a.Name, a => a.Inputs);
        Assert.Equal(["Status"], inputs["IsOpen"]);
        Assert.Equal(["Status", "Due"], inputs["IsOverdue"]);
        Assert.Equal(["Reserved", "Quantity"], inputs["IsShort"]);
        Assert.Equal(["IsActive"], inputs["IsIdle"]);
        Assert.Equal(["Quantity", "Total", "Note"], inputs["IsBig"]);
        Assert.Equal(["Quantity"], inputs["IsNegative"]);
    }

    [Fact]
    public void EachTreeIsALambdaOverTheEntityThatAgreesWithTheBodyInMemory()
    {
        var (assembly, metadata) = Load(Source(Aliases));
        var type = assembly.GetType("Shop.Model.Order")!;
        var status = assembly.GetType("Shop.Kinds.OrderStatus")!;
        var rows = new (object Status, DateTime? Due, int Quantity, int Reserved, bool IsActive, string? Note, decimal Total)[]
        {
            (Enum.ToObject(status, 0), null, 0, 0, false, null, 0m),
            (Enum.ToObject(status, 0), new DateTime(2026, 1, 1), 101, 5, true, "x", 0m),
            (Enum.ToObject(status, 1), null, -1, 0, true, "", 1000.5m),
            (Enum.ToObject(status, 2), new DateTime(2026, 1, 1), 5, 7, false, "y", 1000.4m),
        };
        foreach (var alias in metadata.Aliases)
        {
            var tree = alias.Create();
            Assert.Equal(typeof(bool), tree.ReturnType);
            Assert.Equal(type, Assert.Single(tree.Parameters).Type);
            var compiled = tree.Compile();
            foreach (var row in rows)
            {
                var order = Activator.CreateInstance(type)!;
                type.GetProperty("Status")!.SetValue(order, row.Status);
                type.GetProperty("Due")!.SetValue(order, row.Due);
                type.GetProperty("Quantity")!.SetValue(order, row.Quantity);
                type.GetProperty("Reserved")!.SetValue(order, row.Reserved);
                type.GetProperty("IsActive")!.SetValue(order, row.IsActive);
                type.GetProperty("Note")!.SetValue(order, row.Note);
                type.GetProperty("Total")!.SetValue(order, row.Total);
                Assert.Equal(type.GetProperty(alias.Name)!.GetValue(order), compiled.DynamicInvoke(order));
            }
        }
    }

    [Fact]
    public void TheEmittedFactoryRewritesInputsOverTheParameterAndQualifiesConstants()
    {
        var generated = Generated(Source(Aliases));

        Assert.Contains("new global::Frelis.SPO.Abstractions.Metadata.AliasMetadata(\"IsShort\", typeof(bool), new string[] { \"Reserved\", \"Quantity\" }, "
            + "static () => (global::System.Linq.Expressions.Expression<global::System.Func<Order, bool>>)(__x => __x.Reserved < __x.Quantity)),", generated, StringComparison.Ordinal);
        Assert.Contains("(__x => __x.Status == global::Shop.Kinds.OrderStatus.Open)", generated, StringComparison.Ordinal);
        Assert.Contains("(__x => __x.Status != global::Shop.Kinds.OrderStatus.Cancelled)", generated, StringComparison.Ordinal);
        Assert.Contains("(__x => __x.Status == global::Shop.Kinds.OrderStatus.Open && __x.Due != null)", generated, StringComparison.Ordinal);
        Assert.Contains("(__x => __x.IsActive)", generated, StringComparison.Ordinal);
        Assert.Contains("(__x => !__x.IsActive)", generated, StringComparison.Ordinal);
        Assert.Contains("(__x => (__x.Quantity > global::Shop.Model.Order.Limit || __x.Total >= 1000.5m) && !(__x.Note == null))", generated, StringComparison.Ordinal);
        Assert.Contains("(__x => __x.Quantity <= -1)", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("SpoAliasAttribute", generated, StringComparison.Ordinal);
    }

    [Fact]
    public void TheOverrideNamesTheAliasesOfEachInputAndSharesEqualLists()
    {
        var generated = Generated(Source(Aliases));

        Assert.Contains("protected override string[]? SpoAliasesOf(string propertyName) => propertyName switch", generated, StringComparison.Ordinal);
        Assert.Contains("\"Total\" or \"Note\" => __SpoAliasesOf", generated, StringComparison.Ordinal);
        Assert.Contains("new string[] { \"IsOpen\", \"IsNotCancelled\", \"IsOverdue\" };", generated, StringComparison.Ordinal);
        Assert.Contains("new string[] { \"IsShort\", \"IsBig\", \"IsNegative\" };", generated, StringComparison.Ordinal);
        Assert.Contains("_ => base.SpoAliasesOf(propertyName),", generated, StringComparison.Ordinal);
    }

    [Fact]
    public void AChangedInputRaisesPropertyChangedForItsAliasesOnly()
    {
        var (assembly, _) = Load(Source(Aliases));
        var type = assembly.GetType("Shop.Model.Order")!;
        var order = (INotifyPropertyChanged)Activator.CreateInstance(type)!;
        var raised = new List<string?>();
        order.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        type.GetProperty("Quantity")!.SetValue(order, 3);
        Assert.Equal(["Quantity", "IsShort", "IsBig", "IsNegative"], raised);

        raised.Clear();
        type.GetProperty("Note")!.SetValue(order, "n");
        Assert.Equal(["Note", "IsBig"], raised);

        raised.Clear();
        type.GetProperty("Due")!.SetValue(order, new DateTime(2026, 1, 1));
        Assert.Equal(["Due", "IsOverdue"], raised);
    }

    [Fact]
    public void AClassThatIsNotSealedCompilesWithTheSameMembers()
    {
        var (_, metadata) = Load(Source("[SpoAlias] public bool IsOpen => Status == OrderStatus.Open;", "public partial"));

        Assert.Equal("IsOpen", Assert.Single(metadata.Aliases).Name);
    }

    [Fact]
    public void AClassWithoutAliasesHasNoAliasesAndNoOverride()
    {
        var generated = Generated(Source(string.Empty));

        Assert.Empty(Load(Source(string.Empty)).Metadata.Aliases);
        Assert.DoesNotContain("SpoAliasesOf", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("Aliases =", generated, StringComparison.Ordinal);
    }

    [Fact]
    public void AnAliasInAnotherFileOfThePartialClassIsReadWithThatFilesSemanticModel()
    {
        var other = """
            namespace Shop.Model
            {
                partial class Order
                {
                    [Frelis.SPO.Abstractions.Metadata.SpoAlias] public bool IsPaid => Status == Shop.Kinds.OrderStatus.Paid;
                }
            }
            """;
        var run = GeneratorHarness.Run(Source(string.Empty), other);

        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
        Assert.Contains("(__x => __x.Status == global::Shop.Kinds.OrderStatus.Paid)", string.Concat(run.GeneratedTrees.Select(t => t.ToString())), StringComparison.Ordinal);
    }

    [Fact]
    public void AByteArrayComparedWithNullIsAllowed()
    {
        var (_, metadata) = Load(Source("[SpoField(9)] public byte[]? Data { get => field; set => SetPropertyValue(nameof(Data), ref field, value); }\n[SpoAlias] public bool HasData => Data != null;"));

        Assert.Equal(["Data"], Assert.Single(metadata.Aliases).Inputs);
    }

    [Fact]
    public void TheEntityModelIsEqualAfterTheFileIsParsedAgain()
    {
        // A trailing comment makes the step run again on the same declarations; an equal model is reported as unchanged, not modified.
        var options = new CSharpParseOptions(LanguageVersion.Latest);
        var tree = CSharpSyntaxTree.ParseText(Source(Aliases), options);
        var compilation = GeneratorHarness.CreateCompilation(tree);
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            [new SpoMetadataGenerator().AsSourceGenerator()],
            driverOptions: new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: true));
        driver = driver.RunGenerators(compilation);

        driver = driver.RunGenerators(compilation.ReplaceSyntaxTree(tree, CSharpSyntaxTree.ParseText(Source(Aliases) + "\n// edited\n", options)));

        var step = driver.GetRunResult().Results[0].TrackedSteps[SpoMetadataGenerator.TrackingName];
        var reason = Assert.Single(Assert.Single(step).Outputs).Reason;
        Assert.True(reason is IncrementalStepRunReason.Cached or IncrementalStepRunReason.Unchanged, reason.ToString());
    }

    [Fact]
    public void ValueAliasesArithmeticConditionalCoalesceRangeProofAndChainingMatchInMemory()
    {
        var source = Source("""
            [SpoField(8)] public decimal Tax { get => field; set => SetPropertyValue(nameof(Tax), ref field, value); }
            [SpoField(9)] public decimal? Discount { get => field; set => SetPropertyValue(nameof(Discount), ref field, value); }
            [SpoField(10)] public int Units { get => field; set => SetPropertyValue(nameof(Units), ref field, value); }
            [SpoField(11)] public int Bonus { get => field; set => SetPropertyValue(nameof(Bonus), ref field, value); }
            [SpoAlias] public decimal Net => Total - Tax;
            [SpoAlias] public decimal EffectiveDiscount => Discount ?? 0m;
            [SpoAlias] public decimal FinalAmount => Net - EffectiveDiscount;
            [SpoAlias] public decimal NegatedTax => -Tax;
            [SpoAlias] public int BoundedSum => Units >= -1000 && Units <= 1000 && Bonus >= -1000 && Bonus <= 1000 ? Units + Bonus : 0;
            [SpoAlias] public int NarrowedScore => Quantity >= 0 && Quantity <= 1000 ? Quantity * 100 : 0;
            [SpoAlias] public string Label => Note ?? "none";
            [SpoAlias] public string Tier => IsActive ? "A" : "B";
            """);

        var (assembly, metadata) = Load(source);
        var byName = metadata.Aliases.ToDictionary(a => a.Name);
        Assert.Equal(typeof(decimal), byName["Net"].Type);
        Assert.Equal(typeof(decimal), byName["FinalAmount"].Type);
        Assert.Equal(typeof(int), byName["BoundedSum"].Type);
        Assert.Equal(typeof(int), byName["NarrowedScore"].Type);
        Assert.Equal(typeof(string), byName["Label"].Type);
        Assert.Equal(typeof(string), byName["Tier"].Type);

        // Chained alias inputs include transitive stored fields.
        Assert.Equal(["Total", "Tax", "Discount"], byName["FinalAmount"].Inputs);

        var type = assembly.GetType("Shop.Model.Order")!;
        var instance = Activator.CreateInstance(type)!;
        type.GetProperty("Total")!.SetValue(instance, 250.75m);
        type.GetProperty("Tax")!.SetValue(instance, 50.25m);
        type.GetProperty("Discount")!.SetValue(instance, (decimal?)null);
        type.GetProperty("Units")!.SetValue(instance, 12);
        type.GetProperty("Bonus")!.SetValue(instance, 3);
        type.GetProperty("Quantity")!.SetValue(instance, 50);
        type.GetProperty("IsActive")!.SetValue(instance, true);
        type.GetProperty("Note")!.SetValue(instance, (string?)null);

        foreach (var alias in metadata.Aliases)
        {
            var compiled = alias.Create().Compile();
            Assert.Equal(type.GetProperty(alias.Name)!.GetValue(instance), compiled.DynamicInvoke(instance));
        }

        // Changing Tax notifies Net and FinalAmount (transitive).
        var changed = new List<string>();
        ((INotifyPropertyChanged)instance).PropertyChanged += (_, e) => changed.Add(e.PropertyName!);
        type.GetProperty("Tax")!.SetValue(instance, 60m);
        Assert.Contains("Net", changed);
        Assert.Contains("FinalAmount", changed);
        Assert.Contains("NegatedTax", changed);
        Assert.DoesNotContain("Tier", changed);
    }
}
