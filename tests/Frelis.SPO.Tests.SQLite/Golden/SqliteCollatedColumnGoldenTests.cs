using Frelis.SPO.Core.Sql;
using Frelis.SPO.Tests.Golden;
using Xunit;

namespace Frelis.SPO.Tests.SQLite.Golden;

/// <summary>The SQL of columns with a declared collation (D-154, card P1.F18.12): the table's DDL and a query over it, compared with the committed files.</summary>
public sealed class SqliteCollatedColumnGoldenTests
{
    private static readonly SqlRenderer Renderer = new(Frelis.SPO.Provider.SQLite.Sql.SqliteDialect.Instance, (_, value, _) => value ?? DBNull.Value);

    [Fact]
    public void TheCreatedTableMatchesTheGoldenFile() =>
        GoldenSql.VerifyText("collated-create-table", Frelis.SPO.Provider.SQLite.Sql.SqliteDialect.Instance.RenderCreateTable(GoldenSql.CollatedTable));

    public static TheoryData<string> Cases => [.. GoldenSql.CollatedColumnCaseNames];

    [Theory]
    [MemberData(nameof(Cases))]
    public void RenderedQueryMatchesTheGoldenFile(string name) => GoldenSql.VerifyText(name, GoldenSql.RenderCollatedColumn(Renderer, name));
}
