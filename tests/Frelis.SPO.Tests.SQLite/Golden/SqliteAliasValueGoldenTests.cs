using Frelis.SPO.Core.Sql;
using Frelis.SPO.Provider.SQLite.Sql;
using Xunit;

namespace Frelis.SPO.Tests.Golden;

/// <summary>Card P1.F5e.2b on SQLite (with <c>ScaledInteger</c> decimal storage).</summary>
public sealed class SqliteAliasValueGoldenTests
{
    private static readonly SqlRenderer Renderer = new(SqliteDialect.Instance, Frelis.SPO.Provider.SQLite.Data.SqliteValueConverter.ToStored);

    [Fact]
    public void ValueAliasStatementsMatchTheGoldenFile() =>
        GoldenSql.VerifyText("alias-values", AliasValueGolden.Render(Renderer, SqliteDialect.Instance,
            new Frelis.SPO.Provider.SQLite.SqliteProvider()));

    [Fact]
    public void WiderScalarAliasStatementsMatchTheGoldenFile() =>
        GoldenSql.VerifyText("alias-wider-scalars", AliasValueGolden.RenderWider(Renderer, SqliteDialect.Instance,
            new Frelis.SPO.Provider.SQLite.SqliteProvider()));

    [Fact]
    public void ChildAliasStatementsMatchTheGoldenFile() =>
        GoldenSql.VerifyText("alias-child-collections", AliasValueGolden.RenderChildren(Renderer, SqliteDialect.Instance,
            new Frelis.SPO.Provider.SQLite.SqliteProvider()));
}
