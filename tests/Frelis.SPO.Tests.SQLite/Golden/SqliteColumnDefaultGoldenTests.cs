using Frelis.SPO.Provider.SQLite;
using Frelis.SPO.Provider.SQLite.Sql;
using Frelis.SPO.Tests.Conformance;
using Frelis.SPO.Tests.Golden;
using Xunit;

namespace Frelis.SPO.Tests.SQLite.Golden;

public sealed class SqliteColumnDefaultGoldenTests
{
    [Fact]
    public void FreshAndMigratedColumnDefaults()
    {
        var provider = new SqliteProvider();
        var dialect = SqliteDialect.Instance;
        GoldenSql.VerifyText("column-defaults", DeclaredDefaultModule.RenderGolden(provider, dialect.RenderCreateTable));
    }
}
