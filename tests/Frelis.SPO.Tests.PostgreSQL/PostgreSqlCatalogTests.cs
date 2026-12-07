using System.Diagnostics;
using Npgsql;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Provider.PostgreSQL.Schema;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// The schema check reads the catalog once for all tables (PERF-02). Npgsql reports each statement as an activity.
public sealed class PostgreSqlCatalogTests(PostgreSqlFixture fixture) : ConformanceTests(fixture), IClassFixture<PostgreSqlFixture>
{
    private NpgsqlDataSource DataSource => ((PostgreSqlDatabase)Db).DataSource;

    private static SchemaModel Model(int tables) => new(Enumerable.Range(0, tables).Select(i => new SchemaTable(
        $"Catalog{i:D2}",
        [new("Id", SpoStorageType.Guid, false), new("Name", SpoStorageType.String, true), new("Amount", SpoStorageType.Decimal, false)],
        ["Id"])));

    // The statements that ran on this test's schema while the action ran; other test classes run in parallel on their own schemas.
    private static List<string> Statements(string schema, Action action)
    {
        var statements = new List<string>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "Npgsql",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            SampleUsingParentId = (ref ActivityCreationOptions<string> _) => ActivitySamplingResult.AllData,
            ActivityStopped = activity =>
            {
                if (activity.GetTagItem("db.query.text") is string text
                    && activity.GetTagItem("db.npgsql.data_source") is string source && source.Contains($"Search Path={schema}", StringComparison.Ordinal))
                    statements.Add(text);
            },
        };
        ActivitySource.AddActivityListener(listener);
        action();
        return statements;
    }

    [ConformanceFact]
    public void CheckOnlyOfManyTablesReadsTheCatalogInAConstantNumberOfStatements()
    {
        var schema = new NpgsqlConnectionStringBuilder(DataSource.ConnectionString).SearchPath!;
        using var connection = DataSource.OpenConnection();
        PostgreSqlSchemaInitializer.EnsureSchema(connection, Model(30), SpoSchemaMode.CreateOrCheck);

        var few = Statements(schema, () => PostgreSqlSchemaInitializer.EnsureSchema(connection, Model(3), SpoSchemaMode.CheckOnly));
        var many = Statements(schema, () => PostgreSqlSchemaInitializer.EnsureSchema(connection, Model(30), SpoSchemaMode.CheckOnly));

        Assert.Equal(few.Count, many.Count);
        Assert.Single(many, text => text.Contains("pg_attribute", StringComparison.Ordinal));
        Assert.True(many.Count <= 3, $"{many.Count} statements for 30 tables");
    }

    [ConformanceFact]
    public void TableNamesReachTheCatalogOnlyAsParameters()
    {
        // A table whose name is SQL text, created with quoted DDL; the name must be read as data, never run.
        const string hostile = "Catalog00'); DROP TABLE Catalog01; --";
        using var connection = DataSource.OpenConnection();
        PostgreSqlSchemaInitializer.EnsureSchema(connection, Model(2), SpoSchemaMode.CreateOrCheck);
        Db.Execute($"CREATE TABLE \"{hostile}\" (\"Id\" uuid NOT NULL, PRIMARY KEY (\"Id\"))");

        var columns = PostgreSqlSchemaInitializer.CatalogColumnNamesForTests(connection, [hostile, "Catalog01", "Missing'; --"]);

        Assert.Equal(["Id"], columns[hostile]);
        Assert.Equal(["Id", "Name", "Amount"], columns["Catalog01"]);
        Assert.Empty(columns["Missing'; --"]);
        Assert.Equal(1L, Convert.ToInt64(Db.Scalar("SELECT count(*) FROM information_schema.tables WHERE table_name = 'Catalog01'")));
    }
}
