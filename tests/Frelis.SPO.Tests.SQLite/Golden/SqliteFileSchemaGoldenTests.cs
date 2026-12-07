using Frelis.SPO.Provider.SQLite;
using Frelis.SPO.Provider.SQLite.Sql;
using Xunit;

namespace Frelis.SPO.Tests.Golden;

public sealed class SqliteFileSchemaGoldenTests
{
    [Fact]
    public void TheTenantFileSchemaMatchesTheGoldenFile() =>
        GoldenSql.VerifyText(FileSchemaGolden.TenantCase, string.Join(";\n", FileSchemaGolden.TenantTables(new SqliteProvider())
            .SelectMany(static table => new[] { SqliteDialect.Instance.RenderCreateTable(table) }.Concat(SqliteDialect.Instance.RenderCreateIndexes(table)))));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheCompanyFileSchemaMatchesTheGoldenFile(bool tenantMode) =>
        GoldenSql.VerifyText(FileSchemaGolden.CompanyCase(tenantMode), string.Join(";\n", FileSchemaGolden.CompanyTables(new SqliteProvider(), tenantMode)
            .SelectMany(static table => new[] { SqliteDialect.Instance.RenderCreateTable(table) }.Concat(SqliteDialect.Instance.RenderCreateIndexes(table)))));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheFileSchemaMatchesTheGoldenFile(bool switchesOn) =>
        GoldenSql.VerifyText(FileSchemaGolden.Case(switchesOn), string.Join(";\n", FileSchemaGolden.Tables(new SqliteProvider(), switchesOn)
            .SelectMany(static table => new[] { SqliteDialect.Instance.RenderCreateTable(table) }.Concat(SqliteDialect.Instance.RenderCreateIndexes(table)))));
}
