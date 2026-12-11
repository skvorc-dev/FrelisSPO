using Frelis.SPO.Core.Sql;
using Frelis.SPO.Provider.SqlServer;
using Frelis.SPO.Provider.SqlServer.Sql;
using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

/// <summary>The rendered ordinal name test of a type view; no server is needed.</summary>
public sealed class SqlServerOrdinalTextInTests
{
    private static readonly ISqlDialect Dialect = new SqlServerDialect("dbo");

    [Fact]
    public void BothLengthsAreCountedUnderTheSameCollation()
    {
        var sql = Dialect.OrdinalTextIn("[Name]", ["N'Invoice'"]);

        var collation = SqlServerActivationChecks.RequiredCollation;
        Assert.Contains($"LEN([Name] COLLATE {collation} + N'.') = LEN(N'Invoice' COLLATE {collation} + N'.')", sql, StringComparison.Ordinal);
    }
}
