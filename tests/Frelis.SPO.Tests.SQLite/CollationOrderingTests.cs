using System.Globalization;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Provider.SQLite;
using Frelis.SPO.Provider.SQLite.Sql;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

/// <summary>A name without a collation of its own, so only the query decides its order.</summary>
[SpoEntity("3f6a2c9e-7b1d-4e8a-9c5f-6d2b8e4a1f07")]
public partial class CoName : SPOLiteObject<int>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2)] public int Rank { get => field; set => SetPropertyValue(nameof(Rank), ref field, value); }
}

/// <summary>The names, with <see cref="CoWord"/> declaring the Croatian collation in both case rules.</summary>
public sealed class CoNameModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [CoWord.SpoMetadata, CoName.SpoMetadata];
}

/// <summary>The names alone: the model declares no culture collation.</summary>
public sealed class CoNameOnlyModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [CoName.SpoMetadata];
}

/// <summary>Ordering by a culture in a query (card P1.F18.12 part 2, D-154): <c>OrderBy(key, StringComparer.Create(culture, ignoreCase))</c> in SQL.</summary>
public sealed class CollationOrderingTests : IDisposable
{
    private static readonly CultureInfo Croatian = CultureInfo.GetCultureInfo("hr-HR");
    private readonly SqliteDatabase db = new();

    public void Dispose() => db.Dispose();

    private ISpoObjectSpace Open<TModule>() where TModule : ISpoModule, new() =>
        db.OpenObjectSpace(new SpoModelBuilder().AddModule<TModule>().Build(new SqliteProvider()));

    private ISpoObjectSpace Open() => Open<CoNameModule>();

    private void Add(params (string Name, int Rank)[] rows)
    {
        using var space = Open();
        var id = 1;
        foreach (var (name, rank) in rows)
        {
            var item = space.CreateObject<CoName>();
            item.Id = id++;
            item.Name = name;
            item.Rank = rank;
        }
        space.CommitChanges();
    }

    private void Add(params string[] names) => Add([.. names.Select(n => (n, 0))]);

    [Fact]
    public void ACroatianComparerOrdersAColumnWithoutACollationInCroatianOrder()
    {
        Add("ž", "z", "š", "s", "đ", "dž", "d", "ć", "č", "c");

        using var space = Open();
        var croatian = space.Query<CoName>().OrderBy(x => x.Name, StringComparer.Create(Croatian, false)).Select(x => x.Name).ToList();
        var plain = space.Query<CoName>().OrderBy(x => x.Name).Select(x => x.Name).ToList();

        Assert.Equal(["c", "č", "ć", "d", "dž", "đ", "s", "š", "z", "ž"], croatian);
        Assert.NotEqual(croatian, plain); // the column's own order is by code point
    }

    [Fact]
    public void ADescendingCroatianOrderIsTheReverse()
    {
        Add("c", "ć", "č", "dž", "d", "đ");

        using var space = Open();
        var order = space.Query<CoName>().OrderByDescending(x => x.Name, StringComparer.Create(Croatian, false)).Select(x => x.Name).ToList();

        Assert.Equal(["đ", "dž", "d", "ć", "č", "c"], order);
    }

    [Fact]
    public void AComparerThatIgnoresCaseLeavesWordsThatDifferInCaseToTheNextKey()
    {
        Add(("A", 1), ("a", 2), ("B", 4), ("b", 3), ("Č", 6), ("č", 5));

        using var space = Open();
        var ignoringCase = space.Query<CoName>().OrderBy(x => x.Name, StringComparer.Create(Croatian, true)).ThenBy(x => x.Rank)
            .Select(x => x.Name).ToList();
        var withCase = space.Query<CoName>().OrderBy(x => x.Name, StringComparer.Create(Croatian, false)).ThenBy(x => x.Rank)
            .Select(x => x.Name).ToList();

        Assert.Equal(["A", "a", "b", "B", "č", "Č"], ignoringCase);
        Assert.Equal(["a", "A", "b", "B", "č", "Č"], withCase);
    }

    [Fact]
    public void ThenByTakesACultureComparerToo()
    {
        Add(("ž", 1), ("z", 1), ("č", 1), ("c", 2), ("ć", 2));

        using var space = Open();
        var order = space.Query<CoName>().OrderBy(x => x.Rank).ThenByDescending(x => x.Name, StringComparer.Create(Croatian, false))
            .Select(x => x.Name).ToList();

        Assert.Equal(["ž", "z", "č", "ć", "c"], order);
    }

    [Fact]
    public void TheInvariantCultureOrdersByTheUnicodeCollationWithoutADeclaration()
    {
        Add("Zorro", "Čarobnjak", "Dune", "cesta");

        using var space = Open<CoNameOnlyModule>();
        var order = space.Query<CoName>().OrderBy(x => x.Name, StringComparer.InvariantCulture).Select(x => x.Name).ToList();

        Assert.Equal(["Čarobnjak", "cesta", "Dune", "Zorro"], order);
    }

    [Fact]
    public void ACultureComparerOverridesTheCollationOfTheColumn()
    {
        using (var space = Open())
        {
            foreach (var word in new[] { "č", "d", "c" })
            {
                var item = space.CreateObject<CoWord>();
                item.Word = word;
                item.Title = word;
                item.Code = word;
            }
            space.CommitChanges();
        }

        using var reader = Open();
        // Title is in the Unicode collation (č with c); ordered by Croatian, č is a letter of its own after c.
        var order = reader.Query<CoWord>().OrderBy(x => x.Title, StringComparer.Create(Croatian, false)).Select(x => x.Title).ToList();

        Assert.Equal(["c", "č", "d"], order);
    }

    [Fact]
    public void PagingAndFirstPickTheRowsOfTheCultureOrder()
    {
        Add("ž", "z", "š", "s", "đ", "dž", "d", "ć", "č", "c");

        using var space = Open();
        var comparer = StringComparer.Create(Croatian, false);
        var page = space.Query<CoName>().OrderBy(x => x.Name, comparer).Skip(3).Take(3).Select(x => x.Name).ToList();
        var first = space.Query<CoName>().OrderByDescending(x => x.Name, comparer).First();

        Assert.Equal(["d", "dž", "đ"], page);
        Assert.Equal("ž", first.Name);
    }

    [Fact]
    public void AGroupKeyOrdersByACultureToo()
    {
        Add(("č", 1), ("c", 1), ("ć", 1), ("č", 1));

        using var space = Open();
        var groups = space.Query<CoName>().GroupBy(x => x.Name).OrderBy(g => g.Key, StringComparer.Create(Croatian, false))
            .Select(g => new { g.Key, Count = g.Count() }).ToList();

        Assert.Equal(["c", "č", "ć"], groups.Select(g => g.Key));
        Assert.Equal([1, 2, 1], groups.Select(g => g.Count));
    }

    [Fact]
    public void TheSameQueryInAnotherCollationGivesItsOwnOrder()
    {
        Add("č", "d", "c");

        using var space = Open();
        IQueryable<CoName> Ordered(StringComparer comparer) => space.Query<CoName>().OrderBy(x => x.Name, comparer);

        Assert.Equal(["c", "č", "d"], Ordered(StringComparer.Create(Croatian, false)).Select(x => x.Name).ToList());
        Assert.Equal(["c", "č", "d"], Ordered(StringComparer.InvariantCulture).Select(x => x.Name).ToList());
        Assert.Equal(["c", "d", "č"], space.Query<CoName>().OrderBy(x => x.Name).Select(x => x.Name).ToList());
    }

    [Fact]
    public void ANullComparerOrdersAsWithoutOne()
    {
        Add("č", "d", "c");

        using var space = Open();
        var order = space.Query<CoName>().OrderBy(x => x.Name, (IComparer<string>?)null).Select(x => x.Name).ToList();

        Assert.Equal(["c", "d", "č"], order);
    }

    [Fact]
    public void ACultureTheModelDoesNotDeclareIsRefusedWithItsName()
    {
        Add("a");

        using var space = Open();
        var refused = Assert.Throws<SpoObjectSpaceException>(() =>
            space.Query<CoName>().OrderBy(x => x.Name, StringComparer.Create(CultureInfo.GetCultureInfo("de-DE"), false)).ToList());

        Assert.Equal(SpoObjectSpaceException.OrderingCollationNotDeclared, refused.Code);
        Assert.Equal("SPO1236", refused.Code);
        Assert.Contains("de-DE", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Name", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ACaseRuleTheModelDoesNotDeclareIsRefused()
    {
        using var space = Open<CoNameOnlyModule>();

        var refused = Assert.Throws<SpoObjectSpaceException>(() =>
            space.Query<CoName>().OrderBy(x => x.Name, StringComparer.Create(Croatian, true)).ToList());

        Assert.Equal(SpoObjectSpaceException.OrderingCollationNotDeclared, refused.Code);
        Assert.Contains("hr-HR", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ASortVariantIsRefusedWithoutShowingItsName()
    {
        using var space = Open();

        var refused = Assert.Throws<SpoObjectSpaceException>(() =>
            space.Query<CoName>().OrderBy(x => x.Name, StringComparer.Create(CultureInfo.GetCultureInfo("de-DE_phoneb"), false)).ToList());

        Assert.Equal(SpoObjectSpaceException.OrderingCollationNotDeclared, refused.Code);
        Assert.DoesNotContain("phoneb", refused.Message, StringComparison.OrdinalIgnoreCase);
    }

    public static TheoryData<string> OtherComparers => ["ordinal", "ordinal-ignore-case", "custom", "ignore-non-space", "current-culture-string-sort"];

    private static IComparer<string> Comparer(string name) => name switch
    {
        "ordinal" => StringComparer.Ordinal,
        "ordinal-ignore-case" => StringComparer.OrdinalIgnoreCase,
        "custom" => Comparer<string>.Create(static (a, b) => string.CompareOrdinal(b, a)),
        "ignore-non-space" => Croatian.CompareInfo.GetStringComparer(CompareOptions.IgnoreNonSpace),
        _ => Croatian.CompareInfo.GetStringComparer(CompareOptions.StringSort),
    };

    [Theory]
    [MemberData(nameof(OtherComparers))]
    public void AnyOtherComparerIsRefusedAndNeverSortedOnTheClient(string name)
    {
        using var space = Open();

        var refused = Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<CoName>().OrderBy(x => x.Name, Comparer(name)).ToList());

        Assert.Equal("SPO1013", refused.Code);
    }

    [Fact]
    public void AComparerOnAColumnThatIsNotTextIsRefused()
    {
        using var space = Open();

        var refused = Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<CoName>().OrderBy(x => x.Rank, Comparer<int>.Default).ToList());

        Assert.Equal("SPO1013", refused.Code);
    }

    private static readonly SchemaColumn Text = new("Name", SpoStorageType.String, false);

    public static TheoryData<string> MaliciousCollations =>
    [
        "spo_hr_hr\" ; DROP TABLE \"CoName\"; --",
        "spo_hr_hr' OR '1'='1",
        "spo_hr_hr/* comment */",
        "spo_hr_hr;",
        "NOCASE",
        "BINARY",
        "RTRIM",
        "spo_",
        "spo_xx_nope",
        "SPO_HR_HR",
        "spo_hr-hr",
        "spo_hr_hr\0",
    ];

    [Theory]
    [MemberData(nameof(MaliciousCollations))]
    public void TheDialectRendersOnlyAFrankenSpoCollationName(string collation)
    {
        Assert.Throws<ArgumentException>(() => ((ISqlDialect)SqliteDialect.Instance).OrderingKey("\"Name\"", Text, false, collation));

        var query = new SpoQuery(new SchemaTable("CoName", [new("Id", SpoStorageType.Int32, false), Text], ["Id"]), null,
            [new SpoOrdering("Name", false) { Collation = collation }], null, null);
        Assert.Throws<ArgumentException>(() => new SqlRenderer(SqliteDialect.Instance, (_, value, _) => value ?? DBNull.Value).Select(query));
    }

    [Fact]
    public void TheDialectRefusesACollationOnAColumnThatIsNotText() =>
        Assert.Throws<ArgumentException>(() =>
            ((ISqlDialect)SqliteDialect.Instance).OrderingKey("\"Rank\"", new SchemaColumn("Rank", SpoStorageType.Int32, false), false, "spo_hr_hr"));

    [Fact]
    public void TheDialectQuotesTheCollationAndKeepsTheNullOrder()
    {
        var dialect = (ISqlDialect)SqliteDialect.Instance;

        Assert.Equal("\"Name\" COLLATE \"spo_hr_hr\" ASC NULLS FIRST", dialect.OrderingKey("\"Name\"", Text, false, "spo_hr_hr"));
        Assert.Equal("\"Name\" COLLATE \"spo_hr_hr_ci\" DESC NULLS LAST", dialect.OrderingKey("\"Name\"", Text, true, "spo_hr_hr_ci"));
    }

    [Fact]
    public void OrderingsThatDifferOnlyInTheirCollationAreNotEqual()
    {
        var plain = new SpoOrdering("Name", false);

        Assert.NotEqual(plain, plain with { Collation = "spo_hr_hr" });
        Assert.NotEqual(plain with { Collation = "spo_hr_hr" }, plain with { Collation = "spo_hr_hr_ci" });
        Assert.Equal(plain with { Collation = "spo_hr_hr" }, new SpoOrdering("Name", false) { Collation = "spo_hr_hr" });
    }
}
