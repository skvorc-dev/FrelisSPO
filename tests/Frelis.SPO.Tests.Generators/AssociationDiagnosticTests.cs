using System.Globalization;
using Microsoft.CodeAnalysis;
using Xunit;

namespace Frelis.SPO.Tests.Generators;

/// <summary>The build errors of an association declaration (D-83, card P1.F5c.1): one test per rule, and each message in four languages.</summary>
public sealed class AssociationDiagnosticTests
{
    private const string Usings = "using Frelis.SPO.Abstractions.Metadata;\nusing Frelis.SPO.Abstractions.Entities;\nusing System.Collections.Generic;\n";
    private const string CustomerId = "3f2504e0-4f89-11d3-9a0c-0305e82c3301";
    private const string OrderId = "3f2504e0-4f89-11d3-9a0c-0305e82c3302";
    private const string Reference = "[SpoField(1), SpoAssociation(\"Customer-Orders\")] public partial Customer? Customer { get; set; }";
    private const string Collection = "[SpoAssociation(\"Customer-Orders\")] public partial SpoCollection<Order> Orders { get; }";

    private static string Customer(string members = "") =>
        $"[SpoEntity(\"{CustomerId}\")] public partial class Customer : SPOBaseObject {{ {members} }}";

    private static string Order(string members) =>
        $"[SpoEntity(\"{OrderId}\")] public partial class Order : SPOBaseObject {{ {members} }}";

    private static GeneratorRun Run(params string[] code) => GeneratorHarness.Run(Usings + string.Join("\n", code));

    private static Diagnostic Only(GeneratorRun run) => Assert.Single(run.GeneratorDiagnostics);

    private static string Single(GeneratorRun run) => Only(run).Id;

    // The reason of SPO0032 and SPO0050 is resolved when the diagnostic is reported, so the generator runs under each language.
    // CurrentUICulture is per-thread state; it is restored before the test goes on.
    private static void ReasonTranslated(string id, string[] code, string german, string croatian, string spanish)
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            foreach (var (culture, expected) in new[] { ("de", german), ("hr", croatian), ("es", spanish) })
            {
                CultureInfo.CurrentUICulture = new CultureInfo(culture);
                var diagnostic = Run(code).GeneratorDiagnostics.First(d => d.Id == id);
                Assert.Contains(expected, diagnostic.GetMessage(CultureInfo.CurrentUICulture), StringComparison.Ordinal);
            }
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    private static void Translated(GeneratorRun run, string german, string croatian, string spanish)
    {
        var diagnostic = Only(run);
        Assert.Contains(german, diagnostic.GetMessage(new CultureInfo("de")), StringComparison.Ordinal);
        Assert.Contains(croatian, diagnostic.GetMessage(new CultureInfo("hr")), StringComparison.Ordinal);
        Assert.Contains(spanish, diagnostic.GetMessage(new CultureInfo("es")), StringComparison.Ordinal);
    }

    [Fact]
    public void AReferenceAndItsCollectionProduceNoDiagnosticsAndCompile()
    {
        var run = Run(Customer(Collection), Order(Reference + " [SpoKeyOf(nameof(Customer))] public partial System.Guid? CustomerId { get; }"));
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
        Assert.Contains("Associations", string.Concat(run.GeneratedTrees.Select(t => t.ToString())));
    }

    [Fact]
    public void AReferenceWithoutACollectionIsAllowed()
    {
        var run = Run(Customer(), Order(Reference));
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
    }

    [Fact]
    public void TwoCollectionsWithOneNameAreManyToManyAndAllowed()
    {
        var run = Run(
            Customer("[SpoAssociation(\"Customers-Orders\")] public partial SpoCollection<Order> Orders { get; }"),
            Order("[SpoAssociation(\"Customers-Orders\")] public partial SpoCollection<Customer> Customers { get; }"));
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
    }

    [Fact]
    public void AClassMayHoldBothEndsOfAnAssociationWithItself()
    {
        var run = Run(Customer(
            "[SpoField(1), SpoAssociation(\"Parent-Children\")] public partial Customer? Parent { get; set; } "
            + "[SpoAssociation(\"Parent-Children\")] public partial SpoCollection<Customer> Children { get; }"));
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
    }

    // ---- SPO0048: a collection without a reference on the other class ----

    [Fact]
    public void ACollectionWithoutAReferenceOnTheOtherClassIsReported()
    {
        var run = Run(Customer(Collection), Order(""));
        var diagnostic = Only(run);
        Assert.Equal("SPO0048", diagnostic.Id);
        var message = diagnostic.GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains("'Orders'", message, StringComparison.Ordinal);
        Assert.Contains("Customer-Orders", message, StringComparison.Ordinal);
        Assert.Contains("'Order'", message, StringComparison.Ordinal);
        Translated(run, "hat kein anderes Ende", "nema drugi kraj", "no tiene otro extremo");
    }

    [Fact]
    public void ACollectionWhoseReferenceHasAnotherNameIsReported() =>
        Assert.Equal("SPO0048", Single(Run(
            Customer(Collection),
            Order("[SpoField(1), SpoAssociation(\"Other\")] public partial Customer? Customer { get; set; }"))));

    [Fact]
    public void ACollectionWhoseNamedReferencePointsElsewhereIsReported() =>
        Assert.Equal("SPO0048", Single(Run(
            Customer(Collection),
            Order("[SpoField(1), SpoAssociation(\"Customer-Orders\")] public partial Order? Previous { get; set; }"))));

    // ---- SPO0049: two properties of one class with the same association name ----

    [Fact]
    public void TwoPropertiesOfOneClassWithTheSameAssociationNameAreReported()
    {
        var run = Run(Customer(), Order(Reference
            + " [SpoField(2), SpoAssociation(\"Customer-Orders\")] public partial Customer? Payer { get; set; }"));
        var diagnostic = Only(run);
        Assert.Equal("SPO0049", diagnostic.Id);
        var message = diagnostic.GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains("'Payer'", message, StringComparison.Ordinal);
        Assert.Contains("'Customer-Orders'", message, StringComparison.Ordinal);
        Translated(run, "bereits verwendet", "već koristi", "ya usa");
    }

    [Fact]
    public void ThreeEndsOnAClassAssociatedWithItselfAreReported() =>
        Assert.Contains("SPO0049", Run(Customer(
            "[SpoField(1), SpoAssociation(\"Tree\")] public partial Customer? Parent { get; set; } "
            + "[SpoAssociation(\"Tree\")] public partial SpoCollection<Customer> Children { get; } "
            + "[SpoField(2), SpoAssociation(\"Tree\")] public partial Customer? Root { get; set; }")).GeneratorDiagnosticIds);

    [Fact]
    public void TwoCollectionsOfAClassAssociatedWithItselfAreReported() =>
        // Many-to-many joins two classes (P1.F5c.6): with both ends on one class no end knows which side of the link an object is on.
        Assert.Contains("SPO0049", Run(Customer(
            "[SpoAssociation(\"Friends\")] public partial SpoCollection<Customer> Friends { get; } "
            + "[SpoAssociation(\"Friends\")] public partial SpoCollection<Customer> FriendOf { get; }")).GeneratorDiagnosticIds);

    // ---- SPO0029: a type that is not an entity ----

    [Fact]
    public void AReferenceToATypeThatIsNotAnEntityIsReported()
    {
        var run = Run("public partial class Plain { }",
            Order("[SpoField(1), SpoAssociation(\"X\")] public partial Plain? Customer { get; set; }"));
        Assert.Equal("SPO0029", Single(run));
        Translated(run, "keine gültige [SpoEntity]-Klasse", "nije valjana [SpoEntity] klasa", "no es una clase [SpoEntity] válida");
    }

    [Fact]
    public void AnAssociationOnAScalarFieldIsReported() =>
        Assert.Equal("SPO0029", Single(Run(Order("[SpoField(1), SpoAssociation(\"X\")] public partial int Number { get; set; }"))));

    [Fact]
    public void ACollectionOfATypeThatIsNotAnEntityIsReported() =>
        Assert.Equal("SPO0029", Single(Run("public class Plain { }",
            Customer("[SpoAssociation(\"X\")] public partial SpoCollection<Plain> Wrong { get; }"))));

    // ---- SPO0050: [SpoKeyOf] ----

    [Fact]
    public void AKeyPropertyNamingAPropertyThatIsNotAReferenceIsReported()
    {
        string[] code = [Customer(), Order(Reference
            + " [SpoField(2)] public int Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); } [SpoKeyOf(nameof(Number))] public partial System.Guid? CustomerId { get; }")];
        var diagnostic = Only(Run(code));
        Assert.Equal("SPO0050", diagnostic.Id);
        Assert.Contains("'CustomerId'", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Contains("not a reference", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        ReasonTranslated("SPO0050", code, "keine Referenz dieser Klasse", "nije referenca ove klase", "no es una referencia de esta clase");
    }

    [Theory]
    [InlineData("int?")] // not the key type of the target
    [InlineData("System.Guid")] // the reference is nullable, the key property is not
    [InlineData("string?")]
    public void AKeyPropertyOfTheWrongTypeIsReported(string type)
    {
        string[] code = [Customer(), Order(Reference + $" [SpoKeyOf(nameof(Customer))] public partial {type} CustomerId {{ get; }}")];
        var run = Run(code);
        Assert.Equal("SPO0050", Single(run));
        Assert.Contains("key type", Only(run).GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        ReasonTranslated("SPO0050", code, "Schlüsseltyp des Referenzziels", "tip ključa cilja reference", "tipo de clave del destino");
    }

    [Fact]
    public void AKeyPropertyOfARequiredReferenceMustNotBeNullable() =>
        Assert.Equal("SPO0050", Single(Run(Customer(), Order(
            "[SpoField(1), SpoAssociation(\"Customer-Orders\")] public partial Customer Customer { get; set; } "
            + "[SpoKeyOf(nameof(Customer))] public partial System.Guid? CustomerId { get; }"))));

    [Theory]
    [InlineData("[SpoKeyOf(nameof(Customer))] public partial System.Guid? CustomerId { get; set; }")] // a setter
    [InlineData("[SpoKeyOf(nameof(Customer))] public System.Guid? CustomerId { get; }")] // not partial
    [InlineData("[SpoKeyOf(nameof(Customer))] public static partial System.Guid? CustomerId { get; }")]
    public void AKeyPropertyWithASetterOrWithoutPartialIsReported(string member)
    {
        string[] code = [Customer(), Order(Reference + " " + member)];
        Assert.Equal("SPO0050", Single(Run(code)));
        ReasonTranslated("SPO0050", code, "nur mit get", "samo s get", "solo con get");
    }

    [Fact]
    public void ASecondKeyPropertyOfOneReferenceIsReported()
    {
        string[] code = [Customer(), Order(Reference
            + " [SpoKeyOf(nameof(Customer))] public partial System.Guid? CustomerId { get; }"
            + " [SpoKeyOf(nameof(Customer))] public partial System.Guid? CustomerKey { get; }")];
        Assert.Equal("SPO0050", Single(Run(code)));
        ReasonTranslated("SPO0050", code, "bereits eine Schlüsseleigenschaft", "već ima svojstvo ključa", "ya tiene una propiedad de clave");
    }

    // ---- SPO0051: Unique on a collection ----

    [Fact]
    public void UniqueOnACollectionIsReported()
    {
        var run = Run(
            Customer("[SpoAssociation(\"Customer-Orders\", Unique = true)] public partial SpoCollection<Order> Orders { get; }"),
            Order(Reference));
        Assert.Equal("SPO0051", Single(run));
        Translated(run, "Unique gehört zur Referenz", "Unique pripada referenci", "Unique pertenece a la referencia");
    }

    [Fact]
    public void UniqueOnAReferenceIsOneToOne()
    {
        var run = Run(Customer(), Order("[SpoField(1), SpoAssociation(\"Customer-Order\", Unique = true)] public partial Customer? Customer { get; set; }"));
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Contains("IsUnique = true", string.Concat(run.GeneratedTrees.Select(t => t.ToString())), StringComparison.Ordinal);
    }

    // ---- SPO0052: [SpoAssociation] without [SpoField] on a reference ----

    [Fact]
    public void AReferenceWithoutAFieldNumberIsReported()
    {
        var run = Run(Customer(), Order("[SpoAssociation(\"Customer-Orders\")] public partial Customer? Customer { get; set; }"));
        Assert.Equal("SPO0052", run.GeneratorDiagnosticIds.Single());
        Translated(run, "braucht [SpoField]", "treba [SpoField]", "necesita [SpoField]");
    }

    // ---- SPO0053: a reference whose target key type is not known ----

    [Fact]
    public void AReferenceToAnEntityWhoseKeyTypeIsNotKnownIsReported()
    {
        // D-110: a class without a framework level is SPO0010 itself; as a target its key type cannot be told.
        var run = Run(
            "[SpoEntity(\"" + CustomerId + "\")] public partial class Customer { [SpoField(1)] public System.Guid Key { get; set; } }",
            Order(Reference));
        Assert.Equal(["SPO0010", "SPO0053"], run.GeneratorDiagnosticIds.Order());
        var diagnostic = run.GeneratorDiagnostics.Single(d => d.Id == "SPO0053");
        Assert.Contains("Schlüsseltyp nicht bestimmt werden kann", diagnostic.GetMessage(new CultureInfo("de")), StringComparison.Ordinal);
        Assert.Contains("tip ključa ne može odrediti", diagnostic.GetMessage(new CultureInfo("hr")), StringComparison.Ordinal);
        Assert.Contains("tipo de clave no se puede determinar", diagnostic.GetMessage(new CultureInfo("es")), StringComparison.Ordinal);
    }

    [Fact]
    public void ACollectionOfAnEntityWhoseKeyTypeIsNotKnownIsReported()
    {
        var run = Run(
            Customer("[SpoAssociation(\"X\")] public partial SpoCollection<Loose> Items { get; }"),
            "[SpoEntity(\"" + OrderId + "\")] public partial class Loose { }");
        Assert.Contains("SPO0053", run.GeneratorDiagnosticIds);
    }

    // ---- SPO0025 and SPO0032: the declaration itself ----

    [Fact]
    public void AReferenceThatIsNotPartialIsReported()
    {
        var run = Run(Customer(), Order("[SpoField(1), SpoAssociation(\"X\")] public Customer? Customer { get; set; }"));
        Assert.Contains("SPO0025", run.GeneratorDiagnosticIds);
    }

    [Fact]
    public void ACollectionThatIsNotPartialIsReported() =>
        Assert.Equal("SPO0025", Single(Run(
            Customer("[SpoAssociation(\"Customer-Orders\")] public SpoCollection<Order> Orders { get; } = null!;"), Order(Reference))));

    [Theory]
    [InlineData("[SpoAssociation(\"Customer-Orders\")] public partial SpoCollection<Order> Orders { get; set; }", "getter and no setter")]
    [InlineData("[SpoAssociation(\"Customer-Orders\")] public static partial SpoCollection<Order> Orders { get; }", "instance property")]
    [InlineData("[SpoField(1), SpoAssociation(\"Customer-Orders\")] public partial SpoCollection<Order> Orders { get; }", "takes no [SpoField]")]
    [InlineData("[SpoAggregated] public partial SpoCollection<Order> Orders { get; }", "[SpoAggregated] needs [SpoAssociation]")]
    [InlineData("[SpoAssociation(\"\")] public partial SpoCollection<Order> Orders { get; }", "must not be empty")]
    public void AnInvalidDeclarationIsReportedWithItsReason(string member, string reason)
    {
        var run = Run(Customer(member), Order(Reference));
        var diagnostic = run.GeneratorDiagnostics.First(d => d.Id == "SPO0032");
        Assert.Contains(reason, diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public void AssociationAndKeyOfOnOnePropertyAreReported()
    {
        string[] code = [Customer(), Order(Reference
            + " [SpoKeyOf(nameof(Customer)), SpoAssociation(\"Other\")] public partial System.Guid? CustomerId { get; }")];
        var diagnostic = Run(code).GeneratorDiagnostics.First(d => d.Id == "SPO0032");
        Assert.Contains("both [SpoAssociation] and [SpoKeyOf]", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        ReasonTranslated("SPO0032", code, "sowohl [SpoAssociation] als auch [SpoKeyOf]", "i [SpoAssociation] i [SpoKeyOf]", "tanto [SpoAssociation] como [SpoKeyOf]");
    }

    [Fact]
    public void ADiagnosticSuppressesGeneratedCodeOfThatEntityOnly()
    {
        var run = Run(Customer(Collection), Order(""));
        Assert.Single(run.GeneratedTrees); // Order is generated, Customer (the collection without a reference) is not
    }
}
