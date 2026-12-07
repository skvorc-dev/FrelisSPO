using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Provider.PostgreSQL.Sql;
using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

/// <summary>PostgreSQL dialect literal and view-key tests (card P1.F19.2b).</summary>
public sealed class PostgreSqlDialectViewTests
{
    [Fact]
    public void BackslashBeforeCrOrLfUsesEscapeStringSafeUnderStandardConformingStringsOff()
    {
        var column = new SchemaColumn("Note", SpoStorageType.String, false);

        var lf = PostgreSqlDialect.Instance.Literal(column, "a\\\nb");
        var cr = PostgreSqlDialect.Instance.Literal(column, "a\\\rb");

        Assert.StartsWith("E'", lf, StringComparison.Ordinal);
        Assert.StartsWith("E'", cr, StringComparison.Ordinal);
        Assert.Contains("\\\\", lf, StringComparison.Ordinal);
        Assert.Contains("\\\\", cr, StringComparison.Ordinal);
    }

    [Fact]
    public void ViewKeyUsesEscapeStringsForBackslashAndPipe()
    {
        var strCol = new SchemaColumn("Name", SpoStorageType.String, false);
        var guidCol = new SchemaColumn("CompanyId", SpoStorageType.Guid, false);

        var sql = PostgreSqlDialect.Instance.ViewKey([("\"Name\"", strCol), ("\"CompanyId\"", guidCol)]);

        Assert.Contains("E'\\\\'", sql, StringComparison.Ordinal);
        Assert.Contains("E'\\\\|'", sql, StringComparison.Ordinal);
        Assert.Contains("E'\\\\N'", sql, StringComparison.Ordinal);
        Assert.Contains("CAST(\"CompanyId\" AS text)", sql, StringComparison.Ordinal);
    }
}
