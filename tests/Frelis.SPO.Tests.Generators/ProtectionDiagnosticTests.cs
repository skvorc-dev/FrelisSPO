using System.Globalization;
using Microsoft.CodeAnalysis;
using Xunit;

namespace Frelis.SPO.Tests.Generators;

/// <summary>Every generator error of personal and confidential fields (card P1.F16.1, SPO0108–SPO0119), in four languages.</summary>
public sealed class ProtectionDiagnosticTests
{
    private const string Usings = """
        using System;
        using Frelis.SPO.Abstractions.Entities;
        using Frelis.SPO.Abstractions.Metadata;
        namespace Shop.Model;

        """;

    private static string Id(int n) => $"3f2504e0-4f89-11d3-9a0c-0305e82c3a{n:d2}";

    // A data subject, and a class that carries the members and class attributes of one case.
    private static string Source(string members, string classAttributes = "", string others = "") => Usings + $$"""
        [SpoEntity("{{Id(1)}}"), SpoDataSubject] public partial class Customer : SPOBaseObject { }
        {{classAttributes}}[SpoEntity("{{Id(2)}}")]
        public partial class Invoice : SPOBaseObject
        {
            {{members}}
        }
        {{others}}
        """;

    private const string ToCustomer = "[SpoField(1), SpoAssociation(\"Of\")] public partial Customer? Customer { get; set; }\n";

    private static IReadOnlyList<Diagnostic> Run(string source) => GeneratorHarness.Run(source).GeneratorDiagnostics;

    private static Diagnostic Single(string source, string id) => Assert.Single(Run(source), d => d.Id == id);

    private static string Case(string id) => id switch
    {
        "SPO0108" => Source(ToCustomer + "[SpoGdpr] public new Guid Id { get; set; }"),
        "SPO0109" => Source("[SpoField(1), SpoAssociation(\"Of\"), SpoGdpr] public partial Customer? Customer { get; set; }"),
        "SPO0110" => Source(ToCustomer + "[SpoField(2), SpoSequential, SpoPrivacy] public long Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }"),
        "SPO0111" => Source("[SpoField(1), SpoPrivacy] public TimeOnly Opens { get => field; set => SetPropertyValue(nameof(Opens), ref field, value); }"),
        "SPO0112" => Source("[SpoField(1), SpoPrivacy(Searchable = true, Normalize = SpoNormalize.Trim)] public int Badge { get => field; set => SetPropertyValue(nameof(Badge), ref field, value); }"),
        "SPO0113" => Source(ToCustomer + "[SpoField(2), SpoGdpr, SpoPrivacy] public string? Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); }"),
        "SPO0114" => Source("[SpoField(1), SpoPrivacy(Retain = true)] public string? Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); }"),
        "SPO0115" => Source("", others: "[SpoDataSubject] public class Visitor { }"),
        "SPO0116" => Source(ToCustomer + "[SpoField(2), SpoGdpr(SubjectVia = \"Buyer\")] public string? Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); }"),
        "SPO0117" => Source("[SpoField(1), SpoPrivacy] public string? Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); }", "[SpoIndex(nameof(Note))]"),
        "SPO0118" => Source("[SpoField(1), SpoGdpr] public string? Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); }"),
        "SPO0119" => Source(ToCustomer + "[SpoField(2), SpoAssociation(\"Pays\")] public partial Customer? Payer { get; set; }\n"
            + "[SpoField(3), SpoGdpr] public string? Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); }"),
        _ => throw new ArgumentOutOfRangeException(nameof(id)),
    };

    public static TheoryData<string> Ids =>
        ["SPO0108", "SPO0109", "SPO0110", "SPO0111", "SPO0112", "SPO0113", "SPO0114", "SPO0115", "SPO0116", "SPO0117", "SPO0118", "SPO0119"];

    private static string[] Messages(string id)
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            return [.. new[] { "en", "de", "es", "hr" }.Select(culture =>
            {
                CultureInfo.CurrentUICulture = new CultureInfo(culture);
                var found = Single(Case(id), id);
                return found.Descriptor.Title.ToString(CultureInfo.CurrentUICulture) + "|" + found.GetMessage(CultureInfo.CurrentUICulture);
            })];
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    [Theory]
    [MemberData(nameof(Ids))]
    public void EveryErrorHasItsOwnTextInFourLanguages(string id)
    {
        var diagnostic = Single(Case(id), id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);

        var texts = Messages(id);

        Assert.Equal(4, texts.Distinct(StringComparer.Ordinal).Count());
        // Every language has both texts, names the class and leaves no placeholder unfilled.
        Assert.All(texts, text =>
        {
            Assert.DoesNotContain("{0}", text, StringComparison.Ordinal);
            Assert.DoesNotContain("{1}", text, StringComparison.Ordinal);
            Assert.DoesNotContain("{2}", text, StringComparison.Ordinal);
            Assert.DoesNotContain("SPO0", text.Split('|')[0], StringComparison.Ordinal);
            Assert.Contains(id == "SPO0115" ? "Visitor" : "Invoice", text, StringComparison.Ordinal);
        });
    }

    [Theory]
    [MemberData(nameof(Ids))]
    public void ACaseReportsOnlyItsOwnProtectionError(string id)
    {
        var mine = Run(Case(id)).Select(d => d.Id).Where(d => string.CompareOrdinal(d, "SPO0108") >= 0).ToList();

        Assert.Equal([id], mine);
    }

    [Theory]
    [InlineData("[SpoAssociation(\"Of\"), SpoPrivacy] public partial SpoCollection<Line> Lines { get; }")]
    [InlineData("[SpoField(1), SpoAssociation(\"Of2\")] public partial Customer? Customer { get; set; }\n[SpoKeyOf(nameof(Customer)), SpoPrivacy] public partial Guid? CustomerId { get; }")]
    public void ACollectionAndAKeyPropertyCannotBeProtected(string members)
    {
        var source = Source(members, others: $$"""
            [SpoEntity("{{Id(3)}}")] public partial class Line : SPOBaseObject { [SpoField(1), SpoAssociation("Of")] public partial Invoice? Invoice { get; set; } }
            """);

        Single(source, "SPO0109");
    }

    [Theory]
    [InlineData("[SpoField(1), SpoPrivacy] public int Year { get => field; set => SetPropertyValue(nameof(Year), ref field, value); }\n[SpoField(2), SpoSequential(SeriesBy = [nameof(Year)])] public long Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }")]
    [InlineData("[SpoField(1), SpoPrivacy] public int Year { get => field; set => SetPropertyValue(nameof(Year), ref field, value); }\n[SpoField(2), SpoSequential(SeriesBy = [nameof(Year)])] public long First { get => field; set => SetPropertyValue(nameof(First), ref field, value); }\n"
        + "[SpoField(3), SpoSequential(SeriesBy = [nameof(Year)])] public long Second { get => field; set => SetPropertyValue(nameof(Second), ref field, value); }")]
    public void ASeriesFieldCannotBeProtected(string members)
    {
        var found = Run(Source(members)).Where(d => d.Id == "SPO0110").ToList();

        Assert.NotEmpty(found);
        Assert.All(found, d => Assert.Contains("Invoice.Year", d.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal));
    }

    [Fact]
    public void AnInheritedSeriesFieldCannotBeProtected()
    {
        var source = Usings + $$"""
            [SpoBaseClass] public abstract partial class Dated : SPOBaseObject { [SpoField(1), SpoPrivacy] public int Year { get => field; set => SetPropertyValue(nameof(Year), ref field, value); } }
            [SpoEntity("{{Id(1)}}")] public partial class Invoice : Dated { [SpoField(2), SpoSequential(SeriesBy = [nameof(Year)])] public long Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); } }
            """;

        Assert.Contains("Invoice.Year", Single(source, "SPO0110").GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public void AComplexValueTypeAndItsMembersCannotBeProtected()
    {
        const string values = "[SpoValueType] public readonly partial record struct Address([property: SpoField(1)] string City);\n"
            + "[SpoValueType] public readonly partial record struct Contact([property: SpoField(1), SpoPrivacy] string Phone);";

        var whole = Single(Source("[SpoField(1), SpoPrivacy] public Address Home { get => field; set => SetPropertyValue(nameof(Home), ref field, value); }", others: values), "SPO0111");
        var member = Single(Source("[SpoField(1)] public Contact Reach { get => field; set => SetPropertyValue(nameof(Reach), ref field, value); }", others: values), "SPO0111");

        Assert.Contains("Invoice.Home", whole.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Contains("Invoice.Reach.Phone", member.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public void ADataSubjectBaseClassIsNoDataSubject() =>
        Single(Usings + "[SpoBaseClass, SpoDataSubject] public abstract partial class Persona : SPOBaseObject { }", "SPO0115");

    [Theory]
    // A name that is not a property, a property that is not a reference, a reference that leads nowhere.
    [InlineData("Buyer")]
    [InlineData("Note")]
    [InlineData("Place")]
    public void AnUnknownSubjectViaIsReported(string via)
    {
        var source = Source(ToCustomer + "[SpoField(2), SpoAssociation(\"At\")] public partial Place? Place { get; set; }\n"
            + $"[SpoField(3), SpoGdpr(SubjectVia = \"{via}\")] public string? Note {{ get => field; set => SetPropertyValue(nameof(Note), ref field, value); }}",
            others: $"[SpoEntity(\"{Id(3)}\")] public partial class Place : SPOBaseObject {{ }}");

        Assert.Equal("SPO0116", Assert.Single(Run(source)).Id);
    }

    [Fact]
    public void ASubjectViaThatStillHasTwoPathsIsAmbiguous()
    {
        var source = Source(
            "[SpoField(1), SpoAssociation(\"At\")] public partial Order? Order { get; set; }\n[SpoField(2), SpoGdpr(SubjectVia = nameof(Order))] public string? Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); }",
            others: $$"""
            [SpoEntity("{{Id(3)}}")]
            public partial class Order : SPOBaseObject
            {
                [SpoField(1), SpoAssociation("Buys")] public partial Customer? Buyer { get; set; }
                [SpoField(2), SpoAssociation("Pays")] public partial Customer? Payer { get; set; }
            }
            """);

        Assert.Equal("SPO0116", Assert.Single(Run(source)).Id);
    }

    [Fact]
    public void ADataSubjectTakesNoSubjectVia()
    {
        var source = Usings + $$"""
            [SpoEntity("{{Id(1)}}"), SpoDataSubject]
            public partial class Employee : SPOBaseObject
            {
                [SpoField(1), SpoAssociation("Manages")] public partial Employee? Manager { get; set; }
                [SpoField(2), SpoGdpr(SubjectVia = nameof(Manager))] public string? Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); }
            }
            """;

        Assert.Equal("SPO0116", Assert.Single(Run(source)).Id);
    }

    [Fact]
    public void AFourthReferenceIsNoPath()
    {
        var source = Source("[SpoField(1), SpoAssociation(\"a\")] public partial A? A { get; set; }\n[SpoField(2), SpoGdpr] public string? Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); }",
            others: $$"""
            [SpoEntity("{{Id(3)}}")] public partial class A : SPOBaseObject { [SpoField(1), SpoAssociation("b")] public partial B? B { get; set; } }
            [SpoEntity("{{Id(4)}}")] public partial class B : SPOBaseObject { [SpoField(1), SpoAssociation("c")] public partial C? C { get; set; } }
            [SpoEntity("{{Id(5)}}")] public partial class C : SPOBaseObject { [SpoField(1), SpoAssociation("d")] public partial Customer? Customer { get; set; } }
            """);

        Assert.Equal("SPO0118", Assert.Single(Run(source)).Id);
    }

    [Fact]
    public void SeveralPathsAreNamed()
    {
        var message = Single(Case("SPO0119"), "SPO0119").GetMessage(CultureInfo.InvariantCulture);

        Assert.Contains("(Customer; Payer)", message, StringComparison.Ordinal);
    }

    private static string Documents(string parentMembers, string childMembers) => Usings + $$"""
        [SpoEntity("{{Id(1)}}"), SpoDataSubject] public partial class Customer : SPOBaseObject { }
        [SpoEntity("{{Id(2)}}")] public partial class Document : SPOBaseObject { {{parentMembers}} [SpoField(1), SpoGdpr] public string? Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); } }
        [SpoEntity("{{Id(3)}}"), SpoMapInheritance(SpoInheritance.ParentTable)] public partial class Invoice : Document { {{childMembers}} }
        """;

    [Fact]
    public void AFieldTheParentReportsIsNotReportedAgainForItsDerivedClass()
    {
        var found = Assert.Single(Run(Documents("", "")));

        Assert.Equal("SPO0118", found.Id);
        Assert.Contains("Shop.Model.Document", found.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public void ADerivedClassThatAddsASecondPathIsReportedItself()
    {
        var found = Assert.Single(Run(Documents(
            "[SpoField(2), SpoAssociation(\"Of\")] public partial Customer? Customer { get; set; }",
            "[SpoField(3), SpoAssociation(\"Pays\")] public partial Customer? Payer { get; set; }")));

        Assert.Equal("SPO0119", found.Id);
        Assert.Contains("Shop.Model.Invoice", found.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public void AnIndexOnASearchableAndAPlainFieldIsAccepted()
    {
        var source = Source("[SpoField(1), SpoPrivacy(Searchable = true)] public string? Code { get => field; set => SetPropertyValue(nameof(Code), ref field, value); }\n[SpoField(2)] public int Year { get => field; set => SetPropertyValue(nameof(Year), ref field, value); }",
            "[SpoIndex(nameof(Year), nameof(Code))]");

        Assert.DoesNotContain(Run(source), d => d.Id == "SPO0117");
    }

    // Card P1.F5d.11: a file property may carry the attributes; what a file's content cannot honour stays SPO0109.
    [Theory]
    [InlineData("[SpoField(5), SpoAssociation(\"Scan\"), SpoGdpr] public partial Frelis.SPO.Abstractions.Files.SpoFile? Scan { get; set; }")]
    [InlineData("[SpoField(5), SpoAssociation(\"Scan\"), SpoPrivacy] public partial Frelis.SPO.Abstractions.Files.SpoImage? Scan { get; set; }")]
    [InlineData("[SpoField(5), SpoAssociation(\"Scan\"), SpoGdpr(Retain = true)] public partial Frelis.SPO.Abstractions.Files.SpoFile? Scan { get; set; }")]
    public void AFilePropertyMayBeProtected(string member) =>
        Assert.DoesNotContain(Run(Source(ToCustomer + member)), d => string.CompareOrdinal(d.Id, "SPO0108") >= 0 && string.CompareOrdinal(d.Id, "SPO0119") <= 0);

    [Theory]
    [InlineData("[SpoField(5), SpoAssociation(\"Scan\"), SpoPrivacy(Searchable = true)] public partial Frelis.SPO.Abstractions.Files.SpoFile? Scan { get; set; }")]
    [InlineData("[SpoField(5), SpoAssociation(\"Scan\"), SpoGdpr(Purpose = \"Hr\")] public partial Frelis.SPO.Abstractions.Files.SpoFile? Scan { get; set; }")]
    [InlineData("[SpoField(5), SpoAssociation(\"Scan\"), SpoGdpr(Purpose = \"Hr\", Retention = \"P1Y\")] public partial Frelis.SPO.Abstractions.Files.SpoFile? Scan { get; set; }")]
    [InlineData("[SpoField(5), SpoAssociation(\"Scan2\")] public partial Frelis.SPO.Abstractions.Files.SpoFile? Scan { get; set; }\n[SpoKeyOf(nameof(Scan)), SpoPrivacy] public partial Guid? ScanId { get; }")]
    public void WhatAFilesContentCannotHonourStaysRefused(string member) =>
        Assert.Contains(Run(Source(ToCustomer + member)), d => d.Id == "SPO0109");

    [Fact]
    public void AFilePropertyWithoutAPathToASubjectIsTheMissingPathError() =>
        Single(Source("[SpoField(5), SpoAssociation(\"Scan\"), SpoGdpr] public partial Frelis.SPO.Abstractions.Files.SpoFile? Scan { get; set; }"), "SPO0118");
}
