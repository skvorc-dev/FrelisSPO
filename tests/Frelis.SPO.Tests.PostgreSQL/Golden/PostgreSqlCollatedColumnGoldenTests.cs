using Frelis.SPO.Core.Sql;
using Frelis.SPO.Tests.Golden;
using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL.Golden;

/// <summary>The SQL of columns with a declared collation (D-154, card P1.F18.20): the table's DDL and a query over it, compared with the committed files.</summary>
public sealed class PostgreSqlCollatedColumnGoldenTests
{
    private static readonly SqlRenderer Renderer = new(Frelis.SPO.Provider.PostgreSQL.Sql.PostgreSqlDialect.Instance, (_, value, _) => value ?? DBNull.Value);

    [Fact]
    public void TheCreatedTableMatchesTheGoldenFile() =>
        GoldenSql.VerifyText("collated-create-table", string.Join("\n", [.. Frelis.SPO.Provider.PostgreSQL.Sql.PostgreSqlCollations.CreateStatements(GoldenSql.CollatedTable.Columns), Frelis.SPO.Provider.PostgreSQL.Sql.PostgreSqlDialect.Instance.RenderCreateTable(GoldenSql.CollatedTable)]));

    public static TheoryData<string> Cases => [.. GoldenSql.CollatedColumnCaseNames];

    [Theory]
    [MemberData(nameof(Cases))]
    public void RenderedQueryMatchesTheGoldenFile(string name) => GoldenSql.VerifyText(name, GoldenSql.RenderCollatedColumn(Renderer, name));
}
