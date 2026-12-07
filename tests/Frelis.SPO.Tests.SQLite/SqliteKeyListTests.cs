using Microsoft.Data.Sqlite;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Provider.SQLite.Sql;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

public sealed class SqliteKeyListTests
{
    private static readonly SchemaTable Table = new("Items",
        [new("A", SpoStorageType.Int32, false), new("B", SpoStorageType.String, false), new("Total", SpoStorageType.Int32, false)], ["A", "B"]);

    private static readonly SqlRenderer Renderer = new(SqliteDialect.Instance, (_, value, _) => value ?? DBNull.Value);

    private static SqliteConnection Seed()
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        using var create = connection.CreateCommand();
        create.CommandText = "CREATE TABLE \"Items\" (\"A\" INTEGER NOT NULL, \"B\" TEXT NOT NULL, \"Total\" INTEGER NOT NULL);"
            + "INSERT INTO \"Items\" VALUES (1, 'x', 10), (1, 'y', 20), (2, 'x', 30), (3, 'it''s', 40), (4, '; DROP TABLE Items; --', 50);";
        create.ExecuteNonQuery();
        return connection;
    }

    private static List<long> Run(SqliteConnection connection, SqlStatement statement)
    {
        using var command = connection.CreateCommand();
        command.CommandText = statement.Text;
        for (var i = 0; i < statement.Parameters.Count; i++)
            command.Parameters.AddWithValue("$p" + i, statement.Parameters[i]);
        using var reader = command.ExecuteReader();
        var totals = new List<long>();
        while (reader.Read())
            totals.Add(reader.GetInt64(0));
        totals.Sort();
        return totals;
    }

    private static SpoQuery Query(SpoPredicate where, string? alias = null) => new(Table, where, [], null, null, ["Total"]) { Alias = alias };

    [Fact]
    public void ASingleColumnKeyListSelectsTheListedRows()
    {
        using var connection = Seed();
        Assert.Equal([10, 30], Run(connection, Renderer.Select(Query(new SpoKeyInPredicate(["Total"], [[10], [30], [99]])))));
    }

    [Fact]
    public void ACompositeKeyListUsesRowValuesAndMatchesOnlyWholeKeys()
    {
        using var connection = Seed();
        var keys = new SpoKeyInPredicate(["A", "B"], [[1, "y"], [2, "x"], [2, "y"]]);
        Assert.Equal([20, 30], Run(connection, Renderer.Select(Query(keys))));
        Assert.Equal([20, 30], Run(connection, Renderer.Select(Query(keys, "i"))));
    }

    [Fact]
    public void HostileKeyValuesAreMatchedAsData()
    {
        using var connection = Seed();
        var keys = new SpoKeyInPredicate(["A", "B"], [[3, "it's"], [4, "; DROP TABLE Items; --"], [1, "x' OR '1'='1"]]);
        Assert.Equal([40, 50], Run(connection, Renderer.Select(Query(keys))));
        Assert.Equal(5, Run(connection, Renderer.Select(Query(new SpoConstantPredicate(true)))).Count);
    }

    [Fact]
    public void AKeyListLongerThanTheParameterLimitRunsInBatchesThatTogetherReturnEveryKeyOnce()
    {
        using var connection = Seed();
        // 40000 keys exceed SQLite's 32766 variables; the keys 10..50 step 10 exist.
        var keys = new SpoKeyInPredicate(["Total"], [.. Enumerable.Range(1, 40000).Select(i => (IReadOnlyList<object>)[i])]);
        var statements = Renderer.SelectBatches(Query(keys));
        Assert.Equal(2, statements.Count);
        Assert.All(statements, s => Assert.True(s.Parameters.Count <= SqliteDialect.ParameterLimit));
        Assert.Equal([10, 20, 30, 40, 50], statements.SelectMany(s => Run(connection, s)).Order());
    }

    [Fact]
    public void DialectRendersQualifiedColumnsAndAliasedTables()
    {
        Assert.Equal("\"o\".\"Id\"", SqliteDialect.Instance.QualifiedColumn("o", "Id"));
        Assert.Equal("\"Orders\" AS \"o\"", SqliteDialect.Instance.AliasedTable("Orders", "o"));
        Assert.Throws<ArgumentException>(() => SqliteDialect.Instance.QualifiedColumn("o\"; --", "Id"));
        Assert.Throws<ArgumentException>(() => SqliteDialect.Instance.AliasedTable("Orders", "o o"));
    }

    [Fact]
    public void DialectRendersRowValuesAgainstValues() =>
        Assert.Equal("(\"A\", \"B\") IN (VALUES ($p0, $p1), ($p2, $p3))",
            SqliteDialect.Instance.KeyInList(["\"A\"", "\"B\""], [["$p0", "$p1"], ["$p2", "$p3"]]));
}
