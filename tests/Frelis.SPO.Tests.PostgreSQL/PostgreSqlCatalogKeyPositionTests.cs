using Frelis.SPO.Provider.PostgreSQL.Sql;
using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

/// <summary>The primary key position of a catalog column counts key columns only; an INCLUDE column of the key index is none. Needs no server.</summary>
public sealed class PostgreSqlCatalogKeyPositionTests
{
    [Fact]
    public void ThePrimaryKeyPositionExcludesIncludedColumns()
    {
        Assert.Contains("i.indisprimary", PostgreSqlDialect.CatalogPrimaryKeyPosition, StringComparison.Ordinal);
        Assert.Contains("k.position <= i.indnkeyatts", PostgreSqlDialect.CatalogPrimaryKeyPosition, StringComparison.Ordinal);
    }
}
