using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>A word in the Croatian alphabet, a title in the Unicode order, and a code unique whatever its case.</summary>
[SpoEntity("c4e1a7d2-5b3f-4c8e-9a6d-7f2b1e0c3d95")]
[SpoIndex(nameof(Code), Unique = true)]
public partial class CcWord : SPOBaseObject
{
    [SpoField(1)][SpoCollation("hr-HR")][SpoMaxLength(100)] public string Word { get => field; set => SetPropertyValue(nameof(Word), ref field, value); } = "";
    [SpoField(2)][SpoCollation(SpoCollationAttribute.Unicode)][SpoMaxLength(100)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";
    [SpoField(3)][SpoCollation("hr-HR", IgnoreCase = true)][SpoMaxLength(100)] public string Code { get => field; set => SetPropertyValue(nameof(Code), ref field, value); } = "";
    [SpoField(4)][SpoMaxLength(100)] public string Plain { get => field; set => SetPropertyValue(nameof(Plain), ref field, value); } = "";
}

public sealed class CollationConformanceModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [CcWord.SpoMetadata];
}

/// <summary>A culture SQL Server has no Windows collation for in FrankenSPO's list (SPO1237 there).</summary>
[SpoEntity("d5f2b8e3-6c4a-4d9f-8b7e-8a3c2f1d4ea6")]
public partial class CcJapanese : SPOLiteObject<int>
{
    [SpoField(1)][SpoCollation("ja-JP")] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

public sealed class CollationJapaneseModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [CcJapanese.SpoMetadata];
}

/// <summary>
/// Declared collations on every provider (D-154, cards P1.F18.12 and P1.F18.20): the Croatian order, the Unicode order, a case-insensitive
/// unique index and equality, and string matches that stay ordinal on a collated column.
/// </summary>
public abstract class CollationConformanceTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private ISpoObjectSpace Open(SpoSchemaMode mode = SpoSchemaMode.CreateOrCheck) =>
        Open(new SpoModelBuilder().AddModule<CollationConformanceModule>().UseSchemaMode(mode).Build(NewProvider()));

    private void Add(params string[] words)
    {
        using var space = Open();
        var i = 0;
        foreach (var word in words)
        {
            var item = space.CreateObject<CcWord>();
            item.Word = word;
            item.Title = word;
            item.Plain = word;
            item.Code = "code-" + i++.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        space.CommitChanges();
    }

    [ConformanceFact]
    public void TheCroatianOrderPutsTheLettersWithDiacriticsAndDzAfterTheirBaseLetters()
    {
        Add("ž", "z", "š", "s", "đ", "dž", "d", "ć", "č", "c");

        using var space = Open();
        var order = space.Query<CcWord>().OrderBy(x => x.Word).Select(x => x.Word).ToList();

        Assert.Equal(["c", "č", "ć", "d", "dž", "đ", "s", "š", "z", "ž"], order);
    }

    [ConformanceFact]
    public void TheUnicodeOrderSortsLettersWithDiacriticsAsVariantsOfTheirBaseLetters()
    {
        Add("Zorro", "Čarobnjak", "Dune", "cesta");

        using var space = Open();
        var order = space.Query<CcWord>().OrderBy(x => x.Title).Select(x => x.Title).ToList();
        var plain = space.Query<CcWord>().OrderBy(x => x.Plain).Select(x => x.Plain).ToList();

        Assert.Equal(["Čarobnjak", "cesta", "Dune", "Zorro"], order);
        Assert.Equal(["Dune", "Zorro", "cesta", "Čarobnjak"], plain); // a column without a collation stays ordinal
    }

    [ConformanceFact]
    public void AUniqueIndexThatIgnoresCaseRefusesTheSameWordInLowerCase()
    {
        using (var space = Open())
        {
            space.CreateObject<CcWord>().Code = "ČOKOLADA";
            space.CommitChanges();
        }

        using var again = Open();
        again.CreateObject<CcWord>().Code = "čokolada";
        Assert.Throws<SpoUniqueViolationException>(() => again.CommitChanges());
    }

    [ConformanceFact]
    public void EqualityOnAColumnThatIgnoresCaseFindsTheWordInAnyCaseButNotWithoutItsAccents()
    {
        using (var space = Open())
        {
            space.CreateObject<CcWord>().Code = "ČOKOLADA";
            space.CommitChanges();
        }

        using var read = Open();
        Assert.Equal("ČOKOLADA", read.Query<CcWord>().Single(x => x.Code == "čokolada").Code);
        Assert.Equal(0, read.Query<CcWord>().Count(x => x.Code == "cokolada"));
    }

    [ConformanceFact]
    public void AStringMatchOnAColumnThatIgnoresCaseStaysOrdinal()
    {
        using (var space = Open())
        {
            space.CreateObject<CcWord>().Code = "ČOKOLADA";
            space.CommitChanges();
        }

        using var read = Open();
        Assert.Equal(1, read.Query<CcWord>().Count(x => x.Code.StartsWith("ČOK")));
        Assert.Equal(0, read.Query<CcWord>().Count(x => x.Code.StartsWith("čok")));
        Assert.Equal(0, read.Query<CcWord>().Count(x => x.Code.Contains("kol")));
        Assert.Equal(1, read.Query<CcWord>().Count(x => x.Code.EndsWith("ADA")));
    }

    [ConformanceFact]
    public void AnOrderByADeclaredCultureSortsAColumnWithoutACollationInThatOrder()
    {
        Add("ž", "z", "š", "s", "đ", "dž", "d", "ć", "č", "c");

        using var space = Open();
        var croatian = System.Globalization.CultureInfo.GetCultureInfo("hr-HR");
        var ascending = space.Query<CcWord>().OrderBy(x => x.Plain, StringComparer.Create(croatian, false)).Select(x => x.Plain).ToList();
        var descending = space.Query<CcWord>().OrderByDescending(x => x.Plain, StringComparer.Create(croatian, true)).Select(x => x.Plain).ToList();

        Assert.Equal(["c", "č", "ć", "d", "dž", "đ", "s", "š", "z", "ž"], ascending);
        Assert.Equal(["ž", "z", "š", "s", "đ", "dž", "d", "ć", "č", "c"], descending);
    }

    [ConformanceFact]
    public void AnOrderByACultureTheModelDoesNotDeclareIsRefused()
    {
        using var space = Open();

        var refused = Assert.Throws<Frelis.SPO.Core.ObjectSpace.SpoObjectSpaceException>(() =>
            space.Query<CcWord>().OrderBy(x => x.Plain, StringComparer.Create(System.Globalization.CultureInfo.GetCultureInfo("sl-SI"), false)).ToList());

        Assert.Equal(Frelis.SPO.Core.ObjectSpace.SpoObjectSpaceException.OrderingCollationNotDeclared, refused.Code);
    }

    [ConformanceFact]
    public void CheckOnlyAcceptsTheDatabaseItCreated()
    {
        Add("a");

        using var space = Open(SpoSchemaMode.CheckOnly);
        Assert.Single(space.Query<CcWord>().ToList());
    }
}
