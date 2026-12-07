using Frelis.SPO.Core.Model;
using Frelis.SPO.Provider.PostgreSQL.Sql;
using Frelis.SPO.Tests.Conformance;
using Frelis.SPO.Tests.Golden;
using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL.Golden;

/// <summary>The DDL of classes with a legacy delete marker on PostgreSQL (card P1.F20.3a), compared with the committed file.</summary>
public sealed class PostgreSqlLegacyMarkerGoldenTests
{
    [Fact]
    public void TheCreatedSchemaMatchesTheGoldenFile()
    {
        var dialect = PostgreSqlDialect.Instance;
        var model = new SpoModelBuilder().AddModule<LmModule>()
            .Build(new Frelis.SPO.Provider.PostgreSQL.PostgreSqlProvider(Npgsql.NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Timeout=1")));
        var created = new HashSet<string>(dialect.NameComparer);
        var deferred = new List<string>();
        var statements = new List<string>();
        foreach (var table in model.Schema.Tables)
        {
            statements.Add(dialect.RenderCreateTable(table, created, deferred));
            created.Add(table.Name);
        }
        GoldenSql.VerifyText("legacy-marker-schema", string.Join(";\n", statements.Concat(deferred)));
    }
}
