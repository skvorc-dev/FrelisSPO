using Frelis.SPO.Core.Sql;
using Frelis.SPO.Provider.SQLite.Sql;
using Xunit;

namespace Frelis.SPO.Tests.Golden;

/// <summary>Card P1.F5e.5 on SQLite.</summary>
public sealed class SqliteHierarchyAliasDelayedGoldenTests
{
    private static readonly SqlRenderer Renderer = new(SqliteDialect.Instance, Frelis.SPO.Provider.SQLite.Data.SqliteValueConverter.ToStored);

    [Fact]
    public void HierarchyDelayedAndAliasStatementsMatchTheGoldenFile() =>
        GoldenSql.VerifyText("hierarchy-delayed-alias", HierarchyAliasDelayedGolden.Render(Renderer, SqliteDialect.Instance,
            new Frelis.SPO.Provider.SQLite.SqliteProvider()));
}
