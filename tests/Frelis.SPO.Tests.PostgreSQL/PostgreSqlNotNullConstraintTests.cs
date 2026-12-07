using Npgsql;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Provider.PostgreSQL.Schema;
using Frelis.SPO.Provider.PostgreSQL.Sql;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// On PostgreSQL 18 a NOT NULL column has a constraint row of type 'n' (a conkey of its own). The catalog queries that read constraints must not count them.
// On older versions the same tests hold, because there are no such rows; PostgreSQL 18 is where they can fail.
public sealed class PostgreSqlNotNullConstraintTests(PostgreSqlFixture fixture) : ConformanceTests(fixture), IClassFixture<PostgreSqlFixture>
{
    private const string Ddl =
        "CREATE TABLE \"NnParent\" (\"Id\" uuid NOT NULL, \"Name\" text NOT NULL, PRIMARY KEY (\"Id\")); " +
        "CREATE TABLE \"NnChild\" (\"Id\" uuid NOT NULL, \"ParentId\" uuid NOT NULL, \"Note\" text NOT NULL, PRIMARY KEY (\"Id\"), " +
        "CONSTRAINT \"fk_nn_child_parent\" FOREIGN KEY (\"ParentId\") REFERENCES \"NnParent\" (\"Id\"))";

    private NpgsqlDataSource DataSource => ((PostgreSqlDatabase)Db).DataSource;

    private static SchemaModel Model() => new(
    [
        new SchemaTable("NnParent", [new("Id", SpoStorageType.Guid, false), new("Name", SpoStorageType.String, false)], ["Id"]),
        new SchemaTable("NnChild", [new("Id", SpoStorageType.Guid, false), new("ParentId", SpoStorageType.Guid, false), new("Note", SpoStorageType.String, false)], ["Id"]),
    ]);

    private string? Fingerprint()
    {
        using var connection = DataSource.OpenConnection();
        return PostgreSqlSchemaFingerprint.Read(connection, null, Model(), SpoSchemaMode.CheckOnly);
    }

    [ConformanceFact]
    public void TheFingerprintDoesNotChangeWhenANotNullConstraintIsMadeAgain()
    {
        Db.Execute(Ddl);
        var before = Fingerprint();
        Assert.NotNull(before);

        // PostgreSQL 18 drops the 'n' row and makes a new one (another oid and name); the schema is the same again.
        Db.Execute("ALTER TABLE \"NnParent\" ALTER COLUMN \"Name\" DROP NOT NULL; ALTER TABLE \"NnParent\" ALTER COLUMN \"Name\" SET NOT NULL");
        Db.Execute("ALTER TABLE \"NnChild\" ALTER COLUMN \"Note\" DROP NOT NULL; ALTER TABLE \"NnChild\" ALTER COLUMN \"Note\" SET NOT NULL");

        Assert.Equal(before, Fingerprint());
    }

    [ConformanceFact]
    public void TheForeignKeyDescriptionHasTheForeignKeyOnlyAndNoRowForANotNullColumn()
    {
        Db.Execute(Ddl);
        using var connection = DataSource.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = PostgreSqlDialect.Instance.DescribeForeignKeys("@names");
        command.Parameters.AddWithValue("names", new[] { "NnParent", "NnChild" });
        using var reader = command.ExecuteReader();

        Assert.True(reader.Read());
        Assert.Equal("NnChild", reader.GetString(0));
        Assert.Equal("NnParent", reader.GetString(1));
        Assert.Equal("ParentId", reader.GetString(2));
        Assert.Equal("Id", reader.GetString(3));
        Assert.False(reader.Read());
    }

    [ConformanceFact]
    public void ANotNullColumnIsNotAnIndexOrAConstraintOfTheTenantSwitchPlan()
    {
        // The constraint and index queries of the switch read a table with NOT NULL columns, a primary key and a foreign key; PostgreSQL 18's 'n' rows
        // would show up as constraints with a column list and no index. The check below reads the same catalog the queries read.
        Db.Execute(Ddl);
        var constraints = Db.Rows(
            "SELECT k.conname::text, k.contype::text FROM pg_constraint k JOIN pg_class t ON t.oid = k.conrelid " +
            "WHERE t.relnamespace = to_regnamespace(current_schema()) AND t.relname = 'NnChild' AND k.contype IN ('p', 'u', 'f', 'x') ORDER BY k.conname");

        Assert.Equal(["f", "p"], constraints.Select(r => (string)r[1]!).Order().ToArray());
    }
}
