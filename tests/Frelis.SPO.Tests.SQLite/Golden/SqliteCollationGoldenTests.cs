using Frelis.SPO.Core.Sql;
using Frelis.SPO.Provider.SQLite.Sql;
using Frelis.SPO.Tests.Golden;
using Xunit;

namespace Frelis.SPO.Tests.SQLite.Golden;

/// <summary>The SQL of an order by a culture on SQLite (card P1.F18.12, D-154): <c>COLLATE "spo_…"</c> on each such key, compared with the committed files.</summary>
public sealed class SqliteCollationGoldenTests
{
    private static readonly SqlRenderer Renderer = new(SqliteDialect.Instance, (_, value, _) => value ?? DBNull.Value);

    public static TheoryData<string> Cases => [.. GoldenSql.CollationCaseNames];

    [Fact]
    public void TheDefaultCollationAppearsInTheTableDeclaration()
    {
        var model = DefaultCollationTests.Builder().UseDefaultCollation("hr-HR", ignoreCase: true)
            .Build(new Frelis.SPO.Provider.SQLite.SqliteProvider());
        var table = model.Schema.Tables.Single(t => t.Name == "DcWord");
        GoldenSql.VerifyText("default-collation-table", SqliteDialect.Instance.RenderCreateTable(table));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void RenderedCultureOrderMatchesTheGoldenFile(string name) =>
        GoldenSql.VerifyText(name, GoldenSql.RenderCollation(Renderer, new Frelis.SPO.Provider.SQLite.SqliteProvider(), name));
}
