using Frelis.SPO.Core.Sql;
using Frelis.SPO.Provider.SqlServer.Sql;
using Frelis.SPO.Tests.Golden;
using Xunit;

namespace Frelis.SPO.Tests.SqlServer.Golden;

/// <summary>
/// An order by a culture on SQL Server (cards P1.F18.12 and P1.F18.20, D-154): <c>COLLATE</c> with the mapped Windows collation, compared
/// with the committed files. The Unicode order (<c>Latin1_General_100</c>) exists on every server, so it needs no declaration.
/// </summary>
public sealed class SqlServerCollationGoldenTests
{
    private static readonly SqlRenderer Renderer = new(new SqlServerDialect("dbo"), (_, value, _) => value ?? DBNull.Value);

    public static TheoryData<string> Cases => [.. GoldenSql.CollationCaseNames];

    [Theory]
    [MemberData(nameof(Cases))]
    public void RenderedCultureOrderMatchesTheGoldenFile(string name) =>
        GoldenSql.VerifyText(name, GoldenSql.RenderCollation(Renderer, new Frelis.SPO.Provider.SqlServer.SqlServerProvider("Server=127.0.0.1,1;Connect Timeout=1"), name));

    [Theory]
    [InlineData("spo_hr_hr; DROP TABLE x; --")]
    [InlineData("Latin1_General_100_BIN2")]
    [InlineData("spo_ja_jp")]
    [InlineData("spo_xx_nope")]
    public void TheDialectRendersOnlyAMappedFrankenSpoCollation(string collation) =>
        Assert.Throws<ArgumentException>(() => ((ISqlDialect)new SqlServerDialect("dbo")).OrderingKey("[Name]",
            new Frelis.SPO.Abstractions.Schema.SchemaColumn("Name", Frelis.SPO.Abstractions.Schema.SpoStorageType.String, false), false, collation));
}
