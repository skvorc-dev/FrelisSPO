using System.Globalization;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Frelis.SPO.Abstractions.Metadata;
using Xunit;

namespace Frelis.SPO.Tests.Generators;

/// <summary>
/// A reference as a member of <c>[SpoIndex]</c> and the opt-out of its default index (card P1.F8.7): the reference or its
/// <c>[SpoKeyOf]</c> view names the column, both together are the column twice, a collection has no column.
/// </summary>
public sealed class ReferenceIndexDiagnosticTests
{
    private const string Id1 = "3f2504e0-4f89-11d3-9a0c-0305e82c3301";
    private const string Id2 = "3f2504e0-4f89-11d3-9a0c-0305e82c3302";

    private static string Source(string indexAttributes, string associationArguments = "") => $$"""
        using Frelis.SPO.Abstractions.Entities;
        using Frelis.SPO.Abstractions.Metadata;
        namespace Shop.Model;
        {{indexAttributes}}
        [SpoEntity("{{Id1}}")]
        public partial class Contact : SPOBaseObject
        {
            [SpoField(1), SpoAssociation("Partner-Contacts"{{associationArguments}})] public partial Partner? Partner { get; set; }
            [SpoKeyOf(nameof(Partner))] public partial System.Guid? PartnerId { get; }
            [SpoField(2)] public int Code { get => field; set => SetPropertyValue(nameof(Code), ref field, value); }
        }
        [SpoEntity("{{Id2}}")]
        public partial class Partner : SPOBaseObject
        {
            [SpoAssociation("Partner-Contacts")] public partial SpoCollection<Contact> Contacts { get; }
        }
        public static class Probe { public static EntityMetadata Get() => Contact.SpoMetadata; }
        """;

    private static EntityMetadata Probe(GeneratorRun run)
    {
        using var stream = new MemoryStream();
        var emit = run.Output.Emit(stream);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));
        return Assembly.Load(stream.ToArray()).GetType("Shop.Model.Probe")!.GetMethod("Get")!.CreateDelegate<Func<EntityMetadata>>()();
    }

    [Theory]
    [InlineData("", true)]
    [InlineData(", ForeignKey = false", false)]
    public void TheDefaultAndOptOutAreCarriedByTheStoredReference(string arguments, bool expected)
    {
        var run = GeneratorHarness.Run(Source(string.Empty, arguments));
        Assert.Empty(run.GeneratorDiagnostics);
        var reference = Assert.Single(Probe(run).Associations);
        Assert.Equal(expected, reference.HasForeignKeyConstraint);
        Assert.True(reference.HasIndex);
    }

    [Fact]
    public void TheInverseCollectionCannotSuppressAConstraintItDoesNotDeclare()
    {
        var source = Source(string.Empty).Replace(
            "[SpoAssociation(\"Partner-Contacts\")] public partial SpoCollection",
            "[SpoAssociation(\"Partner-Contacts\", ForeignKey = false)] public partial SpoCollection",
            StringComparison.Ordinal);

        var diagnostic = Assert.Single(GeneratorHarness.Run(source).GeneratorDiagnostics);
        Assert.Equal("SPO0202", diagnostic.Id);
    }

    [Fact]
    public void AReferenceWithoutAFieldCannotOptOutOfAConstraint()
    {
        var source = Source(string.Empty, ", ForeignKey = false").Replace("[SpoField(1), SpoAssociation", "[SpoAssociation", StringComparison.Ordinal)
            .Replace("[SpoKeyOf(nameof(Partner))] public partial System.Guid? PartnerId { get; }", string.Empty, StringComparison.Ordinal);

        Assert.Contains(GeneratorHarness.Run(source).GeneratorDiagnostics, diagnostic => diagnostic.Id == "SPO0202");
    }

    [Theory]
    [InlineData("nameof(Contact.Partner)")]
    [InlineData("nameof(Contact.PartnerId)")]
    public void TheReferenceAndItsKeyViewAreTheSameMemberAndTheColumnIsTheReferencesField(string member)
    {
        var run = GeneratorHarness.Run(Source($"[SpoIndex({member}, nameof(Contact.Code), Unique = true, Condition = SpoIndexCondition.NotDeleted)]"));

        Assert.Empty(run.GeneratorDiagnostics);
        var index = Assert.Single(Probe(run).Indexes);
        Assert.Equal([1, 2], index.FieldNumbers);
        Assert.True(index.IsUnique);
        Assert.Equal(SpoIndexCondition.NotDeleted, index.Condition);
    }

    [Theory]
    [InlineData("nameof(Contact.Partner), nameof(Contact.PartnerId)")]
    [InlineData("nameof(Contact.PartnerId), nameof(Contact.Partner)")]
    public void TheReferenceAndItsKeyViewTogetherAreTheColumnTwiceSpo0056(string members)
    {
        var run = GeneratorHarness.Run(Source($"[SpoIndex({members})]"));

        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("SPO0056", diagnostic.Id);
        Assert.Contains("'Partner'", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public void ACollectionHasNoColumnAndIsSpo0093()
    {
        var source = Source(string.Empty).Replace("[SpoEntity(\"" + Id2 + "\")]", "[SpoIndex(nameof(Contacts))]\n[SpoEntity(\"" + Id2 + "\")]", StringComparison.Ordinal);

        var diagnostic = Assert.Single(GeneratorHarness.Run(source).GeneratorDiagnostics);

        Assert.Equal("SPO0093", diagnostic.Id);
        Assert.Contains("'Contacts'", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("en", "names the collection")]
    [InlineData("de", "nennt die Sammlung")]
    [InlineData("es", "nombra la colección")]
    [InlineData("hr", "navodi kolekciju")]
    public void TheCollectionMessageIsInFourLanguages(string culture, string text)
    {
        var source = Source(string.Empty).Replace("[SpoEntity(\"" + Id2 + "\")]", "[SpoIndex(nameof(Contacts))]\n[SpoEntity(\"" + Id2 + "\")]", StringComparison.Ordinal);

        var diagnostic = Assert.Single(GeneratorHarness.Run(source).GeneratorDiagnostics);

        Assert.Contains(text, diagnostic.GetMessage(new CultureInfo(culture)), StringComparison.Ordinal);
    }

    [Fact]
    public void ASecondNameOfAnUnknownMemberStaysSpo0055()
    {
        var diagnostic = Assert.Single(GeneratorHarness.Run(Source("[SpoIndex(nameof(Contact.Partner), \"Missing\")]")).GeneratorDiagnostics);

        Assert.Equal("SPO0055", diagnostic.Id);
    }

    [Fact]
    public void IndexFalseIsInTheAssociationMetadataAndTheDefaultIsAnIndex()
    {
        var off = Assert.Single(Probe(GeneratorHarness.Run(Source(string.Empty, ", Index = false"))).Associations);
        var on = Assert.Single(Probe(GeneratorHarness.Run(Source(string.Empty))).Associations);

        Assert.False(off.HasIndex);
        Assert.True(on.HasIndex);
    }

    [Fact]
    public void IndexFalseOnAUniqueReferenceIsSpo0094()
    {
        var diagnostic = Assert.Single(GeneratorHarness.Run(Source(string.Empty, ", Unique = true, Index = false")).GeneratorDiagnostics);

        Assert.Equal("SPO0094", diagnostic.Id);
        Assert.Contains("'Partner'", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public void IndexFalseOnACollectionIsSpo0094()
    {
        var source = Source(string.Empty).Replace("[SpoAssociation(\"Partner-Contacts\")] public partial SpoCollection", "[SpoAssociation(\"Partner-Contacts\", Index = false)] public partial SpoCollection", StringComparison.Ordinal);

        var diagnostic = Assert.Single(GeneratorHarness.Run(source).GeneratorDiagnostics);

        Assert.Equal("SPO0094", diagnostic.Id);
    }
}
