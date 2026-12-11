using Frelis.SPO.Core.Sql;
using Frelis.SPO.Provider.PostgreSQL.Sql;
using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

/// <summary>The rendered ordinal name test of a type view; no server is needed.</summary>
public sealed class PostgreSqlOrdinalTextInTests
{
    private static readonly ISqlDialect Dialect = PostgreSqlDialect.Instance;

    [Fact]
    public void TheStoredTextOfAFixedWidthColumnIsNotCastToTextWhichDropsItsTrailingSpaces()
    {
        var sql = Dialect.OrdinalTextIn("\"Name\"", ["'Invoice '"]);

        Assert.DoesNotContain("AS text", sql, StringComparison.Ordinal);
        Assert.Equal("""("Name" IS NOT NULL AND format('%s', "Name") COLLATE "C" IN ('Invoice '))""", sql);
    }

    [Fact]
    public void ANullNameIsLeftOutBeforeItIsFormattedAsAnEmptyText()
    {
        var sql = Dialect.OrdinalTextIn("\"Name\"", ["''"]);

        Assert.StartsWith("(\"Name\" IS NOT NULL AND ", sql, StringComparison.Ordinal);
    }
}
