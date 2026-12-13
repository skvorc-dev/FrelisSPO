using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Sql;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Sql;

/// <summary>Card P1.CR.19: widening a lookup value past a column's length keeps the checks of the column's kind.</summary>
public sealed class QueryValueTests
{
    private static SchemaColumn Fixed(int size) =>
        new("Code", SpoStorageType.String, false) { ExistingStorage = new(ExistingColumnKind.FixedText, size) };

    private static object Convert(SchemaColumn column, object? value) =>
        SqlRenderer.QueryValue((c, v, t) => ExistingColumnValues.Write(v!, c, c.ExistingStorage!.Value, t), column, value, "T");

    [Theory]
    [InlineData("A   ")]
    [InlineData("ABCD ")]
    public void ATrailingSpaceInALookupOfAFixedTextColumnIsRefusedAlsoWhenTheTextIsTooLong(string value)
    {
        var error = Assert.Throws<SpoValueException>(() => Convert(Fixed(3), value));
        Assert.Equal(SpoValueException.TextTrailingSpaceCode, error.Code);
    }

    [Theory]
    [InlineData("A")]
    [InlineData("ABCDEF")]
    public void AValidLookupOfAFixedTextColumnPassesAlsoWhenTheTextIsTooLong(string value) =>
        Assert.Equal(value, Convert(Fixed(3), value));

    [Fact]
    public void ABoundedTextColumnStillTakesALongLookupWithTrailingSpaces()
    {
        var bounded = new SchemaColumn("Code", SpoStorageType.String, false) { ExistingStorage = new(ExistingColumnKind.BoundedText, 3) };
        Assert.Equal("ABCD ", Convert(bounded, "ABCD "));
    }
}
