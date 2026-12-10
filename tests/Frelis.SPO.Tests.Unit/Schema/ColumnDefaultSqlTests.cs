using Frelis.SPO.Core.Sql;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Schema;

public sealed class ColumnDefaultSqlTests
{
    [Theory]
    [InlineData("  (40 + 2)  ")]
    [InlineData("current_timestamp")]
    [InlineData("CAST(-42 AS integer)")]
    [InlineData("COALESCE(NULL, 'it''s literal text')")]
    [InlineData("CASE WHEN 1 = 1 THEN 7 ELSE 6 END")]
    public void AcceptsOneScalarExpression(string sql) => Assert.True(ColumnDefaultSql.IsExpression(sql));

    [Theory]
    [InlineData("")]
    [InlineData("()")]
    [InlineData("1, 2")]
    [InlineData("(1, 2)")]
    [InlineData("1 +")]
    [InlineData("1; 2")]
    [InlineData("1) NOT NULL")]
    [InlineData("1 /* comment */")]
    [InlineData("1 -- comment")]
    [InlineData("(SELECT 1)")]
    [InlineData("'unclosed")]
    [InlineData("$$value$$")]
    [InlineData("(1 +\n2)")]
    public void RefusesExpressionsWithoutASafeBoundary(string sql) => Assert.False(ColumnDefaultSql.IsExpression(sql));

    [Fact]
    public void ComparingDefaultsKeepsQuotedTextAndIgnoresOuterParentheses()
    {
        Assert.True(ColumnDefaultSql.Same("((40 + 2))", "40+2"));
        Assert.True(ColumnDefaultSql.Same("(CURRENT_TIMESTAMP)", "current_timestamp"));
        Assert.False(ColumnDefaultSql.Same("'Pending'", "'pending'"));
        Assert.False(ColumnDefaultSql.Same("'a b'", "'ab'"));
    }
}
