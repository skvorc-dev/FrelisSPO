using System.Globalization;
using Xunit;

namespace Frelis.SPO.Tests.Generators;

/// <summary>The errors of declaring a complex value type (card P1.F2b.11, D-131): one test per rule, and the messages in every language.</summary>
public sealed class ValueTypeDiagnosticTests
{
    private const string Usings = "using Frelis.SPO.Abstractions.Metadata;\nusing Frelis.SPO.Abstractions.Entities;\nusing System.Collections.Generic;\n";
    private const string EntityId = "3f2504e0-4f89-11d3-9a0c-0305e82c3701";

    private static string Entity(string property = "public V Value { get => field; set => SetPropertyValue(nameof(Value), ref field, value); }") =>
        $"[SpoEntity(\"{EntityId}\")] public partial class Holder : SPOLiteObject<System.Guid> {{ [SpoField(1)] {property} }}\n";

    private static GeneratorRun Run(string valueType, string? entity = null) => GeneratorHarness.Run(Usings + valueType + "\n" + (entity ?? Entity()));

    [Theory]
    [InlineData("[SpoValueType] public record struct V([property: SpoField(1)] string A);")]
    [InlineData("[SpoValueType] public record V([property: SpoField(1)] string A);")]
    [InlineData("[SpoValueType] public readonly struct V { [SpoField(1)] public string A { get; init; } }")]
    [InlineData("[SpoValueType] public sealed record V<T>([property: SpoField(1)] string A);")]
    public void AValueTypeThatIsNotAReadonlyRecordStructOrASealedRecordIsRefused(string valueType)
    {
        var run = Run(valueType, valueType.Contains("<T>", StringComparison.Ordinal) ? Entity("public V<int> Value { get => field; set => SetPropertyValue(nameof(Value), ref field, value); }") : null);

        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("SPO0087", diagnostic.Id);
        Assert.Contains("readonly record struct", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.DoesNotContain(run.GeneratedTrees, t => t.ToString().Contains("Holder", StringComparison.Ordinal));
    }

    [Fact]
    public void AValueTypeWithoutFieldMembersIsRefused()
    {
        var diagnostic = Assert.Single(Run("[SpoValueType] public readonly record struct V(string A);").GeneratorDiagnostics);

        Assert.Equal("SPO0087", diagnostic.Id);
        Assert.Contains("no member with [SpoField]", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("[property: SpoField(0)] string A")]
    [InlineData("[property: SpoField(1000)] string A")]
    [InlineData("[property: SpoField(1)] string A, [property: SpoField(1)] string B")]
    public void AMemberNumberOutsideOneToNineHundredNinetyNineOrUsedTwiceIsRefused(string members)
    {
        var diagnostic = Assert.Single(Run($"[SpoValueType] public readonly record struct V({members});").GeneratorDiagnostics);

        Assert.Equal("SPO0087", diagnostic.Id);
        Assert.Contains("1 to 999", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public void AMemberWithASetterIsRefusedBecauseAValueDoesNotChangeInPlace()
    {
        var diagnostic = Assert.Single(Run("[SpoValueType] public sealed record V { [SpoField(1)] public string A { get; set; } = \"\"; }").GeneratorDiagnostics);

        Assert.Equal("SPO0087", diagnostic.Id);
        Assert.Contains("init", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("[property: SpoField(1)] List<int> A", "collections")]
    [InlineData("[property: SpoField(1)] int[] A", "collections")]
    [InlineData("[property: SpoField(1)] object A", "scalar")]
    [InlineData("[property: SpoField(1)] Inner A", "inside a value type")]
    [InlineData("[property: SpoField(1)] Other A", "references")]
    [InlineData("[property: SpoField(1), SpoSequential] int A", "sequential")]
    [InlineData("[property: SpoField(1), SpoKeyOf(\"x\")] int A", "key members")]
    [InlineData("[property: SpoField(1), SpoAssociation(\"x\")] Other A", "references")]
    public void AMemberThatIsNotAScalarIsRefusedWithItsReason(string members, string reason)
    {
        var run = Run("[SpoValueType] public readonly record struct Inner([property: SpoField(1)] int X);\n"
            + $"[SpoEntity(\"3f2504e0-4f89-11d3-9a0c-0305e82c3702\")] public partial class Other : SPOLiteObject<System.Guid> {{ }}\n"
            + $"[SpoValueType] public readonly record struct V({members});");

        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("SPO0088", diagnostic.Id);
        Assert.Contains(reason, diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public void ANullablePropertyOfAValueTypeWhoseMembersAreAllNullableIsRefused()
    {
        var run = Run("[SpoValueType] public readonly record struct V([property: SpoField(1)] string? A, [property: SpoField(2)] int? B);", Entity("public V? Value { get => field; set => SetPropertyValue(nameof(Value), ref field, value); }"));

        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("SPO0089", diagnostic.Id);
        Assert.Contains("'Value'", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public void ARecordClassValueTypeUsedThroughANullablePropertyNeedsARequiredMemberToo()
    {
        var run = Run("[SpoValueType] public sealed record V { [SpoField(1)] public string? A { get; init; } }", Entity("public V? Value { get => field; set => SetPropertyValue(nameof(Value), ref field, value); }"));

        Assert.Equal("SPO0089", Assert.Single(run.GeneratorDiagnostics).Id);
    }

    [Fact]
    public void ANonNullablePropertyMayHoldAValueTypeWithOnlyNullableMembers()
    {
        var run = Run("[SpoValueType] public readonly record struct V([property: SpoField(1)] string? A);");

        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
    }

    [Theory]
    [InlineData("de", "SPO0087", "[SpoValueType] public record struct V([property: SpoField(1)] string A);", "versiegelte Record-Klasse")]
    [InlineData("hr", "SPO0087", "[SpoValueType] public record struct V([property: SpoField(1)] string A);", "zapečaćena record klasa")]
    [InlineData("es", "SPO0087", "[SpoValueType] public record struct V([property: SpoField(1)] string A);", "clase record sellada")]
    [InlineData("de", "SPO0088", "[SpoValueType] public readonly record struct V([property: SpoField(1)] List<int> A);", "keine Sammlungen")]
    [InlineData("hr", "SPO0088", "[SpoValueType] public readonly record struct V([property: SpoField(1)] List<int> A);", "ne sadrži kolekcije")]
    [InlineData("es", "SPO0088", "[SpoValueType] public readonly record struct V([property: SpoField(1)] List<int> A);", "no contiene colecciones")]
    public void TheMessagesAreTranslated(string culture, string id, string valueType, string expected)
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = new CultureInfo(culture);
            var diagnostic = Assert.Single(Run(valueType).GeneratorDiagnostics);
            Assert.Equal(id, diagnostic.Id);
            Assert.Contains(expected, diagnostic.GetMessage(), StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    [Theory]
    [InlineData("de", "Pflicht-Member")]
    [InlineData("hr", "obavezan član")]
    [InlineData("es", "miembro obligatorio")]
    public void TheNullableMessageIsTranslated(string culture, string expected)
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = new CultureInfo(culture);
            var run = Run("[SpoValueType] public readonly record struct V([property: SpoField(1)] string? A);", Entity("public V? Value { get => field; set => SetPropertyValue(nameof(Value), ref field, value); }"));
            Assert.Contains(expected, Assert.Single(run.GeneratorDiagnostics).Descriptor.Title.ToString(CultureInfo.CurrentUICulture), StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }
}
