using Microsoft.Data.Sqlite;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Provider.SQLite;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// D-122: a model checks a file database at its first open and then runs no schema statement on it; an in-memory database is checked at
// every open. With CheckSchemaOnEveryOpen (D-117) every open reads SQLite's schema_version, which any schema change raises, and a hash
// of the model tables' definitions.
public sealed class SchemaCheckOnceTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"spo-check-once-{Guid.NewGuid():N}.db");
    private string ConnectionString => $"Data Source={_path}";

    public void Dispose()
    {
        foreach (var file in new[] { _path, _path + "-wal", _path + "-shm" })
            File.Delete(file);
    }

    // The per-open check: the tests below it prove what the opt-in finds.
    private static SpoModel Model(SpoSchemaMode mode = SpoSchemaMode.CreateOrCheck) =>
        new SpoModelBuilder().AddModule<AccountModule>().UseSchemaMode(mode).CheckSchemaOnEveryOpen().Build(new SqliteProvider());

    // The default: checked at the first open only. Every statement of every connection the provider opens is recorded, in order.
    private static SpoModel DefaultModel(List<string>? statements = null, SpoSchemaMode mode = SpoSchemaMode.CreateOrCheck)
    {
        var provider = statements is null
            ? new SqliteProvider()
            : new SqliteProvider(options => options.OnConnectionOpened(connection =>
                SQLitePCL.raw.sqlite3_trace(connection.Handle, (_, sql) => statements.Add(sql.utf8_to_string()), null)));
        return new SpoModelBuilder().AddModule<AccountModule>().UseSchemaMode(mode).Build(provider);
    }

    private static bool ReadsTheSchema(string sql) =>
        sql.Contains("sqlite_schema", StringComparison.OrdinalIgnoreCase) || sql.Contains("sqlite_master", StringComparison.OrdinalIgnoreCase)
        || sql.Contains("schema_version", StringComparison.OrdinalIgnoreCase) || sql.Contains("table_info", StringComparison.OrdinalIgnoreCase)
        || sql.Contains("table_xinfo", StringComparison.OrdinalIgnoreCase) || sql.Contains("CREATE TABLE", StringComparison.OrdinalIgnoreCase);

    [Fact]
    public void TheSecondOpenOfAFileDatabaseRunsNoSchemaStatement()
    {
        var statements = new List<string>();
        using var model = DefaultModel(statements);
        using (model.OpenObjectSpace(ConnectionString)) { }
        Assert.Contains(statements, ReadsTheSchema);

        statements.Clear();
        using (model.OpenObjectSpace(ConnectionString)) { }

        // The connection settings go through the driver handle and WAL was set at the first open: no statement runs at all.
        Assert.Empty(statements);
        Assert.Equal(1, model.CheckedSchemaCount);
    }

    [Fact]
    public void WithTheOptInEveryOpenReadsTheSchemaToken()
    {
        var statements = new List<string>();
        var provider = new SqliteProvider(options => options.OnConnectionOpened(connection =>
            SQLitePCL.raw.sqlite3_trace(connection.Handle, (_, sql) => statements.Add(sql.utf8_to_string()), null)));
        using var model = new SpoModelBuilder().AddModule<AccountModule>().CheckSchemaOnEveryOpen().Build(provider);
        for (var i = 0; i < 3; i++)
            using (model.OpenObjectSpace(ConnectionString)) { }

        statements.Clear();
        using (model.OpenObjectSpace(ConnectionString)) { }

        // The token statement, and not the full check, which lists the tables and describes each one.
        Assert.Contains(statements, s => s.Contains("pragma_schema_version", StringComparison.Ordinal));
        Assert.DoesNotContain(statements, s => s.Contains("table_info", StringComparison.Ordinal) || s.Contains("table_xinfo", StringComparison.Ordinal));
    }

    [Fact]
    public void AChangeOutsideIsNotLookedForAfterTheFirstOpenByDefault()
    {
        using var model = DefaultModel();
        using (model.OpenObjectSpace(ConnectionString)) { }

        Run("ALTER TABLE \"Account\" ADD COLUMN \"Extra\" INTEGER");

        using (var space = model.OpenObjectSpace(ConnectionString))
        {
            space.CreateObject<Account>(Guid.CreateVersion7()).Name = "a";
            space.CommitChanges();
        }

        // A new model, as after a restart, checks again and refuses the column.
        using var restarted = DefaultModel();
        Assert.Throws<SpoSchemaMismatchException>(() => restarted.OpenObjectSpace(ConnectionString));
    }

    [Fact]
    public void TwoFileDatabasesAreEachCheckedOnce()
    {
        var other = Path.Combine(Path.GetTempPath(), $"spo-check-once-{Guid.NewGuid():N}.db");
        try
        {
            var statements = new List<string>();
            using var model = DefaultModel(statements);
            using (model.OpenObjectSpace(ConnectionString)) { }
            statements.Clear();

            using (var space = model.OpenObjectSpace($"Data Source={other}"))
            {
                // The second file is new to the model: the open created its table.
                space.CreateObject<Account>(Guid.CreateVersion7()).Name = "b";
                space.CommitChanges();
            }

            Assert.Contains(statements, ReadsTheSchema);
            Assert.Equal(2, model.CheckedSchemaCount);
        }
        finally
        {
            foreach (var file in new[] { other, other + "-wal", other + "-shm" })
                File.Delete(file);
        }
    }

    [Fact]
    public void TheSameFileThroughAnotherConnectionStringIsOneDatabase()
    {
        using var model = DefaultModel();
        using (model.OpenObjectSpace(ConnectionString)) { }
        using (model.OpenObjectSpace($"Data Source={_path};Mode=ReadWrite")) { }
        using (model.OpenObjectSpace($"DataSource={_path};Cache=Private")) { }

        Assert.Equal(1, model.CheckedSchemaCount);
    }

    [Fact]
    public void AnInMemoryDatabaseIsCreatedAtEveryOpenByDefault()
    {
        using var model = DefaultModel();
        for (var i = 0; i < 3; i++)
        {
            // Each connection has its own empty database: without the check at this open the table would not exist.
            using var space = model.OpenObjectSpace("Data Source=:memory:");
            space.CreateObject<Account>(Guid.CreateVersion7()).Name = $"m{i}";
            space.CommitChanges();
            Assert.Equal(1, space.Query<Account>().Count());
        }

        Assert.Equal(0, model.CheckedSchemaCount);
    }

    [Theory]
    [InlineData("Data Source=spo-shared-{0};Mode=Memory;Cache=Shared")]
    [InlineData("Data Source=file:spo-shared-{0}?mode=memory&cache=shared")]
    public void ASharedInMemoryDatabaseIsCheckedAtEveryOpenByDefault(string format)
    {
        var connectionString = string.Format(System.Globalization.CultureInfo.InvariantCulture, format, Guid.NewGuid().ToString("N"));
        using var model = DefaultModel();
        // The named in-memory database lives while one connection to it is open.
        using var keepAlive = new SqliteConnection(connectionString + ";Pooling=False");
        keepAlive.Open();
        using (model.OpenObjectSpace(connectionString)) { }
        using (model.OpenObjectSpace(connectionString)) { }
        Assert.Equal(0, model.CheckedSchemaCount);

        using (var command = keepAlive.CreateCommand())
        {
            command.CommandText = "ALTER TABLE \"Account\" ADD COLUMN \"Extra\" INTEGER";
            command.ExecuteNonQuery();
        }

        Assert.Throws<SpoSchemaMismatchException>(() => model.OpenObjectSpace(connectionString));
    }

    [Fact]
    public void AnApplicationsInMemoryConnectionIsCheckedAtEveryOpenByDefault()
    {
        using var model = DefaultModel();
        using var connection = new SqliteConnection("Data Source=:memory:;Pooling=False");
        connection.Open();
        using (model.OpenObjectSpace(connection, schemaMode: SpoSchemaMode.CreateOrCheck)) { }
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "ALTER TABLE \"Account\" DROP COLUMN \"Name\"";
            command.ExecuteNonQuery();
        }

        Assert.Throws<SpoSchemaMismatchException>(() => model.OpenObjectSpace(connection, schemaMode: SpoSchemaMode.CreateOrCheck));
        Assert.Equal(0, model.CheckedSchemaCount);
    }

    [Fact]
    public void AnApplicationsFileConnectionIsCheckedOnceByDefault()
    {
        using var model = DefaultModel();
        using (model.OpenObjectSpace(ConnectionString)) { }
        using var connection = new SqliteConnection(ConnectionString + ";Pooling=False");
        connection.Open();
        var statements = new List<string>();
        SQLitePCL.raw.sqlite3_trace(connection.Handle, (_, sql) => statements.Add(sql.utf8_to_string()), null);

        // CheckOnly on the application's connection is another mode than the model's, so this open is its first check.
        using (model.OpenObjectSpace(connection)) { }
        Assert.Contains(statements, ReadsTheSchema);
        Assert.Equal(2, model.CheckedSchemaCount);

        statements.Clear();
        using (model.OpenObjectSpace(connection)) { }

        // Only the foreign-key test the provider runs on every connection of the application.
        Assert.Equal(["PRAGMA foreign_keys"], statements);
        Assert.Equal(2, model.CheckedSchemaCount);
    }

    private void Run(string sql)
    {
        using var raw = new SqliteConnection(ConnectionString + ";Pooling=False");
        raw.Open();
        using var command = raw.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    [Fact]
    public void WithTheOptInAFileDatabaseIsCheckedOnceAcrossOpens()
    {
        using var model = Model();
        for (var i = 0; i < 3; i++)
        {
            using var space = model.OpenObjectSpace(ConnectionString);
            space.CreateObject<Account>(Guid.CreateVersion7()).Name = $"a{i}";
            space.CommitChanges();
        }

        Assert.Equal(1, model.CheckedSchemaCount);
    }

    [Fact]
    public void AReplacedFileWithTheSameSchemaVersionIsCheckedAgain()
    {
        using var model = Model(SpoSchemaMode.CheckOnly);
        Run("CREATE TABLE \"Account\" (\"Id\" BLOB NOT NULL PRIMARY KEY, \"Name\" TEXT NOT NULL)");
        using (model.OpenObjectSpace(ConnectionString)) { }
        using (model.OpenObjectSpace(ConnectionString)) { }
        Assert.Equal(1, model.CheckedSchemaCount);

        // The file is replaced (a restore, a redeploy) by a database that also took one schema statement, so it has the same
        // schema_version, but its table lacks a model column.
        model.ClearConnectionPools();
        File.Delete(_path);
        Run("CREATE TABLE \"Account\" (\"Id\" BLOB NOT NULL PRIMARY KEY)");

        Assert.Throws<SpoSchemaMismatchException>(() => model.OpenObjectSpace(ConnectionString).Dispose());
    }

    [Fact]
    public void AReplacedFileWithTheSameTablesIsNotCheckedAgain()
    {
        using var model = Model(SpoSchemaMode.CheckOnly);
        const string ddl = "CREATE TABLE \"Account\" (\"Id\" BLOB NOT NULL PRIMARY KEY, \"Name\" TEXT NOT NULL)";
        Run(ddl);
        using (model.OpenObjectSpace(ConnectionString)) { }
        model.ClearConnectionPools();
        File.Delete(_path);
        Run(ddl);

        using (model.OpenObjectSpace(ConnectionString)) { }

        // The same path, schema version and table definitions: the same schema, so the one record still stands.
        Assert.Equal(1, model.CheckedSchemaCount);
    }

    [Fact]
    public void AReplacedFileWithTheSameTablesButAnotherViewIsCheckedAgain()
    {
        // Card P1.F19.5b: the token hashes the model's views too, so a file with the same path, schema version and tables but another
        // view is checked again and the view's difference is found.
        using var model = new SpoModelBuilder().AddModule<Conformance.VcoTotalsModule>().UseSchemaMode(SpoSchemaMode.CheckOnly).CheckSchemaOnEveryOpen()
            .Build(new SqliteProvider());
        var dialect = Frelis.SPO.Provider.SQLite.Sql.SqliteDialect.Instance;
        var view = model.Schema.Views.Single();
        void Create(string select)
        {
            foreach (var table in model.Schema.Tables)
            {
                Run(dialect.RenderCreateTable(table));
                foreach (var index in dialect.RenderCreateIndexes(table))
                    Run(index);
            }
            Run(dialect.CreateView(view.Name, select));
        }

        Create(view.Select);
        using (model.OpenObjectSpace(ConnectionString)) { }
        using (model.OpenObjectSpace(ConnectionString)) { }
        Assert.Equal(1, model.CheckedSchemaCount);

        model.ClearConnectionPools();
        File.Delete(_path);
        Create(view.Select.Replace("AS \"Total\"", "AS \"Other\"", StringComparison.Ordinal));

        var error = Assert.Throws<SpoSchemaMismatchException>(() => model.OpenObjectSpace(ConnectionString).Dispose());
        Assert.Contains(error.Differences, d => d.Kind == SpoSchemaMismatchKind.ViewDiffers && d.Table == view.Name);
    }

    [Fact]
    public void SchemaChangedOutsideIsFoundAtTheNextOpen()
    {
        using var model = Model();
        using (model.OpenObjectSpace(ConnectionString)) { }

        Run("ALTER TABLE \"Account\" ADD COLUMN \"Extra\" INTEGER NOT NULL DEFAULT 0");

        var error = Assert.Throws<SpoSchemaMismatchException>(() => model.OpenObjectSpace(ConnectionString));
        Assert.Contains(error.Differences, d => d.Kind == SpoSchemaMismatchKind.ExtraColumn);
    }

    [Fact]
    public void UnrelatedSchemaChangeIsCheckedAgainAndAccepted()
    {
        using var model = Model(SpoSchemaMode.CheckOnly);
        Run("CREATE TABLE \"Account\" (\"Id\" BLOB NOT NULL, \"Name\" TEXT NOT NULL, PRIMARY KEY (\"Id\"))");
        using (model.OpenObjectSpace(ConnectionString)) { }

        Run("CREATE TABLE \"Other\" (\"X\" INTEGER)");

        using (model.OpenObjectSpace(ConnectionString)) { }
        Assert.Equal(2, model.CheckedSchemaCount);
    }

    [Fact]
    public void CheckedTokenOfOneModeDoesNotSkipAnotherMode()
    {
        Run("CREATE TABLE \"Account\" (\"Id\" BLOB NOT NULL, \"Name\" TEXT NOT NULL, \"Extra\" INTEGER, PRIMARY KEY (\"Id\"))");

        // CheckOnly allows a nullable extra column; CreateOrCheck needs an exact match. Each model keeps its own record.
        using var checkOnly = Model(SpoSchemaMode.CheckOnly);
        using var createOrCheck = Model();
        using (checkOnly.OpenObjectSpace(ConnectionString)) { }
        Assert.Throws<SpoSchemaMismatchException>(() => createOrCheck.OpenObjectSpace(ConnectionString));
    }

    [Fact]
    public void InMemoryDatabaseIsCheckedAtEveryOpenWithTheOptIn()
    {
        using var model = Model();
        using (model.OpenObjectSpace("Data Source=:memory:")) { }
        using (model.OpenObjectSpace("Data Source=:memory:")) { }

        Assert.Equal(0, model.CheckedSchemaCount);
    }
}
