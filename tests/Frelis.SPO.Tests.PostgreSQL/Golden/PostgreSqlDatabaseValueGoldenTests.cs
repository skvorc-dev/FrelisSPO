using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Provider.PostgreSQL.Sql;
using Frelis.SPO.Tests.Conformance;
using Frelis.SPO.Tests.Golden;
using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL.Golden;

/// <summary>Columns the database fills on PostgreSQL (card P1.F20.6): the created table declares them plainly and no insert names them.</summary>
public sealed class PostgreSqlDatabaseValueGoldenTests
{
    [Fact]
    public void TheCreatedSchemaAndTheInsertMatchTheGoldenFile()
    {
        var dialect = PostgreSqlDialect.Instance;
        var model = new SpoModelBuilder().AddModule<DvModule>()
            .Build(new Frelis.SPO.Provider.PostgreSQL.PostgreSqlProvider(Npgsql.NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Timeout=1")));
        var table = Assert.Single(model.Schema.Tables);
        var renderer = new SqlRenderer(dialect, Frelis.SPO.Provider.PostgreSQL.Data.PostgreSqlValueConverter.ToStored);
        var values = new object[table.Columns.Count];
        Array.Fill(values, DBNull.Value);

        GoldenSql.VerifyText("database-value-schema", dialect.RenderCreateTable(table) + "\n" + renderer.Insert(table, values).Text);
    }
}
