using System.Text.Json;
using System.Xml.Linq;
using Microsoft.Data.SqlClient;
using Frelis.SPO.Provider.SqlServer.Schema;
using Frelis.SPO.Provider.SqlServer.Sql;
using Frelis.SPO.Tests.Conformance;
using Xunit;
using Xunit.Abstractions;

namespace Frelis.SPO.Tests.SqlServer;

public sealed class SqlServerCatalogMemoryGrantTests(SqlServerFixture fixture, ITestOutputHelper output) : IClassFixture<SqlServerFixture>
{
    private static readonly XNamespace ShowPlan = "http://schemas.microsoft.com/sqlserver/2004/07/showplan";

    [ConformanceFact]
    public async Task TheActivationCatalogStatementsRequestSmallMemoryGrants()
    {
        using var database = fixture.CreateDatabase();
        await using var connection = new SqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        var parent = $"[{database.Schema}].[GrantParent]";
        var child = $"[{database.Schema}].[GrantChild]";
        await Execute(connection, $"""
            CREATE TABLE {parent} (Id int NOT NULL PRIMARY KEY, Label nvarchar(128) NOT NULL);
            CREATE TABLE {child} (Id int NOT NULL PRIMARY KEY, ParentId int NOT NULL REFERENCES {parent}(Id));
            CREATE INDEX IX_GrantChild_Parent ON {child}(ParentId);
            """);
        await Execute(connection, $"CREATE VIEW [{database.Schema}].[GrantView] AS SELECT Id, ParentId FROM {child}");

        var dialect = new SqlServerDialect(database.Schema);
        var names = JsonSerializer.Serialize(new[] { "GrantParent", "GrantChild" });
        var view = JsonSerializer.Serialize(new[] { "GrantView" });
        var objects = JsonSerializer.Serialize(new[] { "GrantParent", "GrantChild", "GrantView" });
        // Catalog estimates and minimum workspace sizes vary with SQL Server and the rest of the database.
        // The column query used to request 137,488 KiB. These limits leave room for ordinary plan variations.
        (string Name, string Sql, string Marker, string Names, int LimitKiB)[] queries =
        [
            ("columns", dialect.DescribeTables("@tables"), "@tables", names, 16_384),
            ("indexes", dialect.DescribeIndexes("@tables"), "@tables", names, 16_384),
            ("foreign keys", dialect.DescribeForeignKeys("@tables"), "@tables", names, 16_384),
            ("views", dialect.DescribeViews("@views"), "@views", view, 16_384),
            ("fingerprint", SqlServerSchemaFingerprint.Sql(dialect), "@tables", objects, 16_384),
        ];
        await Execute(connection, "SET STATISTICS XML ON");
        try
        {
            foreach (var query in queries)
            {
                await using var command = new SqlCommand(query.Sql, connection) { CommandTimeout = 20 };
                command.Parameters.Add(SqlServerCatalogNames.Bind(query.Marker, query.Names));
                await using var rows = await command.ExecuteReaderAsync();
                Assert.True(await rows.NextResultAsync() && await rows.ReadAsync(), $"No actual execution plan returned for {query.Name}.");
                var plan = XDocument.Parse(rows.GetString(0));
                Assert.NotEmpty(plan.Descendants(ShowPlan + "QueryPlan"));
                var grant = plan.Descendants(ShowPlan + "MemoryGrantInfo")
                    .Select(element => (long?)element.Attribute("RequestedMemory") ?? 0).DefaultIfEmpty(0).Max();
                output.WriteLine("{0} catalog plan requested {1} KiB of workspace memory.", query.Name, grant);
                Assert.True(grant <= query.LimitKiB, $"{query.Name} requested {grant} KiB, above {query.LimitKiB} KiB.");
            }
        }
        finally
        {
            await Execute(connection, "SET STATISTICS XML OFF");
        }
    }

    [ConformanceFact]
    public async Task CatalogReadsKeepNamesBeyondTheBoundedParameterLength()
    {
        using var database = fixture.CreateDatabase();
        await using var connection = new SqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await Execute(connection, $"CREATE TABLE [{database.Schema}].[GrantLast] (Id int NOT NULL PRIMARY KEY)");
        var names = Enumerable.Range(0, 40).Select(index => $"Missing{index:D3}" + new string('x', 118)).Append("GrantLast").ToArray();
        var json = JsonSerializer.Serialize(names);
        Assert.True(json.Length > 4_000);

        var dialect = new SqlServerDialect(database.Schema);
        await using var command = new SqlCommand(dialect.DescribeTables("@tables"), connection) { CommandTimeout = 20 };
        command.Parameters.Add(SqlServerCatalogNames.Bind("@tables", json));
        await using var rows = await command.ExecuteReaderAsync();
        Assert.True(await rows.ReadAsync());
        Assert.Equal("GrantLast", rows.GetString(0));
        Assert.Equal("Id", rows.GetString(1));
        Assert.False(await rows.ReadAsync());
    }

    private static async Task Execute(SqlConnection connection, string sql)
    {
        await using var command = new SqlCommand(sql, connection) { CommandTimeout = 20 };
        await command.ExecuteNonQueryAsync();
    }
}
