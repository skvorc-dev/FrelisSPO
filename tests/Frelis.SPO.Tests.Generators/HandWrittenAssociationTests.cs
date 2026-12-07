using Xunit;

namespace Frelis.SPO.Tests.Generators;

/// <summary>Associations written by hand (card P1.F5c.9): the same metadata as the generated partial properties, and a build error for a form that cannot work.</summary>
public sealed class HandWrittenAssociationTests
{
    private const string Usings = "using Frelis.SPO.Abstractions.Metadata;\nusing Frelis.SPO.Abstractions.Entities;\n";
    private const string CustomerId = "3f2504e0-4f89-11d3-9a0c-0305e82c3301";
    private const string OrderId = "3f2504e0-4f89-11d3-9a0c-0305e82c3302";

    private static string Source(string orders, string customer) => Usings +
        $"[SpoEntity(\"{CustomerId}\")] public partial class Customer : SPOBaseObject {{ [SpoAggregated, SpoAssociation(\"Order-Customer\")] {orders} }}\n" +
        $"[SpoEntity(\"{OrderId}\")] public partial class Order : SPOBaseObject {{ {customer} [SpoKeyOf(nameof(Customer))] public partial System.Guid CustomerId {{ get; }} }}";

    private const string GeneratedOrders = "public partial SpoCollection<Order> Orders { get; }";
    private const string HandWrittenOrders = "public SpoCollection<Order> Orders => GetCollection<Order>(nameof(Orders));";
    private const string GeneratedCustomer = "[SpoField(1), SpoAssociation(\"Order-Customer\")] public partial Customer Customer { get; set; }";
    private const string HandWrittenCustomer =
        "[SpoField(1), SpoAssociation(\"Order-Customer\")] public Customer Customer { get => GetPropertyValue<Customer>(nameof(Customer)); set => SetPropertyValue(nameof(Customer), value); }";

    // The metadata block of each entity: from the SpoMetadata property to the first generated member after it.
    private static string[] MetadataOf(GeneratorRun run) =>
    [
        .. run.GeneratedTrees.Select(t => t.ToString()).Select(text =>
        {
            var start = text.IndexOf("SpoMetadata", StringComparison.Ordinal);
            var end = text.IndexOf("\n    private ", start, StringComparison.Ordinal);
            return text[start..end];
        }),
    ];

    [Fact]
    public void BothStylesProduceTheSameMetadata()
    {
        var generated = GeneratorHarness.Run(Source(GeneratedOrders, GeneratedCustomer));
        var handWritten = GeneratorHarness.Run(Source(HandWrittenOrders, HandWrittenCustomer));

        Assert.Empty(generated.GeneratorDiagnostics);
        Assert.Empty(handWritten.GeneratorDiagnostics);
        Assert.Empty(handWritten.CompilationErrors);
        var (a, b) = (MetadataOf(generated), MetadataOf(handWritten));
        for (var i = 0; i < a.Length; i++)
        {
            var at = Enumerable.Range(0, Math.Min(a[i].Length, b[i].Length)).FirstOrDefault(k => a[i][k] != b[i][k], -1);
            Assert.True(at < 0 && a[i].Length == b[i].Length, at < 0 ? "length" : a[i][Math.Max(0, at - 80)..Math.Min(a[i].Length, at + 80)] + " <<>> " + b[i][Math.Max(0, at - 80)..Math.Min(b[i].Length, at + 80)]);
        }
    }

    [Fact]
    public void StylesMixInOneClass()
    {
        var run = GeneratorHarness.Run(Source(HandWrittenOrders, GeneratedCustomer));
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
        run = GeneratorHarness.Run(Source(GeneratedOrders, HandWrittenCustomer));
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
    }

    private const string BackingFieldCustomer =
        "private Customer customer = null!; [SpoField(1), SpoAssociation(\"Order-Customer\")] public Customer Customer { get => customer; set => SetPropertyValue(nameof(Customer), ref customer, value); }";

    [Fact]
    public void AReferenceThatKeepsItsTargetInAFieldIsAccepted()
    {
        // D-180, card P1.F5c.12: the generator keeps the key and the ObjectSpace fills the field at load.
        var run = GeneratorHarness.Run(Source(HandWrittenOrders, BackingFieldCustomer));
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
        var text = string.Concat(run.GeneratedTrees.Select(t => t.ToString()));
        Assert.Contains("FillsAtLoad = true", text);
    }

    [Fact]
    public void AReferenceThatKeepsItsTargetInAFieldHasTheMetadataOfTheGeneratedForm()
    {
        // Same properties and associations in the same order; only the delegates that keep the field in step and the load flag differ, and
        // neither is part of the model fingerprint.
        static string[] Entries(GeneratorRun run) =>
        [
            .. MetadataOf(run).SelectMany(text => System.Text.RegularExpressions.Regex
                .Matches(text, "new global::Frelis\\.SPO\\.Abstractions\\.Metadata\\.(?:Property|Association)Metadata\\([^\\n]*").Select(m => m.Value)),
        ];
        Assert.Equal(Entries(GeneratorHarness.Run(Source(GeneratedOrders, GeneratedCustomer))), Entries(GeneratorHarness.Run(Source(GeneratedOrders, BackingFieldCustomer))));
    }

    [Fact]
    public void AReferenceThatPassesAnotherFieldOfTheWrongTypeIsAnError()
    {
        const string wrong = "private object? customer; [SpoField(1), SpoAssociation(\"Order-Customer\")] public Customer Customer { get => (Customer)customer!; set => SetPropertyValue(nameof(Customer), ref customer, value); }";
        var run = GeneratorHarness.Run(Source(GeneratedOrders, wrong));
        Assert.Contains("SPO0095", run.GeneratorDiagnosticIds);
    }

    [Fact]
    public void AHandWrittenNavigationThatSkipsTheBaseClassIsAnError()
    {
        var collection = GeneratorHarness.Run(Source("public SpoCollection<Order> Orders => null!;", GeneratedCustomer));
        Assert.Contains("SPO0096", collection.GeneratorDiagnosticIds);
        var reference = GeneratorHarness.Run(Source(GeneratedOrders,
            "[SpoField(1), SpoAssociation(\"Order-Customer\")] public Customer Customer { get => GetPropertyValue<Customer>(nameof(Customer)); set { } }"));
        Assert.Contains("SPO0096", reference.GeneratorDiagnosticIds);
    }
}
