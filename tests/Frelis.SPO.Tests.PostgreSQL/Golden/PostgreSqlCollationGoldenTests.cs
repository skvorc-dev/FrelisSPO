using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Provider.PostgreSQL.Sql;
using Frelis.SPO.Tests.Golden;
using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL.Golden;

/// <summary>
/// An order by a culture on PostgreSQL (cards P1.F18.12 and P1.F18.20, D-154): <c>COLLATE "spo_…"</c> with the ICU collation of the schema.
/// PostgreSQL has only the collations the model declares, so the Unicode order of the translated case, which the model does not
/// declare, is refused (SPO1236).
/// </summary>
public sealed class PostgreSqlCollationGoldenTests
{
    private static readonly SqlRenderer Renderer = new(PostgreSqlDialect.Instance, (_, value, _) => value ?? DBNull.Value);

    private static Frelis.SPO.Provider.PostgreSQL.PostgreSqlProvider Provider() =>
        new(Npgsql.NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Timeout=1"));

    [Fact]
    public void RenderedCultureOrderMatchesTheGoldenFile() =>
        GoldenSql.VerifyText("query-order-culture", GoldenSql.RenderCollation(Renderer, Provider(), "query-order-culture"));

    [Fact]
    public void AnOrderByACollationTheModelDoesNotDeclareIsRefused()
    {
        var refused = Assert.Throws<SpoObjectSpaceException>(() => GoldenSql.RenderCollation(Renderer, Provider(), "query-order-culture-translated"));

        Assert.Equal(SpoObjectSpaceException.OrderingCollationNotDeclared, refused.Code);
    }

    [Theory]
    [InlineData("spo_hr_hr\" ; DROP TABLE x; --")]
    [InlineData("C")]
    [InlineData("spo_xx_nope")]
    [InlineData("SPO_HR_HR")]
    public void TheDialectRendersOnlyAFrankenSpoCollationName(string collation) =>
        Assert.Throws<ArgumentException>(() => ((ISqlDialect)PostgreSqlDialect.Instance).OrderingKey("\"Name\"",
            new Frelis.SPO.Abstractions.Schema.SchemaColumn("Name", Frelis.SPO.Abstractions.Schema.SpoStorageType.String, false), false, collation));
}
