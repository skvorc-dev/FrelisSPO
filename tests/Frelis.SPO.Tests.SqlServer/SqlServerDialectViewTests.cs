using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Provider.SqlServer.Sql;
using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

/// <summary>SQL Server dialect security and canonical view-key tests (card P1.F19.2b).</summary>
public sealed class SqlServerDialectViewTests
{
    private static readonly SqlServerDialect Dialect = new("dbo");

    [Fact]
    public void StringMatchOnCollatedColumnDoesNotCorruptLiteralContainingColumnLike()
    {
        var column = new SchemaColumn("Name", SpoStorageType.String, false) { Collation = "de-DE" };
        var literal = "N'prefix [Name] LIKE suffix'";

        var sql = Dialect.StringMatch(SpoStringMatchKind.Contains, "[Name]", literal, column);

        // Collation must be applied only to the column operand, never inside the literal text.
        Assert.Contains("[Name] COLLATE Latin1_General_100_BIN2 LIKE ", sql, StringComparison.Ordinal);
        Assert.Contains("N'prefix [Name] LIKE suffix'", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("N'prefix [Name] COLLATE", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void BackslashBeforeCrOrLfInLiteralIsRefused()
    {
        var column = new SchemaColumn("Note", SpoStorageType.String, false);

        Assert.Throws<SpoQueryNotSupportedException>(() => Dialect.Literal(column, "a\\\nb"));
        Assert.Throws<SpoQueryNotSupportedException>(() => Dialect.Literal(column, "a\\\rb"));
        // Plain backslash not followed by CR/LF is accepted.
        Assert.Equal("N'a\\b'", Dialect.Literal(column, "a\\b"));
    }

    [Fact]
    public void ViewKeyLowercasesGuidToMatchSpoViewKeyOf()
    {
        var guidCol = new SchemaColumn("CompanyId", SpoStorageType.Guid, false);
        var intCol = new SchemaColumn("Year", SpoStorageType.Int32, false);

        var sql = Dialect.ViewKey([("[CompanyId]", guidCol), ("[Year]", intCol)]);

        // The stored byte arrangement of SqlServerGuids is moved back to the Guid's own text, lower case (card P1.F19.4 fix).
        Assert.Contains("REPLACE(LOWER(CAST([CompanyId] AS nchar(36))), N'-', N'')", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("AS nvarchar(40)))", sql.Split("N'|'")[0], StringComparison.Ordinal);
    }
}
