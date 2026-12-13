using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Provider.SqlServer.Data;
using Frelis.SPO.Provider.SqlServer.Sql;
using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

/// <summary>Constants of a query against a mapped column keep their logical value; only a write is checked against the physical range (P1.CR.1b).</summary>
public sealed class SqlServerExistingStorageQueryTests
{
    private static readonly SchemaTable Table = new("Stock",
    [
        new("Id", SpoStorageType.Int32, false),
        new("Quantity", SpoStorageType.Int32, false) { ExistingStorage = new(ExistingColumnKind.Int16) },
    ], ["Id"]);

    private static SqlStatement Render(SpoComparisonOperator op, int value) =>
        new SqlRenderer(new SqlServerDialect("dbo"), (column, v, table) => SqlServerValueConverter.ToStored(column, v, table))
            .Select(new SpoQuery(Table, new SpoComparisonPredicate("Quantity", op, value), [], null, null, ["Id"]));

    [Theory]
    [InlineData(SpoComparisonOperator.LessThan, 30000)]
    [InlineData(SpoComparisonOperator.LessThan, 40000)]
    [InlineData(SpoComparisonOperator.GreaterThan, -40000)]
    public void AComparisonConstantOutsideThePhysicalRangeIsNotARangeError(SpoComparisonOperator op, int value)
    {
        var statement = Render(op, value);

        Assert.Equal(value, Convert.ToInt32(Assert.Single(statement.Parameters)));
    }

    private static SqlStatement RenderIn(params int[] values) =>
        new SqlRenderer(new SqlServerDialect("dbo"), (column, v, table) => SqlServerValueConverter.ToStored(column, v, table))
            .Select(new SpoQuery(Table, new SpoKeyInPredicate(["Quantity"], [.. values.Select(v => (IReadOnlyList<object>)[v])]), [], null, null, ["Id"]));

    [Fact]
    public void AnInListWithValuesOutsideThePhysicalRangeKeepsThemAsWiderParametersSoNoneMatchesAndNoneFails()
    {
        var statement = RenderIn(40000, 5, -40000);

        // The list is padded to its bucket with the last value.
        Assert.Equal([-40000, 5, 40000], statement.Parameters.Select(Convert.ToInt32).Distinct().Order().ToArray());
        Assert.Equal([typeof(short), typeof(int)], statement.Parameters.Select(p => p.GetType()).Distinct().Order(Comparer<Type>.Create((a, b) => string.CompareOrdinal(a.Name, b.Name))).ToArray());
    }

    [Fact]
    public void ALongInListOnAMappedNarrowColumnDoesNotFailOnAnOutOfRangeValue()
    {
        var statement = RenderIn([.. Enumerable.Range(39_990, 40)]);

        Assert.True(statement.Parameters.Count >= 40);
    }

    [Fact]
    public void AnUpdateOrDeleteFilterWithAnInListOnANarrowColumnDoesNotFailOnAnOutOfRangeValue()
    {
        var renderer = new SqlRenderer(new SqlServerDialect("dbo"), (column, v, table) => SqlServerValueConverter.ToStored(column, v, table));
        var where = new SpoKeyInPredicate(["Quantity"], [[40000], [3]]);
        var delete = Assert.Single(renderer.Bulk(new BulkCommand(Table, where, null, [])));
        Assert.Equal(2, delete.Parameters.Count);
    }

    [Fact]
    public void AnInListOnAColumnNamedLikeTheListElementNeverComparesTheElementWithItself()
    {
        SchemaTable table = new("Clash",
        [
            new("Id", SpoStorageType.Int32, false),
            new("spo_value", SpoStorageType.Int32, false) { ExistingStorage = new(ExistingColumnKind.Int32) },
        ], ["Id"]);
        var renderer = new SqlRenderer(new SqlServerDialect("dbo"), (column, v, t) => SqlServerValueConverter.ToStored(column, v, t));
        var where = new SpoKeyInPredicate(["spo_value"], [.. Enumerable.Range(1, 3000).Select(v => (IReadOnlyList<object>)[v])]);

        var select = renderer.Select(new SpoQuery(table, where, [], null, null, ["Id"]));
        var delete = Assert.Single(renderer.Bulk(new BulkCommand(table, where, null, [])));

        foreach (var sql in new[] { select.Text, delete.Text })
        {
            Assert.Contains("OPENJSON", sql);
            Assert.Contains("[spo_list_value]", sql);
            Assert.DoesNotContain("WITH ([spo_value]", sql);
        }
    }

    [Fact]
    public void AWrittenValueOutsideThePhysicalRangeIsStillRefused()
    {
        var column = Table.Columns[1];
        var refusal = Assert.Throws<SpoValueException>(() => ExistingColumnValues.Write(40000, column, column.ExistingStorage!.Value, "Stock"));
        Assert.Equal(SpoValueException.ValueOutsideColumnRangeCode, refusal.Code);
    }

    [Fact]
    public void ANegatedSmallintColumnIsWidenedBeforeTheMinusSoTheMinimumCanBeNegated()
    {
        var renderer = new SqlRenderer(new SqlServerDialect("dbo"), (column, v, table) => SqlServerValueConverter.ToStored(column, v, table));
        var negated = new SpoNegateValueExpression(new SpoColumnValueExpression("Quantity", SpoStorageType.Int32), SpoStorageType.Int32);
        var statement = renderer.Select(new SpoQuery(Table, null, [], null, null, ["Quantity"]) { SelectExpressions = [negated] });

        Assert.Contains("(-(CAST([Quantity] AS int)))", statement.Text, StringComparison.Ordinal);
    }

    private static readonly SchemaColumn Label = new("Label", SpoStorageType.String, false) { ExistingStorage = new(ExistingColumnKind.BoundedText, 24) };

    [Fact]
    public void AMappedKeyRefusesATrailingSpaceButAnOrdinaryColumnKeepsIt()
    {
        var refusal = Assert.Throws<SpoValueException>(() => SqlServerValueConverter.ToStored(Label, "A ", "Stock", 24));
        Assert.Equal(SpoValueException.TextTrailingSpaceCode, refusal.Code);
        Assert.Equal("A ", SqlServerValueConverter.ToStored(Label, "A ", "Stock", -24));
        Assert.Equal("A", SqlServerValueConverter.ToStored(Label, "A", "Stock", 24));
    }

    [Fact]
    public void ALookupTextLongerThanTheMappedColumnMatchesNothingInsteadOfFailing()
    {
        var table = new SchemaTable("Stock", [new("Id", SpoStorageType.Int32, false), Label], ["Id"]);
        var renderer = new SqlRenderer(new SqlServerDialect("dbo"), (column, v, name) => SqlServerValueConverter.ToStored(column, v, name));
        var longText = new string('x', 30);
        var statement = renderer.Select(new SpoQuery(table, new SpoComparisonPredicate("Label", SpoComparisonOperator.Equal, longText), [], null, null, ["Id"]));

        Assert.Equal(longText, Assert.Single(statement.Parameters));
        Assert.Throws<SpoValueException>(() => SqlServerValueConverter.ToStored(Label, longText, "Stock", 24));
    }

    [Theory]
    [InlineData("Variable", "Fixed")]
    [InlineData("Fixed", "Variable")]
    public void FixedAndVariableTextColumnsCompareTheSameInEitherOrder(string left, string right)
    {
        var table = new SchemaTable("Stock",
        [
            new("Id", SpoStorageType.Int32, false),
            new("Variable", SpoStorageType.String, false) { ExistingStorage = new(ExistingColumnKind.BoundedText, 24) },
            new("Fixed", SpoStorageType.String, false) { ExistingStorage = new(ExistingColumnKind.FixedText, 24) },
        ], ["Id"]);
        var renderer = new SqlRenderer(new SqlServerDialect("dbo"), (column, v, name) => SqlServerValueConverter.ToStored(column, v, name));
        var statement = renderer.Select(new SpoQuery(table, new SpoColumnComparisonPredicate(left, SpoComparisonOperator.Equal, right), [], null, null, ["Id"]));

        Assert.DoesNotContain("DATALENGTH", statement.Text, StringComparison.Ordinal);
    }
}
