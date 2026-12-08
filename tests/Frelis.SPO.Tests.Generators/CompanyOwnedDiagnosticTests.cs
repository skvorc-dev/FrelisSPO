using System.Globalization;
using Microsoft.CodeAnalysis;
using Xunit;

namespace Frelis.SPO.Tests.Generators;

/// <summary>
/// <c>[SpoCompanyOwned]</c> in the generator (card P1.F10.5a-1, D-156, D-157): the flag in the metadata, and the build errors for a
/// class that is not company-owned and references an owned one (SPO0069) and for a many-to-many between an owned and a shared class
/// (SPO0070), in four languages.
/// </summary>
public sealed class CompanyOwnedDiagnosticTests
{
    private const string Usings = "using Frelis.SPO.Abstractions.Metadata;\nusing Frelis.SPO.Abstractions.Entities;\n";
    private const string CustomerId = "3f2504e0-4f89-11d3-9a0c-0305e82c3311";
    private const string OrderId = "3f2504e0-4f89-11d3-9a0c-0305e82c3312";
    private const string Reference = "[SpoField(1), SpoAssociation(\"Customer-Orders\")] public partial Customer? Customer { get; set; }";
    private const string Orders = "[SpoAssociation(\"Customer-Orders\")] public partial SpoCollection<Order> Orders { get; }";
    private const string Link = "[SpoAssociation(\"Customer-Tags\")] public partial SpoCollection<Order> Tags { get; }";
    private const string LinkBack = "[SpoAssociation(\"Customer-Tags\")] public partial SpoCollection<Customer> Customers { get; }";

    private static string Customer(bool owned, string members = "") =>
        $"{(owned ? "[SpoCompanyOwned] " : "")}[SpoEntity(\"{CustomerId}\")] public partial class Customer : SPOBaseObject {{ {members} }}";

    private static string Order(bool owned, string members) =>
        $"{(owned ? "[SpoCompanyOwned] " : "")}[SpoEntity(\"{OrderId}\")] public partial class Order : SPOBaseObject {{ {members} }}";

    private static GeneratorRun Run(params string[] code) => GeneratorHarness.Run(Usings + string.Join("\n", code));

    private static string Generated(GeneratorRun run, string type) =>
        run.GeneratedTrees.Single(t => t.FilePath.Contains(type, StringComparison.Ordinal)).ToString();

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void AReferenceToASharedOrFromAnOwnedClassBuilds(bool customerOwned, bool orderOwned)
    {
        var run = Run(Customer(customerOwned, Orders), Order(orderOwned, Reference));

        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
    }

    [Fact]
    public void TheMetadataOfAnOwnedClassSaysSoAndASharedOneDoesNot()
    {
        var run = Run(Customer(true), Order(false, "[SpoField(1)] public int Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }"));

        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Contains("CompanyOwned = true,", Generated(run, "Customer"), StringComparison.Ordinal);
        Assert.DoesNotContain("CompanyOwned", Generated(run, "Order"), StringComparison.Ordinal);
    }

    [Fact]
    public void ASharedClassThatReferencesAnOwnedClassIsSpo0069()
    {
        var run = Run(Customer(true, Orders), Order(false, Reference));

        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("SPO0069", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        var message = diagnostic.GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains("'Order.Customer'", message, StringComparison.Ordinal);
        Assert.Contains("'Customer'", message, StringComparison.Ordinal);
    }

    [Fact]
    public void ASharedClassThatReferencesAnOwnedClassOfAnotherAssemblyIsSpo0069()
    {
        var library = GeneratorHarness.NamedReferenceOf("Shop.Owned", Usings + Customer(true));
        var run = GeneratorHarness.RunAs("Shop.App", [library], Usings + Order(false, "[SpoField(1), SpoAssociation(\"Customer-Orders\")] public partial Customer? Customer { get; set; }"));

        Assert.Equal("SPO0069", Assert.Single(run.GeneratorDiagnostics).Id);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void AManyToManyBetweenAnOwnedAndASharedClassIsSpo0070AtEachEnd(bool customerOwned, bool orderOwned)
    {
        var run = Run(Customer(customerOwned, Link), Order(orderOwned, LinkBack));

        Assert.Equal(["SPO0070", "SPO0070"], run.GeneratorDiagnostics.Select(d => d.Id));
        Assert.All(run.GeneratorDiagnostics, d => Assert.Equal(DiagnosticSeverity.Error, d.Severity));
        Assert.Contains(run.GeneratorDiagnostics, d => d.GetMessage(CultureInfo.InvariantCulture).Contains("'Customer.Tags'", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AManyToManyBetweenTwoOwnedOrTwoSharedClassesBuilds(bool owned)
    {
        var run = Run(Customer(owned, Link), Order(owned, LinkBack));

        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
    }

    [Theory]
    [InlineData("de", "firmeneigen", "Viele-zu-viele")]
    [InlineData("hr", "u vlasništvu tvrtke", "više-prema-više")]
    [InlineData("es", "pertenece a una empresa", "muchos a muchos")]
    public void TheMessagesAreTranslated(string culture, string reference, string link)
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = new CultureInfo(culture);
            Assert.Contains(reference, Assert.Single(Run(Customer(true, Orders), Order(false, Reference)).GeneratorDiagnostics).GetMessage(CultureInfo.CurrentUICulture),
                StringComparison.Ordinal);
            Assert.Contains(link, Run(Customer(true, Link), Order(false, LinkBack)).GeneratorDiagnostics[0].GetMessage(CultureInfo.CurrentUICulture),
                StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }
}
