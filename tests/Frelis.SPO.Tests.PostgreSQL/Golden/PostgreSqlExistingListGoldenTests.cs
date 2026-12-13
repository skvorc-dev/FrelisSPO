using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Provider.PostgreSQL.Data;
using Frelis.SPO.Provider.PostgreSQL.Sql;
using NpgsqlTypes;
using Xunit;

namespace Frelis.SPO.Tests.Golden;

/// <summary>P1.Q.LONGLIST on PostgreSQL: a key list over a column mapped to an existing type is one array parameter of the column's own array type.</summary>
public sealed class PostgreSqlExistingListGoldenTests
{
    private static readonly SqlRenderer Renderer = new(PostgreSqlDialect.Instance, PostgreSqlValueConverter.ToStored);

    private static readonly SchemaTable Table = new("Stock",
    [
        new("Id", SpoStorageType.Guid, false) { ExistingStorage = new(ExistingColumnKind.FixedText, 36) },
        new("Quantity", SpoStorageType.Int32, false) { ExistingStorage = new(ExistingColumnKind.Int16) },
        new("Count", SpoStorageType.Int32, false) { ExistingStorage = new(ExistingColumnKind.Int32) },
        new("Total", SpoStorageType.Int64, false) { ExistingStorage = new(ExistingColumnKind.Int64) },
        new("Flag", SpoStorageType.Boolean, false) { ExistingStorage = new(ExistingColumnKind.Int16) },
        new("Label", SpoStorageType.String, false) { ExistingStorage = new(ExistingColumnKind.BoundedText, 24) },
        new("Code", SpoStorageType.String, false) { ExistingStorage = new(ExistingColumnKind.FixedText, 8) },
        new("Note", SpoStorageType.String, false) { ExistingStorage = new(ExistingColumnKind.Text) },
        new("Token", SpoStorageType.Guid, false) { ExistingStorage = new(ExistingColumnKind.Text) },
        new("Balance", SpoStorageType.Decimal, false) { Precision = 12, Scale = 2, ExistingStorage = new(ExistingColumnKind.Decimal, 20, 4) },
        new("Seen", SpoStorageType.DateTime, false) { ExistingStorage = new(ExistingColumnKind.Timestamp, 6) },
    ], ["Id"]);

    private const int Count = 40_000;

    private static SqlStatement Select(string column, IEnumerable<object> values, bool negated = false)
    {
        SpoPredicate where = new SpoKeyInPredicate([column], [.. values.Select(v => (IReadOnlyList<object>)[v])]);
        if (negated)
            where = new SpoNotPredicate(where);
        return Renderer.Select(new SpoQuery(Table, where, [], null, null, ["Id"]));
    }

    private static IEnumerable<object> Integers(int first = 40_000) => Enumerable.Range(first, Count).Select(i => (object)i);

    [Fact]
    public void ExistingColumnListsMatchTheGoldenFile()
    {
        var lines = new List<string>
        {
            "int16: " + Select("Quantity", Integers()).Text,
            "int16-negated: " + Select("Quantity", Integers(), negated: true).Text,
            "int32: " + Select("Count", Integers()).Text,
            "int64: " + Select("Total", Enumerable.Range(0, Count).Select(i => (object)(5_000_000_000L + i))).Text,
            "smallint-flag: " + Select("Flag", [true, false]).Text,
            "varchar-text: " + Select("Label", Enumerable.Range(0, Count).Select(i => (object)("v" + i))).Text,
            "char-text: " + Select("Code", Enumerable.Range(0, Count).Select(i => (object)("c" + i))).Text,
            "text: " + Select("Note", Enumerable.Range(0, Count).Select(i => (object)("n" + i))).Text,
            "char-guid: " + Select("Id", Enumerable.Range(0, Count).Select(_ => (object)Guid.CreateVersion7())).Text,
            "text-guid: " + Select("Token", Enumerable.Range(0, Count).Select(_ => (object)Guid.CreateVersion7())).Text,
            "numeric: " + Select("Balance", Enumerable.Range(0, Count).Select(i => (object)(i / 100m))).Text,
            "timestamp: " + Select("Seen", Enumerable.Range(0, Count).Select(i => (object)new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(i))).Text,
        };
        GoldenSql.VerifyText("existing-column-lists", string.Join("\n", lines));
    }

    [Theory]
    [InlineData("Quantity", NpgsqlDbType.Bigint, typeof(long[]))]
    [InlineData("Count", NpgsqlDbType.Bigint, typeof(long[]))]
    [InlineData("Total", NpgsqlDbType.Bigint, typeof(long[]))]
    public void IntegersOfAnyWidthTravelAsOneBigintArrayWhichTheColumnWidensSoAnOutOfRangeValueMatchesNothingAndFailsNothing(string column, NpgsqlDbType element, Type array)
    {
        var statement = Select(column, Integers(32_000).Concat([(object)(-40_000), 5]));

        var parameter = Assert.IsType<PostgreSqlExistingParameter>(Assert.Single(statement.Parameters));
        Assert.True(parameter.IsList);
        Assert.Equal(element | NpgsqlDbType.Array, parameter.ParameterType);
        Assert.IsType(array, parameter.Value);
        Assert.Contains(-40_000L, (long[])parameter.Value);
    }

    [Theory]
    [InlineData("Label", NpgsqlDbType.Varchar)]
    [InlineData("Code", NpgsqlDbType.Char)]
    [InlineData("Note", NpgsqlDbType.Text)]
    [InlineData("Id", NpgsqlDbType.Char)]
    [InlineData("Token", NpgsqlDbType.Text)]
    public void TextKeepsTheColumnsOwnTypeSoItsComparisonIsTheOneOfAParameterPerValue(string column, NpgsqlDbType element)
    {
        object Value(int i) => column is "Id" or "Token" ? Guid.CreateVersion7() : "v" + i;
        var statement = Select(column, Enumerable.Range(0, 100).Select(Value));

        var parameter = Assert.IsType<PostgreSqlExistingParameter>(Assert.Single(statement.Parameters));
        Assert.Equal(element | NpgsqlDbType.Array, parameter.ParameterType);
        Assert.Equal(100, Assert.IsType<string[]>(parameter.Value).Length);
    }

    [Fact]
    public void TheValuesOfAListAreArrayElementsNeverPartOfTheStatement()
    {
        string[] hostile = ["x'; DROP TABLE t; --", "a%b", "/* c */ OR 1=1", "\"quoted\"", "\\", "it's"];
        var statement = Select("Label", hostile);

        foreach (var text in hostile)
            Assert.DoesNotContain(text, statement.Text, StringComparison.Ordinal);
        Assert.Equal(hostile, Assert.IsType<string[]>(Assert.IsType<PostgreSqlExistingParameter>(Assert.Single(statement.Parameters)).Value));
    }

    [Fact]
    public void ATextLongerThanItsBoundedColumnStaysInTheArrayAndIsNeverCut()
    {
        var tooLong = new string('x', 100);
        var statement = Select("Label", ["a", tooLong]);

        Assert.Equal(["a", tooLong], Assert.IsType<string[]>(Assert.IsType<PostgreSqlExistingParameter>(Assert.Single(statement.Parameters)).Value));
    }
}
