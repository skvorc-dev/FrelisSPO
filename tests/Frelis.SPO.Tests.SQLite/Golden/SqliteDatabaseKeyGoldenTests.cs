using Frelis.SPO.Tests.Golden;
using Xunit;

namespace Frelis.SPO.Tests.SQLite.Golden;

/// <summary>The DDL of keys SQLite generates (card P1.F20.1), compared with the committed file. SQLite refuses them in tenant mode (SPO1492).</summary>
public sealed class SqliteDatabaseKeyGoldenTests
{
    [Fact]
    public void TheInsertsReturnTheKeyAsInTheGoldenFile() =>
        GoldenSql.VerifyText("database-key-inserts", DatabaseKeyGolden.Inserts(Frelis.SPO.Provider.SQLite.Data.SqliteSpoConnection.Renderer,
            new Frelis.SPO.Provider.SQLite.SqliteProvider(), tenantMode: false));

    [Fact]
    public void TheCreatedSchemaMatchesTheGoldenFile()
    {
        var dialect = Frelis.SPO.Provider.SQLite.Sql.SqliteDialect.Instance;
        GoldenSql.VerifyText("database-key-schema", string.Join(";\n",
            DatabaseKeyGolden.Tables(new Frelis.SPO.Provider.SQLite.SqliteProvider(), tenantMode: false)
                .SelectMany(table => new[] { dialect.RenderCreateTable(table) }.Concat(dialect.RenderCreateIndexes(table)))));
    }
}
