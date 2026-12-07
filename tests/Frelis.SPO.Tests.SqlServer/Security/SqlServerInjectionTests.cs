using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Provider.SqlServer.Sql;
using Xunit;

namespace Frelis.SPO.Tests.SqlServer.Security;

/// <summary>Hostile input stays data on SQL Server (card P1.F12.4): values are parameters, names are matched against the table and quoted.</summary>
public sealed class SqlServerInjectionTests
{
    private static readonly string[] Hostile =
    [
        "x'; DROP TABLE [Item]; --", "' OR '1'='1", "Name] ; DROP TABLE [Item] --", "Name]]", "/* */ Name", "Name; SELECT 1", "[Name]", "Name\"", "1=1",
    ];

    public static TheoryData<string> HostileNames => [.. Hostile];

    // As values: the same, without the one that is the legitimate quoted name of a column of the test table.
    public static TheoryData<string> HostileValues => [.. Hostile.Where(h => h != "[Name]"), "[Name]] OR 1=1 --", "%' OR N'a' LIKE N'%"];

    private static SpoQuery Query(SpoPredicate? where, params SpoOrdering[] order) => new(SqlServerDialectTests.Item, where, order, null, null, ["Id"]);

    [Theory]
    [MemberData(nameof(HostileValues))]
    public void AHostileValueIsAParameterInAComparisonAListAndAMatch(string value)
    {
        var renderer = SqlServerDialectTests.Renderer();
        var statements = new[]
        {
            renderer.Select(Query(new SpoComparisonPredicate("Name", SpoComparisonOperator.Equal, value))),
            renderer.Select(Query(new SpoKeyInPredicate(["Name"], [[value], ["ok"]]))),
            renderer.Select(Query(new SpoStringMatchPredicate("Note", SpoStringMatchKind.Contains, value))),
            renderer.Insert(SqlServerDialectTests.Item, [value, value, value, value, value]),
        };

        foreach (var statement in statements)
        {
            Assert.DoesNotContain(value, statement.Text, StringComparison.Ordinal);
            Assert.DoesNotContain("DROP", statement.Text, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(value, statement.Parameters);
        }
    }

    [Theory]
    [MemberData(nameof(HostileNames))]
    public void AHostileSortNameFilterNameOrSelectedColumnIsRefusedBeforeAnySql(string name)
    {
        var renderer = SqlServerDialectTests.Renderer();

        Assert.ThrowsAny<ArgumentException>(() => renderer.Select(Query(null, new SpoOrdering(name, false))));
        Assert.ThrowsAny<ArgumentException>(() => renderer.Select(Query(new SpoNullCheckPredicate(name, true))));
        Assert.ThrowsAny<ArgumentException>(() => renderer.Select(Query(new SpoKeyInPredicate([name], [[1]]))));
        Assert.ThrowsAny<ArgumentException>(() => renderer.Select(Query(null) with { Columns = [name] }));
        Assert.ThrowsAny<ArgumentException>(() => renderer.Aggregate(Query(null), SpoAggregate.Sum, name, out _));
    }

    [Theory]
    [MemberData(nameof(HostileNames))]
    public void AHostileIdentifierOrSchemaIsRefusedByTheDialect(string name)
    {
        var dialect = new SqlServerDialect("dbo");

        Assert.ThrowsAny<ArgumentException>(() => dialect.QuoteIdentifier(name));
        Assert.ThrowsAny<ArgumentException>(() => dialect.QuoteTable(name));
        Assert.ThrowsAny<ArgumentException>(() => new SqlServerDialect(name));
        Assert.ThrowsAny<ArgumentException>(() => dialect.AliasedTable("Item", name));
    }

    [Fact]
    public void AnIdentifierIsQuotedWithBracketsAndLimitedTo128Characters()
    {
        var dialect = new SqlServerDialect("dbo");

        Assert.Equal("[Item]", dialect.QuoteIdentifier("Item"));
        Assert.Equal("[dbo].[Item]", dialect.QuoteTable("Item"));
        Assert.Equal("[" + new string('a', 128) + "]", dialect.QuoteIdentifier(new string('a', 128)));
        Assert.ThrowsAny<ArgumentException>(() => dialect.QuoteIdentifier(new string('a', 129)));
    }
}
