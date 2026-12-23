#pragma warning disable SPO0047 // The evaluator tests check objects on their own, without an ObjectSpace: every 'new' on an entity class here is on purpose.
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Text;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Text;

[SpoEntity("9e3fab5c-c4d7-4c6b-9f90-5bac4d2e7f64")]
public partial class TcWord : SPOBaseObject
{
    [SpoField(1)][SpoCollation("hr-HR", IgnoreCase = true)] public string Code { get => field; set => SetPropertyValue(nameof(Code), ref field, value); } = "";
    [SpoField(2)][SpoCollation("hr-HR")] public string Word { get => field; set => SetPropertyValue(nameof(Word), ref field, value); } = "";
    [SpoField(3)] public string Plain { get => field; set => SetPropertyValue(nameof(Plain), ref field, value); } = "";
}

public sealed class TcWordModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [TcWord.SpoMetadata];
}

/// <summary>The FrankenSPO collations (D-154): order, case rule, names that are safe as SQL, and the same answer in memory as in SQL.</summary>
public sealed class TextCollationTests
{
    private static TextCollation Resolve(string name, bool ignoreCase = false) => TextCollation.TryResolve(name, ignoreCase, invariantGlobalization: false)!;

    [Fact]
    public void CroatianOrdersTheLettersWithDiacriticsAndDzAfterTheirBaseLetters()
    {
        string[] expected = ["c", "č", "ć", "d", "dž", "đ", "s", "š", "z", "ž"];

        Assert.Equal(expected, expected.Reverse().Order(Comparer<string>.Create(Resolve("hr-HR").Comparison)));
    }

    [Fact]
    public void TextsTheOrderCannotTellApartAreOrderedSoTheOrderIsTotal()
    {
        var unicode = Resolve("unicode");

        Assert.NotEqual(0, unicode.Compare("a", "A"));
        Assert.Equal(-unicode.Compare("a", "A"), unicode.Compare("A", "a"));
        Assert.Equal(0, unicode.Compare("a", "a"));
        Assert.True(unicode.Compare("Čarobnjak", "Dune") < 0);
        Assert.True(unicode.Compare(null, "a") < 0);
    }

    [Fact]
    public void IgnoringCaseMakesOnlyTheCaseEqualNotTheAccents()
    {
        var code = Resolve("hr-HR", ignoreCase: true);

        Assert.Equal(0, code.Compare("ČOKOLADA", "čokolada"));
        Assert.Equal(0, code.Compare("DžEP", "džep"));
        Assert.NotEqual(0, code.Compare("cokolada", "čokolada"));
        Assert.NotEqual(0, code.Compare("ćokolada", "čokolada"));
    }

    [Fact]
    public void TheVersionNamesTheCollationDataOfThisProcess()
    {
        Assert.Matches("^[0-9]+/[0-9a-f-]{36}$", Resolve("hr-HR").Version);
        Assert.Same(Resolve("hr-HR"), Resolve("hr-HR"));
    }

    [Theory]
    [InlineData("unicode", false, "spo_unicode")]
    [InlineData("unicode", true, "spo_unicode_ci")]
    [InlineData("hr-HR", false, "spo_hr_hr")]
    [InlineData("HR-hr", true, "spo_hr_hr_ci")]
    [InlineData("zh-Hans-CN", false, "spo_zh_hans_cn")]
    public void TheSqlNameIsBuiltFromTheDeclaredName(string name, bool ignoreCase, string expected) =>
        Assert.Equal(expected, TextCollation.SqlNameOf(name, ignoreCase));

    [Theory]
    [InlineData("")]
    [InlineData("hr\"HR")]
    [InlineData("hr-HR\"; DROP TABLE x; --")]
    [InlineData("hr-HR' OR '1'='1")]
    [InlineData("hr HR")]
    [InlineData("hr_HR")]
    [InlineData("hr-HR;")]
    [InlineData("-hr")]
    [InlineData("hr-")]
    [InlineData("hr/**/HR")]
    [InlineData("čćž")]
    [InlineData("abcdefghijklmnopqrstuvwxyzabcdefghijklmno")]
    public void ANameThatIsNotACultureNameIsNeverASqlName(string name)
    {
        Assert.False(TextCollation.IsValidName(name));
        Assert.Throws<ArgumentException>(() => TextCollation.SqlNameOf(name, false));
        Assert.Null(TextCollation.TryResolve(name, false, invariantGlobalization: false));
    }

    [Theory]
    [InlineData("xx-NOPE")]
    [InlineData("hr-XX-NOPE")]
    public void AnUnknownCultureIsNotResolved(string name) => Assert.Null(TextCollation.TryResolve(name, false, invariantGlobalization: false));

    [Fact]
    public void InvariantGlobalizationResolvesNoCollation()
    {
        Assert.Null(TextCollation.TryResolve("hr-HR", false, invariantGlobalization: true));
        Assert.Null(TextCollation.TryResolve("unicode", true, invariantGlobalization: true));
    }

    [Fact]
    public void TheCaseFunctionLowerCasesEveryLetter()
    {
        Assert.Equal("čokolada đurđica", TextCollation.ToLower("ČOKOLADA ĐURĐICA"));
        Assert.Null(TextCollation.ToLower(null));
    }

    // The evaluator of write gates compares a collated column as the database does, so the gate and a query agree.
    [Fact]
    public void TheInMemoryEvaluatorComparesACollatedColumnWithItsCollation()
    {
        var info = new SpoModelBuilder().AddModule<TcWordModule>().Build(new CollatingProvider()).FindEntity(typeof(TcWord))!; // Safe: the module registers it.
        var word = new TcWord { Code = "ČOKOLADA", Word = "č", Plain = "ČOKOLADA" };

        bool Matches(System.Linq.Expressions.Expression<Func<TcWord, bool>> lambda) => FilterEvaluator.Create(SpoFilter.FromLambda(lambda), info).Matches(word, null);

        Assert.True(Matches(x => x.Code == "čokolada"));
        Assert.False(Matches(x => x.Code != "čokolada"));
        Assert.False(Matches(x => x.Code == "cokolada"));
        Assert.False(Matches(x => x.Plain == "čokolada"));
        Assert.False(Matches(x => x.Word == "c"));
    }

    [Fact]
    public void TheInMemoryEvaluatorComparesASetOnACollatedColumnWithItsCollation()
    {
        var info = new SpoModelBuilder().AddModule<TcWordModule>().Build(new CollatingProvider()).FindEntity(typeof(TcWord))!; // Safe: the module registers it.
        var word = new TcWord { Code = "ČOKOLADA" };
        var filter = SpoFilter.Parse<TcWord>("Code in ('x', 'čokolada')");

        Assert.True(FilterEvaluator.Create(filter, info).Matches(word, null));
    }

    private sealed class CollatingProvider : ISpoProvider, ITextCollationProvider
    {
        public string Name => "Stub";
        public IReadOnlySet<SpoCapability> Capabilities { get; } = new HashSet<SpoCapability> { SpoCapability.AtomicSaveChanges };
        public int MaxIdentifierLength => 63;
        public int MaxParameters => 32766;
        public bool InvariantGlobalization => false;
        public void Use(TextCollation collation) { }
        public ISpoConnection Open(string connectionString) => throw new InvalidOperationException("opened");
    }

    [Fact]
    public void TheVersionIsTheSystemsWhereDotNetHasNoSortVersion()
    {
        // What .NET does on iOS, where it compares with the system's own functions.
        var version = TextCollation.VersionOf(() => throw new PlatformNotSupportedException());

        Assert.Equal($"os/{Environment.OSVersion.Version}", version);
    }

    [Fact]
    public void TheVersionHoldsTheSortVersionAndIdOfDotNet()
    {
        var sort = System.Globalization.CultureInfo.InvariantCulture.CompareInfo.Version;

        Assert.Equal($"{sort.FullVersion}/{sort.SortId}", TextCollation.VersionOf(() => sort));
    }
}
