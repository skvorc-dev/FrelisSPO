using Frelis.SPO.CodeFixes;
using Microsoft.CodeAnalysis;
using Xunit;
using static Frelis.SPO.Tests.Generators.CodeFixes.CodeFixHarness;

namespace Frelis.SPO.Tests.Generators.CodeFixes;

public sealed class UntrackedSetterCodeFixTests
{
    [Theory]
    [InlineData("public partial int Number { get; set; } = 42;", "SPO0193", "field")]
    [InlineData("public int Number { get; set; } = 42;", "SPO0042", "field")]
    [InlineData("public int Number { get; private init; } = 42;", "SPO0042", "field")]
    [InlineData("public int Number { get => valueField; set { this.valueField = value; } }", "SPO0042", "this.valueField")]
    [InlineData("public int Number { get => valueField; set => SetPropertyValue(\"Wrong\", ref valueField, value); }", "SPO0042", "valueField")]
    public async Task WritesTheExactTrackedSetter(string property, string diagnosticId, string field)
    {
        using var workspace = new AdhocWorkspace();
        var document = AddDocument(workspace, $$"""
            [SpoEntity("{{ExistingId}}")]
            public partial class Item : SPOBaseObject
            {
                private int valueField;
                [SpoField(1)] {{property}}
            }
            """);
        var diagnostic = (await DiagnosticsAsync(document)).First(d => d.Id == diagnosticId);
        var action = Assert.Single(await ActionsAsync(new UntrackedSetterCodeFix(), document, diagnostic));
        var changed = Assert.IsAssignableFrom<Document>((await ApplyAsync(action)).GetDocument(document.Id));
        var source = (await changed.GetTextAsync()).ToString();
        Assert.Contains($"SetPropertyValue(nameof(Number), ref {field}, value)", source);
        Assert.DoesNotContain("partial int Number", source);
        if (field == "field")
        {
            Assert.Contains("get => field;", source);
            Assert.Contains("= 42;", source);
        }
        if (property.Contains("private init", StringComparison.Ordinal))
            Assert.Contains("private set =>", source);
        Assert.Empty(await DiagnosticsAsync(changed));
    }

    [Fact]
    public async Task ReplacesAnUntrackedComplexStoragePairWithFieldAccessors()
    {
        using var workspace = new AdhocWorkspace();
        var document = AddDocument(workspace, $$"""
            [SpoValueType] public readonly record struct Address([property: SpoField(1)] int Number);
            [SpoEntity("{{ExistingId}}")]
            public partial class Item : SPOBaseObject
            {
                [SpoField(1)] public Address ShipTo { get => GetPropertyValue<Address>(nameof(ShipTo)); set => SetPropertyValue(nameof(ShipTo), value); }
            }
            """);
        var diagnostic = (await DiagnosticsAsync(document)).First(d => d.Id == "SPO0193");
        var action = Assert.Single(await ActionsAsync(new UntrackedSetterCodeFix(), document, diagnostic));
        var changed = Assert.IsAssignableFrom<Document>((await ApplyAsync(action)).GetDocument(document.Id));
        var source = (await changed.GetTextAsync()).ToString();

        Assert.Contains("get => field;", source);
        Assert.Contains("set => SetPropertyValue(nameof(ShipTo), ref field, value);", source);
        Assert.Empty(await DiagnosticsAsync(changed));
    }

    [Fact]
    public async Task LeavesSettersWithCustomLogicForManualEditing()
    {
        using var workspace = new AdhocWorkspace();
        var document = AddDocument(workspace, $$"""
            [SpoEntity("{{ExistingId}}")]
            public partial class Item : SPOBaseObject
            {
                private int number;
                [SpoField(1)] public int Number { get => number; set { System.Console.WriteLine(value); number = value; } }
            }
            """);
        var diagnostic = (await DiagnosticsAsync(document)).First(d => d.Id == "SPO0042");
        Assert.Empty(await ActionsAsync(new UntrackedSetterCodeFix(), document, diagnostic));
    }

    [Fact]
    public async Task LeavesAnInitPropertyThatImplementsAnInterfaceInitMemberAlone()
    {
        using var workspace = new AdhocWorkspace();
        var document = AddDocument(workspace, $$"""
            public interface IHasNumber { int Number { get; init; } }
            [SpoEntity("{{ExistingId}}")]
            public partial class Item : SPOBaseObject, IHasNumber
            {
                [SpoField(1)] public int Number { get; init; }
            }
            """);
        var diagnostic = (await DiagnosticsAsync(document)).First(d => d.Id == "SPO0042");
        var actions = await ActionsAsync(new UntrackedSetterCodeFix(), document, diagnostic);
        Assert.Empty(actions);
    }
}
