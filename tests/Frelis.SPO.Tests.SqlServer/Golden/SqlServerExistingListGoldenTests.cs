using System.Text.Json;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Provider.SqlServer;
using Frelis.SPO.Provider.SqlServer.Sql;
using Xunit;

namespace Frelis.SPO.Tests.Golden;

/// <summary>
/// P1.Q.LONGLIST on SQL Server: a key list over a column mapped to an existing type that does not fit the parameter limit goes as one JSON
/// parameter where OPENJSON reads the physical value back exactly, and stays one parameter per value (refused past the limit) where it cannot.
/// </summary>
public sealed class SqlServerExistingListGoldenTests
{
    private static readonly SqlServerProvider Provider = new("Server=127.0.0.1,1;Connect Timeout=1");
    private static readonly SqlRenderer Renderer = Provider.Renderer;
    private static readonly int Count = SqlServerDialect.ParameterLimit + 1;

    private static readonly SchemaTable Table = new("Stock",
    [
        new("Id", SpoStorageType.Guid, false) { ExistingStorage = new(ExistingColumnKind.BoundedText, 36) },
        new("Quantity", SpoStorageType.Int32, false) { ExistingStorage = new(ExistingColumnKind.Int16) },
        new("Total", SpoStorageType.Int64, false) { ExistingStorage = new(ExistingColumnKind.Int32) },
        new("Flag", SpoStorageType.Boolean, false) { ExistingStorage = new(ExistingColumnKind.Byte) },
        new("Label", SpoStorageType.String, false) { ExistingStorage = new(ExistingColumnKind.BoundedText, 24) },
        new("Code", SpoStorageType.String, false) { ExistingStorage = new(ExistingColumnKind.FixedText, 8) },
        new("Token", SpoStorageType.Guid, false) { ExistingStorage = new(ExistingColumnKind.FixedText, 36) },
        new("Balance", SpoStorageType.Decimal, false) { Precision = 12, Scale = 2, ExistingStorage = new(ExistingColumnKind.Decimal, 20, 4) },
        new("Seen", SpoStorageType.DateTime, false) { ExistingStorage = new(ExistingColumnKind.Timestamp, 6) },
        new("Wide", SpoStorageType.DateTime, false) { ExistingStorage = new(ExistingColumnKind.Timestamp, 7) },
        new("Old", SpoStorageType.DateTime, false) { ExistingStorage = new(ExistingColumnKind.DateTime) },
        new("Zoned", SpoStorageType.DateTime, false) { ExistingStorage = new(ExistingColumnKind.DateTimeOffset, 7) },
    ], ["Id"]);

    private static SqlStatement Select(string column, IEnumerable<object> values, bool negated = false)
    {
        SpoPredicate where = new SpoKeyInPredicate([column], [.. values.Select(v => (IReadOnlyList<object>)[v])]);
        if (negated)
            where = new SpoNotPredicate(where);
        return Renderer.Select(new SpoQuery(Table, where, [], null, null, ["Id"]));
    }

    private static IEnumerable<object> Integers(int count, int first = 40_000) => Enumerable.Range(first, count).Select(i => (object)i);

    private static string Json(SqlStatement statement) => Assert.IsType<string>(Assert.Single(statement.Parameters));

    [Fact]
    public void ExistingColumnListsMatchTheGoldenFile()
    {
        var hostile = new[] { "x'; DROP TABLE t; --", "a%b", "/* c */ OR 1=1", "\"quoted\"", "line\nbreak" };
        var lines = new List<string>
        {
            "int16: " + Select("Quantity", Integers(Count)).Text,
            "int16-negated: " + Select("Quantity", Integers(Count), negated: true).Text,
            "int32-from-long: " + Select("Total", Enumerable.Range(0, Count).Select(i => (object)(5_000_000_000L + i))).Text,
            "tinyint-flag: " + Select("Flag", Enumerable.Range(0, Count).Select(i => (object)(i % 2 == 0))).Text,
            "nvarchar-text: " + Select("Label", Enumerable.Range(0, Count).Select(i => (object)("v" + i)).Concat(hostile)).Text,
            "nchar-text: " + Select("Code", Enumerable.Range(0, Count).Select(i => (object)("c" + i))).Text,
            "nvarchar-guid: " + Select("Id", Enumerable.Range(0, Count).Select(_ => (object)Guid.CreateVersion7())).Text,
            "nchar-guid: " + Select("Token", Enumerable.Range(0, Count).Select(_ => (object)Guid.CreateVersion7())).Text,
            "decimal: " + Select("Balance", Enumerable.Range(0, Count).Select(i => (object)(i / 100m))).Text,
            "datetime2-6: " + Select("Seen", Enumerable.Range(0, Count).Select(i => (object)new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(i))).Text,
        };
        GoldenSql.VerifyText("existing-column-lists", string.Join("\n", lines));
    }

    [Fact]
    public void AnOutOfRangeValueOnANarrowColumnTravelsAsAnIntegerTheColumnWidensAndNeverFails()
    {
        var statement = Select("Quantity", Integers(Count, 32_000).Concat([(object)(-40_000), 5]));

        Assert.Single(statement.Parameters);
        using var document = JsonDocument.Parse(Json(statement));
        Assert.Equal(Count + 2, document.RootElement.GetArrayLength());
        Assert.Contains("bigint", statement.Text, StringComparison.Ordinal);
        Assert.Contains(document.RootElement.EnumerateArray(), e => e.GetInt64() == -40_000);
    }

    [Fact]
    public void TheValuesOfAListAreDataInTheJsonParameterNeverInTheStatement()
    {
        var hostile = new[] { "x'; DROP TABLE t; --", "a%b", "/* c */ OR 1=1", "\"quoted\"", "line\nbreak", "\\" };
        var statement = Select("Label", Enumerable.Range(0, Count).Select(i => (object)("v" + i)).Concat(hostile));

        foreach (var text in hostile)
            Assert.DoesNotContain(text, statement.Text, StringComparison.Ordinal);
        using var document = JsonDocument.Parse(Json(statement));
        var elements = document.RootElement.EnumerateArray().Select(e => e.GetString()).ToList();
        Assert.All(hostile, text => Assert.Contains(text, elements));
    }

    [Fact]
    public void ATextGuidColumnGivesItsElementTheDatabaseCollationSoAnyCollationOfTheColumnComparesWithoutAConflict()
    {
        Assert.Contains("COLLATE DATABASE_DEFAULT", Select("Id", Enumerable.Range(0, Count).Select(_ => (object)Guid.CreateVersion7())).Text, StringComparison.Ordinal);
        Assert.DoesNotContain("COLLATE", Select("Label", Enumerable.Range(0, Count).Select(i => (object)("v" + i))).Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Wide")]
    [InlineData("Old")]
    [InlineData("Zoned")]
    public void ATimeColumnThatOpenJsonCannotReadBackExactlyKeepsOneParameterPerValueAndTheLimitRefusesALongList(string column)
    {
        var values = Enumerable.Range(0, Count).Select(i => (object)new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(i));

        var refusal = Assert.Throws<SpoQueryNotSupportedException>(() => Select(column, values));
        Assert.Contains(SqlServerDialect.ParameterLimit.ToString(System.Globalization.CultureInfo.InvariantCulture), refusal.Message, StringComparison.Ordinal);
        Assert.Contains("OPENJSON", Select("Seen", values).Text, StringComparison.Ordinal);
    }

    [Fact]
    public void AListThatFitsTheLimitStaysOneParameterPerValue()
    {
        var statement = Select("Quantity", Integers(100));

        Assert.DoesNotContain("OPENJSON", statement.Text, StringComparison.Ordinal);
        Assert.True(statement.Parameters.Count >= 100);
    }
}
