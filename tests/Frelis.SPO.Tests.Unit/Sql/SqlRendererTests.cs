using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Sql;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Sql;

public sealed partial class SqlRendererTests
{
    // A dialect shaped like PostgreSQL's, test-only: it proves that the renderer takes every database-specific fragment from the dialect.
    private sealed class NumberedDialect(int maxParameters = 65535, bool arrays = false, bool pads = false, bool rows = false) : ISqlDialect
    {
        public string ListHeaderHas(string column, string prefix, string end, string items) =>
            $"LISTHEADER({column}, {prefix}, {end}, {items})";

        public bool SupportsRowValueComparison => rows;
        public bool PadsKeyLists => pads;
        // A database that takes a one-column key list as one array parameter (card P1.F5c.2).
        public bool KeyListsAreArrays => arrays;
        public string KeyInArray(string column, string marker, SchemaColumn schema) => $"{column} = ANY({marker})";
        public int MaxIdentifierLength => 63;
        public int MaxParameters => maxParameters;
        public string QualifiedColumn(string alias, string column) => QuoteIdentifier(alias) + "." + QuoteIdentifier(column);
        public string AliasedTable(string table, string alias) => QuoteIdentifier(table) + " AS " + QuoteIdentifier(alias);
        // A database without row values: an OR of ANDs.
        public string KeyInList(IReadOnlyList<string> columns, IReadOnlyList<IReadOnlyList<string>> markerRows) =>
            string.Join(" OR ", markerRows.Select(r => "(" + string.Join(" AND ", columns.Select((c, i) => $"{c} = {r[i]}")) + ")"));
        public StringComparer NameComparer => StringComparer.Ordinal;
        public string FoldName(string name) => name.ToLowerInvariant();
        public string QuoteIdentifier(string identifier) => "\"" + new SqlIdentifier(identifier, MaxIdentifierLength).Value + "\"";
        public string ParameterMarker(int index) => "$" + (index + 1);
        public string BooleanLiteral(bool value) => value ? "TRUE" : "FALSE";
        public string NullSafeEquals(string left, string right) => $"{left} IS NOT DISTINCT FROM {right}";
        public string NullSafeNotEquals(string left, string right) => $"{left} IS DISTINCT FROM {right}";
        public string StringMatch(SpoStringMatchKind kind, string column, string text) => $"MATCH({kind},{column},{text})";
        public string DerivedTable(string select) => $"({select}) AS t";
        public string OrderingKey(string column, SchemaColumn schema, bool descending) => column + (descending ? " DESC NULLS LAST" : " ASC NULLS FIRST");
        public string OrderingKey(string column, bool descending) => column + (descending ? " DESC NULLS LAST" : " ASC NULLS FIRST");
        public string AverageArgument(string column, SchemaColumn schema) => column;
        public bool IsComparable(SchemaColumn column) => true;
        public string Paging(int? skip, int? take, Func<object, string> addParameter) =>
            (take is null ? "" : " LIMIT " + addParameter(take.Value)) + (skip is null ? "" : " OFFSET " + addParameter(skip.Value));
        public string ColumnType(SchemaColumn column) => "text";
        public string ListTables() => "";
        public string DescribeTable(string tableMarker) => "";
        public string RenderCreateTable(SchemaTable table) => "";
        public string Literal(SchemaColumn column, object? stored) => stored is null or DBNull ? "NULL" : "<" + stored + ">";
        public string ViewKey(IReadOnlyList<(string Expression, SchemaColumn Column)> parts) => string.Join(" || ", parts.Select(p => p.Expression));
        public string CreateView(string name, string select) => $"CREATE VIEW {QuoteIdentifier(name)} AS {select}";
        public string DropView(string name) => $"DROP VIEW {QuoteIdentifier(name)}";
        public SpoConstraintViolationException? MapConstraintViolation(Exception exception, string? defaultTable = null, string? entity = null, IReadOnlyList<string>? primaryKey = null) => null;
    }

    private static readonly SchemaTable Table = new("T",
        [new("Id", SpoStorageType.Int32, false), new("Rating", SpoStorageType.Int32, true), new("Name", SpoStorageType.String, false)], ["Id"]);

    internal static SqlRenderer RendererWith(int maxParameters, bool arrays = false, bool pads = false) =>
        new(new NumberedDialect(maxParameters, arrays, pads), (_, value, _) => value ?? DBNull.Value);

    private static readonly SqlRenderer Renderer = new(new NumberedDialect(), (_, value, _) => value ?? DBNull.Value);

    [Fact]
    public void RendererUsesTheDialectForEveryDatabaseSpecificFragment()
    {
        var query = new SpoQuery(Table,
            new SpoAndPredicate(
                new SpoComparisonPredicate("Rating", SpoComparisonOperator.Equal, 5),
                new SpoOrPredicate(
                    new SpoComparisonPredicate("Rating", SpoComparisonOperator.GreaterThan, 2),
                    new SpoStringMatchPredicate("Name", SpoStringMatchKind.Contains, "x"))),
            [new SpoOrdering("Rating", false), new SpoOrdering("Name", true)], 3, 10, ["Id"]);

        var statement = Renderer.Select(query);

        Assert.Equal(
            "SELECT \"Id\" FROM \"T\" WHERE ((\"Rating\" IS NOT DISTINCT FROM $1) AND ((\"Rating\" IS NOT NULL AND \"Rating\" > $2) OR MATCH(Contains,\"Name\",$3)))" +
            " ORDER BY \"Rating\" ASC NULLS FIRST, \"Name\" DESC NULLS LAST LIMIT $4 OFFSET $5",
            statement.Text);
        Assert.Equal([5, 2, "x", 10, 3], statement.Parameters);
    }

    [Fact]
    public void CountOverPagedQueryUsesTheDerivedTableAlias()
    {
        var statement = Renderer.Count(new SpoQuery(Table, null, [], null, 4));
        Assert.Equal("SELECT COUNT(*) FROM (SELECT 1 FROM \"T\" LIMIT $1) AS t", statement.Text);
    }

    [Fact]
    public void ValuesNeverAppearInTheText()
    {
        const string hostile = "x'; DROP TABLE T; --";
        var statement = Renderer.Select(new SpoQuery(Table, new SpoComparisonPredicate("Name", SpoComparisonOperator.Equal, hostile), [], null, null));
        Assert.DoesNotContain("DROP", statement.Text);
        Assert.Equal([hostile], statement.Parameters);
    }

    [Fact]
    public void RowStatementsNumberTheirParametersInTextOrder()
    {
        var id = Table.Columns[0];
        var name = Table.Columns[2];
        Assert.Equal("UPDATE \"T\" SET \"Name\" = $1 WHERE \"Id\" = $2 AND \"Rating\" = $3",
            Renderer.Update(Table, [(name, "n")], [(id, 7)], (Table.Columns[1], 4)).Text);
        Assert.Equal("DELETE FROM \"T\" WHERE \"Id\" = $1", Renderer.Delete(Table, [(id, 7)], null).Text);
        Assert.Equal("INSERT INTO \"T\" (\"Id\", \"Rating\", \"Name\") VALUES ($1, $2, $3)", Renderer.Insert(Table, [1, 2, "n"]).Text);
    }

    [Fact]
    public void AGroupedQueryIsOneStatementWithGroupByHavingAndAggregateOrdering()
    {
        var grouping = new SpoGrouping(["Name"],
            [new SpoGroupOutput(SpoGroupFunction.Key, "Name"), new SpoGroupOutput(SpoGroupFunction.Count), new SpoGroupOutput(SpoGroupFunction.Sum, "Rating")],
            new SpoAndPredicate(
                new SpoComparisonPredicate("$Count", SpoComparisonOperator.GreaterThan, 1L),
                new SpoComparisonPredicate("Name", SpoComparisonOperator.NotEqual, "x")));
        var query = new SpoQuery(Table, new SpoComparisonPredicate("Rating", SpoComparisonOperator.GreaterThan, 0), [new SpoOrdering("$Sum:Rating", true), new SpoOrdering("Name", false)], 2, 5)
        {
            Grouping = grouping,
        };

        var statement = Renderer.Select(query);

        Assert.Equal(
            "SELECT \"Name\", COUNT(*), COALESCE(SUM(\"Rating\"), 0) FROM \"T\" WHERE (\"Rating\" IS NOT NULL AND \"Rating\" > $1) GROUP BY \"Name\"" +
            " HAVING ((COUNT(*) > $2) AND (\"Name\" IS DISTINCT FROM $3)) ORDER BY COALESCE(SUM(\"Rating\"), 0) DESC NULLS LAST, \"Name\" ASC NULLS FIRST LIMIT $4 OFFSET $5",
            statement.Text);
        Assert.Equal([0, 1L, "x", 5, 2], statement.Parameters);
        Assert.Equal(["Name", "$Count", "$Sum:Rating"], SqlRenderer.SelectedColumns(query).Select(c => c.Name));
        Assert.Equal("SELECT COUNT(*) FROM (SELECT 1 FROM \"T\" WHERE (\"Rating\" IS NOT NULL AND \"Rating\" > $1) GROUP BY \"Name\" HAVING (COUNT(*) > $2) ORDER BY \"Name\" ASC NULLS FIRST LIMIT $3) AS t",
            Renderer.Count(query with { Grouping = grouping with { Having = new SpoComparisonPredicate("$Count", SpoComparisonOperator.GreaterThan, 1L) }, OrderBy = [new SpoOrdering("Name", false)], Skip = null, Take = 4 }).Text);
    }

    [Fact]
    public void AGroupedQueryNeverTakesAnUngroupedColumnOrAnUnknownAggregate()
    {
        SpoQuery Grouped(SpoGrouping grouping, params SpoOrdering[] order) => new SpoQuery(Table, null, order, null, null) { Grouping = grouping };
        var keyed = new SpoGrouping(["Name"], [new SpoGroupOutput(SpoGroupFunction.Count)]);

        Assert.Throws<ArgumentException>(() => Renderer.Select(Grouped(keyed, new SpoOrdering("Rating", false))));
        Assert.Throws<ArgumentException>(() => Renderer.Select(Grouped(keyed, new SpoOrdering("$Sum:x\"; DROP TABLE T; --", false))));
        Assert.Throws<ArgumentException>(() => Renderer.Select(Grouped(keyed with { Keys = ["Nope"] })));
        Assert.Throws<ArgumentException>(() => Renderer.Select(Grouped(keyed with { Outputs = [new SpoGroupOutput(SpoGroupFunction.Sum, "Name")] })));
        // Without keys the group is the whole query (card P1.F18.3): it needs outputs, takes no HAVING and no key output.
        Assert.Throws<ArgumentException>(() => Renderer.Select(Grouped(keyed with { Keys = [], Outputs = [] })));
        Assert.Throws<ArgumentException>(() => Renderer.Select(Grouped(keyed with { Keys = [], Having = new SpoComparisonPredicate("$Count", SpoComparisonOperator.GreaterThan, 1L) })));
        Assert.Throws<ArgumentException>(() => Renderer.Select(Grouped(keyed with { Keys = [], Outputs = [new SpoGroupOutput(SpoGroupFunction.Key, "Name")] })));
    }

    [Fact]
    public void AGroupWithoutKeysIsOneRowOfAggregatesWithoutGroupBy()
    {
        var query = new SpoQuery(Table, new SpoComparisonPredicate("Rating", SpoComparisonOperator.GreaterThan, 0), [], null, null)
        {
            Grouping = new SpoGrouping([], [new SpoGroupOutput(SpoGroupFunction.Sum, "Rating"), new SpoGroupOutput(SpoGroupFunction.Count)]),
        };

        Assert.Equal("SELECT COALESCE(SUM(\"Rating\"), 0), COUNT(*) FROM \"T\" WHERE (\"Rating\" IS NOT NULL AND \"Rating\" > $1)", Renderer.Select(query).Text);
    }
}
