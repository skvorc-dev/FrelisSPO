using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Generators;
using Xunit;

namespace Frelis.SPO.Tests.Generators;

public sealed class HookMaskGenerationTests
{
    private const string EntityId = "6f1c9a52-0d3e-4b7a-9c21-5e8f0a4b7d13";

    // The generated SpoMetadata is read by compiled code (Probe.Get); reflection only locates that entry point.
    private static EntityMetadata Metadata(string members, string baseType = "SPOLiteObject<int>")
    {
        var source = $$"""
            using System.Threading.Tasks;
            using Frelis.SPO.Abstractions.Entities;
            using Frelis.SPO.Abstractions.Metadata;
            namespace Shop.Model;
            [SpoEntity("{{EntityId}}")]
            public partial class Order : {{baseType}}
            {
                {{members}}
            }
            public static class Probe { public static EntityMetadata Get() => Order.SpoMetadata; }
            """;
        var run = GeneratorHarness.Run(source);
        Assert.Empty(run.GeneratorDiagnostics);
        using var stream = new MemoryStream();
        var emit = run.Output.Emit(stream);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));
        var assembly = Assembly.Load(stream.ToArray());
        return assembly.GetType("Shop.Model.Probe")!.GetMethod("Get")!.CreateDelegate<Func<EntityMetadata>>()();
    }

    [Fact]
    public void ClassWithoutHooksHasAnEmptyMask()
    {
        var metadata = Metadata("[SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = null!;");
        Assert.Equal(SpoHookMask.None, metadata.Hooks);
        Assert.Empty(metadata.HookSides);
    }

    [Fact]
    public void SyncOnlyOverrideSetsTheSyncBit()
    {
        var metadata = Metadata("protected override void OnSaving(SpoSavingContext save) { }");
        Assert.Equal(SpoHookMask.OnSaving, metadata.Hooks);
    }

    [Fact]
    public void AsyncOnlyOverrideSetsTheAsyncBit()
    {
        var metadata = Metadata("protected override ValueTask OnDeletingAsync(SpoDeletingContext delete) => default;");
        Assert.Equal(SpoHookMask.OnDeletingAsync, metadata.Hooks);
    }

    [Fact]
    public void BothFormsSetBothBits()
    {
        var metadata = Metadata("""
            protected override void OnSaved() { }
            protected override ValueTask OnSavedAsync() => default;
            protected override void AfterConstruction() { }
            protected override void OnLoaded() { }
            """, "SPOBaseObject");
        Assert.Equal(SpoHookMask.OnSaved | SpoHookMask.OnSavedAsync | SpoHookMask.AfterConstruction | SpoHookMask.OnLoaded, metadata.Hooks);
    }

    // D-86, card P1.F7.4: the lock of the server saving hook is recorded in the metadata.
    [Theory]
    [InlineData("[SpoHook(SpoHookSide.Server, Lock = Frelis.SPO.Abstractions.ObjectSpace.SpoLockMode.Exclusive)] protected override void OnSavingServer(SpoSavingContext save) { }", "Exclusive")]
    [InlineData("[SpoHook(SpoHookSide.Server, Lock = Frelis.SPO.Abstractions.ObjectSpace.SpoLockMode.Shared)] protected override ValueTask OnSavingServerAsync(SpoSavingContext save) => default; protected override void OnSavingServer(SpoSavingContext save) { }", "Shared")]
    [InlineData("[SpoHook(SpoHookSide.Both, Lock = Frelis.SPO.Abstractions.ObjectSpace.SpoLockMode.Shared)] protected override void OnSavingServer(SpoSavingContext save) { }", "Shared")]
    [InlineData("[SpoHook(SpoHookSide.Server)] protected override void OnSavingServer(SpoSavingContext save) { }", "None")]
    [InlineData("protected override void OnSavingServer(SpoSavingContext save) { }", "None")]
    [InlineData("protected override void OnSaving(SpoSavingContext save) { }", "None")]
    public void TheLockOfTheServerSavingHookIsRecorded(string members, string expected)
    {
        Assert.Equal(expected, Metadata(members, "SPOObject<long>").ServerHookLock.ToString());
    }

    [Fact]
    public void WithBothFormsOfTheServerHookTheStrongerLockCounts()
    {
        var metadata = Metadata("""
            [SpoHook(SpoHookSide.Server, Lock = Frelis.SPO.Abstractions.ObjectSpace.SpoLockMode.Shared)] protected override void OnSavingServer(SpoSavingContext save) { }
            [SpoHook(SpoHookSide.Server, Lock = Frelis.SPO.Abstractions.ObjectSpace.SpoLockMode.Exclusive)] protected override ValueTask OnSavingServerAsync(SpoSavingContext save) => default;
            """);
        Assert.Equal(Frelis.SPO.Abstractions.ObjectSpace.SpoLockMode.Exclusive, metadata.ServerHookLock);
    }

    [Fact]
    public void SideDefaultsToBoth()
    {
        var metadata = Metadata("protected override void OnSaving(SpoSavingContext save) { }", "SPOObject<long>");
        Assert.Equal(SpoHookSide.Both, Assert.Single(metadata.HookSides, s => s.Key == SpoHookMask.OnSaving).Value);
    }

    [Fact]
    public void ExplicitSideIsRecordedPerHook()
    {
        var metadata = Metadata("""
            [SpoHook(SpoHookSide.Server)] protected override void OnSaving(SpoSavingContext save) { }
            [SpoHook(SpoHookSide.Client)] protected override ValueTask OnSavingAsync(SpoSavingContext save) => default;
            protected override void OnDeleted() { }
            """);
        Assert.Equal(3, metadata.HookSides.Count);
        Assert.Equal(SpoHookSide.Server, metadata.HookSides[SpoHookMask.OnSaving]);
        Assert.Equal(SpoHookSide.Client, metadata.HookSides[SpoHookMask.OnSavingAsync]);
        Assert.Equal(SpoHookSide.Both, metadata.HookSides[SpoHookMask.OnDeleted]);
    }

    [Fact]
    public void MethodWithAHookNameThatIsNotAnOverrideSetsNoBit()
    {
        var metadata = Metadata("public void OnSavingNow() { } private void OnLoadedLater() { }");
        Assert.Equal(SpoHookMask.None, metadata.Hooks);
    }

    // An entity cannot derive from an application class until step F2b (SPO0010), so the chain walk is checked on the class symbol directly.
    [Fact]
    public void InheritedOverridesAreOredOverTheChainAndTheMostDerivedSideWins()
    {
        const string source = """
            using System.Threading.Tasks;
            using Frelis.SPO.Abstractions.Entities;
            using Frelis.SPO.Abstractions.Metadata;
            public abstract class Audited : SPOLiteObject<int>
            {
                [SpoHook(SpoHookSide.Server)] protected override void OnSaving(SpoSavingContext save) { }
                protected override void OnLoaded() { }
            }
            public abstract class Middle : Audited
            {
                [SpoHook(SpoHookSide.Client)] protected override void OnDeleted() { }
            }
            public class Invoice : Middle
            {
                protected override void OnSaving(SpoSavingContext save) => base.OnSaving(save);
                protected override ValueTask OnSavedAsync() => default;
            }
            """;
        var compilation = GeneratorHarness.CreateCompilation(CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest)))
            .AddReferences(MetadataReference.CreateFromFile(typeof(SPOLiteObject).Assembly.Location));
        Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));

        var (mask, sides, _, _) = SpoMetadataGenerator.AnalyzeHooks(compilation.GetTypeByMetadataName("Invoice")!);

        Assert.Equal(SpoHookMask.OnSaving | SpoHookMask.OnLoaded | SpoHookMask.OnDeleted | SpoHookMask.OnSavedAsync, (SpoHookMask)mask);
        var bySide = sides.Items.ToDictionary(s => (SpoHookMask)s.Bit, s => (SpoHookSide)s.Side);
        Assert.Equal(SpoHookSide.Both, bySide[SpoHookMask.OnSaving]);
        Assert.Equal(SpoHookSide.Both, bySide[SpoHookMask.OnLoaded]);
        Assert.Equal(SpoHookSide.Client, bySide[SpoHookMask.OnDeleted]);
        Assert.Equal(SpoHookSide.Both, bySide[SpoHookMask.OnSavedAsync]);

        var (parentMask, parentSides, _, _) = SpoMetadataGenerator.AnalyzeHooks(compilation.GetTypeByMetadataName("Audited")!);
        Assert.Equal(SpoHookMask.OnSaving | SpoHookMask.OnLoaded, (SpoHookMask)parentMask);
        Assert.Contains(parentSides.Items, s => s.Bit == (int)SpoHookMask.OnSaving && s.Side == (int)SpoHookSide.Server);
    }

    [Fact]
    public void GeneratorBitsMatchTheAbstractionsMask()
    {
        foreach (var (name, bit) in Hooks.Bits)
            Assert.Equal(Enum.Parse<SpoHookMask>(name), (SpoHookMask)bit);
        Assert.Equal(Enum.GetValues<SpoHookMask>().Length - 1, Hooks.Bits.Count);
        Assert.Equal((int)SpoHookSide.Both, Hooks.BothSide);
    }
}
