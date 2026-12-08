using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Frelis.SPO.Abstractions.Metadata;
using Xunit;

namespace Frelis.SPO.Tests.Generators;

/// <summary>
/// Delayed and alias properties in an inheritance hierarchy (card P1.F5e.5 item 6, D-84): a derived class declares aliases over the stored fields it inherits, its
/// <c>SpoAliasesOf</c> adds the parent's aliases of the same input, and an inherited delayed field is delayed in the derived class's metadata too.
/// </summary>
public sealed class HierarchyAliasDelayedGenerationTests
{
    private const string RootId = "3f2504e0-4f89-11d3-9a0c-0305e82c3701";
    private const string MiddleId = "3f2504e0-4f89-11d3-9a0c-0305e82c3702";
    private const string LeafId = "3f2504e0-4f89-11d3-9a0c-0305e82c3703";

    private static string Source(string middleMembers = "", string leafMembers = "") => $$"""
        using Frelis.SPO.Abstractions.Entities;
        using Frelis.SPO.Abstractions.Metadata;
        namespace Shop.Model
        {
            [SpoEntity("{{RootId}}")]
            public abstract partial class Doc : SPOBaseObject
            {
                [SpoField(1)] public int Amount { get => field; set => SetPropertyValue(nameof(Amount), ref field, value); }
                [SpoField(2)] public bool Closed { get => field; set => SetPropertyValue(nameof(Closed), ref field, value); }
                [SpoField(3), SpoDelayed] public partial string? Body { get; set; }
                public int Computed => 1;
                [SpoAlias] public bool IsOpenBig => !Closed && Amount > 100;
            }
            [SpoEntity("{{MiddleId}}"), SpoMapInheritance(SpoInheritance.OwnTable)]
            public partial class Contract : Doc
            {
                [SpoField(4)] public int Parties { get => field; set => SetPropertyValue(nameof(Parties), ref field, value); }
                {{middleMembers}}
            }
            [SpoEntity("{{LeafId}}"), SpoMapInheritance(SpoInheritance.ParentTable)]
            public sealed partial class Amendment : Contract
            {
                [SpoField(5)] public int Round { get => field; set => SetPropertyValue(nameof(Round), ref field, value); }
                {{leafMembers}}
            }
            public static class Probe
            {
                public static EntityMetadata Contract() => Shop.Model.Contract.SpoMetadata;
                public static EntityMetadata Amendment() => Shop.Model.Amendment.SpoMetadata;
            }
        }
        """;

    private const string Middle = "[SpoAlias] public bool IsMulti => Parties > 2 && Amount > 0;";
    private const string Leaf = "[SpoAlias] public bool IsLate => Round > 1 && !Closed;";

    private static Assembly Load(string source)
    {
        var run = GeneratorHarness.Run(source);
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
        Assert.Empty(run.Output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Warning));
        using var stream = new MemoryStream();
        var emit = run.Output.Emit(stream);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));
        return Assembly.Load(stream.ToArray());
    }

    private static EntityMetadata Metadata(Assembly assembly, string name) => assembly.GetType("Shop.Model.Probe")!.GetMethod(name)!.CreateDelegate<Func<EntityMetadata>>()();

    private static string Generated(string source) => string.Concat(GeneratorHarness.Run(source).GeneratedTrees.Select(t => t.ToString()));

    [Fact]
    public void ADerivedClassDeclaresAnAliasOverInheritedFieldsOfEveryLevel()
    {
        var assembly = Load(Source(Middle, Leaf));

        var contract = Assert.Single(Metadata(assembly, "Contract").Aliases);
        Assert.Equal("IsMulti", contract.Name);
        Assert.Equal(["Parties", "Amount"], contract.Inputs);
        var amendment = Assert.Single(Metadata(assembly, "Amendment").Aliases); // its own only: the model adds the ones above
        Assert.Equal(["Round", "Closed"], amendment.Inputs);
        Assert.Equal(assembly.GetType("Shop.Model.Amendment"), Assert.Single(amendment.Create().Parameters).Type);
    }

    [Fact]
    public void TheOverrideOfADerivedClassJoinsTheParentsAliasesOfTheSameInput()
    {
        var generated = Generated(Source(Middle, Leaf));

        Assert.Contains("\"Amount\" => __SpoAliasesWithBase", generated, StringComparison.Ordinal);
        Assert.Contains("??= __SpoAliasesJoin(__SpoAliasesOf", generated, StringComparison.Ordinal);
        Assert.Contains(", base.SpoAliasesOf(propertyName)),", generated, StringComparison.Ordinal);
        Assert.Contains("private static string[] __SpoAliasesJoin(string[] own, string[]? inherited) =>", generated, StringComparison.Ordinal);
    }

    [Fact]
    public void AChangeThroughADerivedObjectRaisesPropertyChangedForTheAliasesOfEveryLevel()
    {
        var assembly = Load(Source(Middle, Leaf));
        var type = assembly.GetType("Shop.Model.Amendment")!;
        var amendment = (INotifyPropertyChanged)Activator.CreateInstance(type)!;
        var raised = new List<string?>();
        amendment.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        type.GetProperty("Closed")!.SetValue(amendment, true);
        Assert.Equal(["Closed", "IsLate", "IsOpenBig"], raised);
        raised.Clear();
        type.GetProperty("Amount")!.SetValue(amendment, 5);
        Assert.Equal(["Amount", "IsMulti", "IsOpenBig"], raised);
        raised.Clear();
        type.GetProperty("Round")!.SetValue(amendment, 2);
        Assert.Equal(["Round", "IsLate"], raised);
        raised.Clear();
        type.GetProperty("Closed")!.SetValue(amendment, false); // the joined list is kept: the same answer the second time
        Assert.Equal(["Closed", "IsLate", "IsOpenBig"], raised);
    }

    [Fact]
    public void AClassWithoutAliasesOfItsOwnKeepsTheParentsOverride()
    {
        var assembly = Load(Source(Middle));
        var type = assembly.GetType("Shop.Model.Amendment")!;
        var amendment = (INotifyPropertyChanged)Activator.CreateInstance(type)!;
        var raised = new List<string?>();
        amendment.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        type.GetProperty("Parties")!.SetValue(amendment, 3);
        Assert.Equal(["Parties", "IsMulti"], raised);
        Assert.Empty(Metadata(assembly, "Amendment").Aliases);
    }

    [Fact]
    public void AnInheritedDelayedFieldIsDelayedInTheDerivedClassesMetadata()
    {
        var assembly = Load(Source(Middle, Leaf));

        Assert.True(Metadata(assembly, "Contract").Properties.Single(p => p.ClrName == "Body").IsDelayed);
        Assert.True(Metadata(assembly, "Amendment").Properties.Single(p => p.ClrName == "Body").IsDelayed);
        Assert.False(Metadata(assembly, "Amendment").Properties.Single(p => p.ClrName == "Amount").IsDelayed);
    }

    public static TheoryData<string, string, string> Refused => new()
    {
        // An inherited field is an input only when it is a plain stored field, as an own one.
        { "SPO0160", "[SpoAlias] public bool HasBody => Body != null;", "'Body'" },
        { "SPO0157", "[SpoAlias] public bool IsOne => Computed > 0;", "'Computed'" },
        { "SPO0158", "[SpoAlias] public bool Loop => Loop;", "'Loop'" },
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public void AnInheritedInputFollowsTheRulesOfAnOwnInput(string id, string alias, string construct)
    {
        var run = GeneratorHarness.Run(Source(alias));

        var diagnostic = Assert.Single(run.GeneratorDiagnostics, d => d.Id == id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        var message = diagnostic.GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains("'Shop.Model.Contract.", message, StringComparison.Ordinal);
        Assert.Contains(construct, message, StringComparison.Ordinal);
    }

    [Fact]
    public void AnAliasOnADerivedClassIsNoLongerRefused()
    {
        var run = GeneratorHarness.Run(Source(Middle, Leaf));

        Assert.DoesNotContain(run.GeneratorDiagnostics, d => d.Id == "SPO0153");
    }
}
