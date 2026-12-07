using Npgsql;
using Frelis.SPO.Provider.PostgreSQL.Sql;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

public sealed class PostgreSqlKeyListTests
{
    private static readonly PostgreSqlDialect Dialect = PostgreSqlDialect.Instance;

    [Fact]
    public void DialectRendersQualifiedColumnsAndAliasedTables()
    {
        Assert.Equal("\"o\".\"Id\"", Dialect.QualifiedColumn("o", "Id"));
        Assert.Equal("\"Orders\" AS \"o\"", Dialect.AliasedTable("Orders", "o"));
        Assert.Throws<ArgumentException>(() => Dialect.QualifiedColumn("o\"; --", "Id"));
        Assert.Throws<ArgumentException>(() => Dialect.AliasedTable("Orders", "o o"));
    }

    [Fact]
    public void DialectRendersRowValuesAgainstARowList()
    {
        Assert.Equal("(\"A\", \"B\") IN ((@p0, @p1), (@p2, @p3))", Dialect.KeyInList(["\"A\"", "\"B\""], [["@p0", "@p1"], ["@p2", "@p3"]]));
        Assert.Equal("\"A\" IN (@p0, @p1)", Dialect.KeyInList(["\"A\""], [["@p0"], ["@p1"]]));
    }

    [Fact]
    public void AOneColumnKeyListIsOneArrayParameterOfTheKeysType()
    {
        // Card P1.F5c.2: "= ANY(@p)" with one typed array, for every key type; the text is the same for any number of keys.
        Assert.True(Dialect.KeyListsAreArrays);
        var table = new Frelis.SPO.Abstractions.Schema.SchemaTable("Items",
        [
            new("G", Frelis.SPO.Abstractions.Schema.SpoStorageType.Guid, false), new("S", Frelis.SPO.Abstractions.Schema.SpoStorageType.String, false),
            new("I", Frelis.SPO.Abstractions.Schema.SpoStorageType.Int32, false), new("L", Frelis.SPO.Abstractions.Schema.SpoStorageType.Int64, false),
        ], ["G"]);
        var renderer = new Frelis.SPO.Core.Sql.SqlRenderer(Dialect, Frelis.SPO.Provider.PostgreSQL.Data.PostgreSqlValueConverter.ToStored);
        Frelis.SPO.Core.Sql.SqlStatement Select(string column, params object[] keys) => renderer.Select(new Frelis.SPO.Abstractions.Query.SpoQuery(table,
            new Frelis.SPO.Abstractions.Query.SpoKeyInPredicate([column], [.. keys.Select(k => (IReadOnlyList<object>)[k])]), [], null, null, ["I"]));

        var (g1, g2) = (Guid.NewGuid(), Guid.NewGuid());
        var guids = Select("G", g1, g2);
        Assert.Equal("SELECT \"I\" FROM \"Items\" WHERE (\"G\" = ANY(@p0))", guids.Text);
        Assert.Equal([g1, g2], Assert.IsType<Guid[]>(Assert.Single(guids.Parameters)));
        Assert.Equal(["a", "it's"], Assert.IsType<string[]>(Assert.Single(Select("S", "a", "it's").Parameters)));
        Assert.Equal([1, 2, 3], Assert.IsType<int[]>(Assert.Single(Select("I", 1, 2, 3).Parameters)));
        Assert.Equal([5L], Assert.IsType<long[]>(Assert.Single(Select("L", 5L).Parameters)));
        Assert.Equal(Select("S", "a").Text, Select("S", [.. Enumerable.Range(0, 2500).Select(i => (object)("k" + i))]).Text);
    }

    [ConformanceFact]
    public void AnArrayOfEveryKeyTypeIsMatchedAsDataOnARealServer()
    {
        using var db = new PostgreSqlDatabase();
        db.Execute("CREATE TABLE \"Items\" (\"G\" uuid NOT NULL, \"S\" text COLLATE \"C\" NOT NULL, \"I\" integer NOT NULL, \"L\" bigint NOT NULL)");
        var (g1, g2) = (Guid.NewGuid(), Guid.NewGuid());
        const string hostile = "x'; DROP TABLE \"Items\"; --";
        using (var insert = db.DataSource.CreateCommand("INSERT INTO \"Items\" VALUES (@a, 'a', 1, 10), (@b, @h, 2, 9000000000), (@a, 'it''s', 3, 30)"))
        {
            insert.Parameters.AddWithValue("a", g1);
            insert.Parameters.AddWithValue("b", g2);
            insert.Parameters.AddWithValue("h", hostile);
            insert.ExecuteNonQuery();
        }

        List<int> Match(string column, Array keys)
        {
            using var command = db.DataSource.CreateCommand($"SELECT \"I\" FROM \"Items\" WHERE {Dialect.KeyInArray(Dialect.QuoteIdentifier(column), "@p0", null!)} ORDER BY 1");
            command.Parameters.Add(new NpgsqlParameter("p0", keys));
            var found = new List<int>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
                found.Add(reader.GetInt32(0));
            return found;
        }

        Assert.Equal([1, 3], Match("G", new[] { g1, Guid.NewGuid() }));
        Assert.Equal([2], Match("S", new[] { hostile, "a' OR '1'='1", "A" })); // ordinal: 'A' is not 'a'
        Assert.Equal([1, 3], Match("I", new[] { 3, 1, 99 }));
        Assert.Equal([2], Match("L", new[] { 9_000_000_000L }));
        Assert.Equal(3L, db.Scalar("SELECT count(*) FROM \"Items\""));
    }

    [ConformanceFact]
    public void CompositeAndHostileKeysAreMatchedAsDataOnARealServer()
    {
        using var db = new PostgreSqlDatabase();
        db.Execute("CREATE TABLE \"Items\" (\"A\" integer NOT NULL, \"B\" text NOT NULL, \"Total\" integer NOT NULL)");
        db.Execute("INSERT INTO \"Items\" VALUES (1, 'x', 10), (1, 'y', 20), (2, 'x', 30), (3, 'it''s', 40), (4, '; DROP TABLE \"Items\"; --', 50)");

        var where = Dialect.KeyInList([Dialect.QualifiedColumn("i", "A"), Dialect.QualifiedColumn("i", "B")],
            [["@p0", "@p1"], ["@p2", "@p3"], ["@p4", "@p5"]]);
        using var command = db.DataSource.CreateCommand(
            $"SELECT {Dialect.QualifiedColumn("i", "Total")} FROM {Dialect.AliasedTable("Items", "i")} WHERE {where} ORDER BY 1");
        object[] values = [3, "it's", 4, "; DROP TABLE \"Items\"; --", 1, "x' OR '1'='1"];
        for (var i = 0; i < values.Length; i++)
            command.Parameters.AddWithValue("p" + i, values[i]);
        var totals = new List<int>();
        using (var reader = command.ExecuteReader())
            while (reader.Read())
                totals.Add(reader.GetInt32(0));

        Assert.Equal([40, 50], totals);
        Assert.Equal(5L, db.Scalar("SELECT count(*) FROM \"Items\""));
    }
}
