using System.Data;
using System.Data.Common;
using System.Runtime.CompilerServices;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Tests.PostgreSQL;
using Frelis.SPO.Tooling;
using Microsoft.Data.Sqlite;
using Npgsql;
using SQLitePCL;
using Xunit;

namespace Frelis.SPO.Tests.Tooling;

public sealed class CatalogReaderTests
{
    private const string Hostile = "sc_parent'); DROP TABLE sc_parent; --";
    private static readonly string[] SelectedTables = ["sc_parent", "sc_members", "sc_child", "sc_descending", "sc_unlisted", Hostile];

    [Fact]
    public async Task SQLiteReadsTheFixtureThroughAQueryOnlyConnection()
    {
        await using var database = new SqliteConnection("Data Source=:memory:");
        await database.OpenAsync();
        await ExecuteAsync(database, Fixture("catalog.sqlite.sql"));
        await ExecuteAsync(database, "PRAGMA query_only = ON");
        var reader = new SpoSqliteCatalogReader();
        var commands = new List<string>();
        var handle = database.Handle ?? throw new InvalidOperationException("The SQLite connection has no handle.");
        raw.sqlite3_trace(handle, (strdelegate_trace)((state, command) =>
        {
            if (state is List<string> entries)
                entries.Add(command);
        }), commands);

        var model = await reader.ReadAsync(database, new SpoCatalogReadOptions
        {
            IncludeTables = SelectedTables, ExcludeTables = ["sc_unlisted"], TablePrefix = "sc_",
        });

        Verify("catalog.sqlite.json", model.ToJson());
        Assert.Contains(commands, command => command.Contains("main.sqlite_schema", StringComparison.Ordinal));
        Assert.All(commands, command => Assert.True(IsCatalogCommand(command) || IsSqliteCatalogPragma(command), command));
        Assert.Equal(ConnectionState.Open, database.State);
        var parent = model.Tables.Single(table => table.Name == "sc_parent");
        var mystery = Assert.Single(parent.Columns, column => column.Name == "mystery");
        Assert.Equal("GEOGRAPHY", mystery.NativeType);
        Assert.Null(mystery.StorageType);
        Assert.Equal(SpoStorageType.Decimal, parent.Columns.Single(column => column.Name == "score").StorageType);
        Assert.Equal(SpoCatalogKeyGeneration.None, model.Tables.Single(table => table.Name == "sc_descending").Columns.Single().KeyGeneration);

        var filtered = await reader.ReadAsync(database, new SpoCatalogReadOptions { Schema = "main", IncludeTables = [Hostile] });
        Assert.Empty(filtered.Tables);
        Assert.Single(filtered.Views);
        var unknown = await reader.ReadAsync(database, new SpoCatalogReadOptions { Schema = Hostile });
        Assert.Empty(unknown.Tables);
        Assert.Empty(unknown.Views);
        Assert.Contains((await reader.ReadAsync(database)).Tables, table => table.Name == "sc_parent");
    }

    [Fact]
    public async Task SQLiteForeignKeyTargetsUseTheSpellingOfTheCatalog()
    {
        await using var database = new SqliteConnection("Data Source=:memory:");
        await database.OpenAsync();
        await ExecuteAsync(database, """
            CREATE TABLE Parent (Id INTEGER PRIMARY KEY, Code TEXT NOT NULL UNIQUE);
            CREATE TABLE Child (Id INTEGER PRIMARY KEY, ParentId INTEGER REFERENCES PARENT(ID), ByCode TEXT REFERENCES parent(code), Implicit INTEGER REFERENCES parent);
            """);

        var model = await new SpoSqliteCatalogReader().ReadAsync(database);

        var keys = model.Tables.Single(table => table.Name == "Child").ForeignKeys;
        Assert.All(keys, key => Assert.Equal("Parent", key.ReferencedTable));
        Assert.Contains(keys, key => key.Columns.SequenceEqual(["ParentId"]) && key.ReferencedColumns.SequenceEqual(["Id"]));
        Assert.Contains(keys, key => key.Columns.SequenceEqual(["ByCode"]) && key.ReferencedColumns.SequenceEqual(["Code"]));
        Assert.Contains(keys, key => key.Columns.SequenceEqual(["Implicit"]) && key.ReferencedColumns.SequenceEqual(["Id"]));
    }

    [Fact]
    public async Task SQLiteIdentifiersWithNonAsciiCharactersAreNotTakenForKeywords()
    {
        await using var database = new SqliteConnection("Data Source=:memory:");
        await database.OpenAsync();
        await ExecuteAsync(database, """
            CREATE TABLE t😀AUTOINCREMENT(id INTEGER PRIMARY KEY);
            CREATE TABLE u(x INTEGER);
            CREATE INDEX i😀WHERE ON u(x) WHERE x > 0;
            """);

        var model = await new SpoSqliteCatalogReader().ReadAsync(database);

        Assert.Equal(SpoCatalogKeyGeneration.RowId, model.Tables.Single(table => table.Name == "t😀AUTOINCREMENT").Columns.Single().KeyGeneration);
        Assert.Equal("x > 0", model.Tables.Single(table => table.Name == "u").Indexes.Single().PredicateSql);
    }

    [Fact]
    public async Task SQLiteKeepsDistinctNonAsciiForeignKeyTargetNames()
    {
        await using var database = new SqliteConnection("Data Source=:memory:");
        await database.OpenAsync();
        await ExecuteAsync(database, """
            CREATE TABLE Parent (Id INTEGER PRIMARY KEY, "Ä" TEXT UNIQUE, "ä" TEXT UNIQUE, Code TEXT UNIQUE);
            CREATE TABLE Child (Id INTEGER PRIMARY KEY, Upper TEXT REFERENCES Parent("Ä"),
                Lower TEXT REFERENCES Parent("ä"), Ascii TEXT REFERENCES PARENT(CODE));
            """);
        var model = await new SpoSqliteCatalogReader().ReadAsync(database);
        var child = model.Tables.Single(table => table.Name == "Child");
        var references = child.ForeignKeys.ToDictionary(key => Assert.Single(key.Columns), key => Assert.Single(key.ReferencedColumns));
        Assert.Equal("Ä", references["Upper"]);
        Assert.Equal("ä", references["Lower"]);
        Assert.Equal("Code", references["Ascii"]);
    }

    [PostgreSqlCatalogFact]
    public async Task PostgreSqlIncludedIndexColumnsAreNotPrimaryKeyPositions()
    {
        var configured = Environment.GetEnvironmentVariable("FRANKENSPO_PG")
            ?? throw new InvalidOperationException("Set FRANKENSPO_PG for the required catalog gate.");
        var schema = "spo_include_" + Guid.NewGuid().ToString("N")[..16];
        await using var admin = new NpgsqlConnection(configured);
        await admin.OpenAsync();
        try
        {
            await ExecuteAsync(admin, $"CREATE SCHEMA \"{schema}\"; CREATE TABLE \"{schema}\".item (id bigint, payload text, PRIMARY KEY (id) INCLUDE (payload));");
            var model = await new SpoPostgreSqlCatalogReader().ReadAsync(admin, new SpoCatalogReadOptions { Schema = schema });
            Assert.Equal(["id"], model.Tables.Single().PrimaryKey);
        }
        finally
        {
            await ExecuteAsync(admin, $"DROP SCHEMA IF EXISTS \"{schema}\" CASCADE;");
        }
    }

    [Fact]
    public async Task SQLiteReadOnlyPhysicalConnectionDoesNotChangeTheFile()
    {
        var path = Path.Combine(Path.GetTempPath(), $"spo-catalog-{Guid.NewGuid():N}.sqlite");
        try
        {
            await using (var setup = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString()))
            {
                await setup.OpenAsync();
                await ExecuteAsync(setup, Fixture("catalog.sqlite.sql"));
            }

            var before = await File.ReadAllBytesAsync(path);
            await using (var readOnly = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false,
            }.ToString()))
            {
                await readOnly.OpenAsync();
                var catalog = await new SpoSqliteCatalogReader().ReadAsync(readOnly);
                Assert.Contains(catalog.Tables, table => table.Name == "sc_parent");
            }
            Assert.Equal(before, await File.ReadAllBytesAsync(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [PostgreSqlCatalogFact]
    public async Task PostgreSqlReadsNamedSchemasAndCrossSchemaKeysUsingAReadOnlyLogin()
    {
        var configured = Environment.GetEnvironmentVariable("FRANKENSPO_PG")
            ?? throw new InvalidOperationException("Set FRANKENSPO_PG for the required catalog gate.");
        var main = "spo_catalog_" + Guid.NewGuid().ToString("N")[..16];
        var aux = main + "_aux";
        var login = main + "_reader";
        var password = Guid.NewGuid().ToString("N");
        await using var admin = new NpgsqlConnection(configured);
        await admin.OpenAsync();
        try
        {
            await ExecuteAsync(admin, Fixture("catalog.postgresql.sql")
                .Replace("{{main}}", main, StringComparison.Ordinal).Replace("{{aux}}", aux, StringComparison.Ordinal));
            await ExecuteAsync(admin, $"""
                CREATE ROLE "{login}" LOGIN PASSWORD '{password}';
                GRANT USAGE ON SCHEMA "{main}", "{aux}" TO "{login}";
                GRANT SELECT ON ALL TABLES IN SCHEMA "{main}", "{aux}" TO "{login}";
                """);
            var loginConnection = new NpgsqlConnectionStringBuilder(configured)
            {
                Username = login, Password = password,
                SearchPath = $"{main},{aux}", Pooling = false,
            };
            using var log = new CommandLog();
            await using var source = new NpgsqlDataSourceBuilder(loginConnection.ConnectionString).UseLoggerFactory(log).Build();
            await using var database = await source.OpenConnectionAsync();
            await using (var rights = database.CreateCommand())
            {
                rights.CommandText = "SELECT has_schema_privilege(current_user, @schema, 'CREATE') "
                    + "OR has_table_privilege(current_user, @table, 'INSERT, UPDATE, DELETE, TRUNCATE')";
                rights.Parameters.AddWithValue("schema", main);
                rights.Parameters.AddWithValue("table", main + ".sc_parent");
                Assert.False(Assert.IsType<bool>(await rights.ExecuteScalarAsync()));
            }
            log.Clear();

            var reader = new SpoPostgreSqlCatalogReader();
            var mainCatalog = await reader.ReadAsync(database, new SpoCatalogReadOptions
            {
                Schema = main, IncludeTables = SelectedTables, ExcludeTables = ["sc_unlisted"], TablePrefix = "sc_",
            });
            var auxCatalog = await reader.ReadAsync(database, new SpoCatalogReadOptions { Schema = aux, TablePrefix = "sc_" });
            var commands = log.Commands;
            Assert.Contains(commands, command => command.Contains("pg_catalog.pg_class", StringComparison.Ordinal));
            Assert.All(commands, command => Assert.True(IsCatalogCommand(command), command));
            Assert.DoesNotContain(commands, command => command.Contains(Hostile, StringComparison.Ordinal));
            Assert.DoesNotContain(commands, command => command.Contains(main, StringComparison.Ordinal));

            var model = new SpoCatalogModel(mainCatalog.Tables.Concat(auxCatalog.Tables).ToArray(), mainCatalog.Views);
            var normalized = model.ToJson().Replace(aux, "catalog_aux", StringComparison.Ordinal).Replace(main, "catalog_main", StringComparison.Ordinal);
            Verify("catalog.postgresql.json", normalized);
            var mystery = model.Tables.Single(table => table.Name == "sc_parent").Columns.Single(column => column.Name == "mystery");
            Assert.Equal("point", mystery.NativeType);
            Assert.Null(mystery.StorageType);
            Assert.Empty((await reader.ReadAsync(database, new SpoCatalogReadOptions { Schema = Hostile })).Tables);
        }
        finally
        {
            await ExecuteAsync(admin, $"""
                DROP SCHEMA IF EXISTS "{aux}" CASCADE;
                DROP SCHEMA IF EXISTS "{main}" CASCADE;
                DROP ROLE IF EXISTS "{login}";
                """);
        }
    }

    private static bool IsSqliteCatalogPragma(string command) =>
        command.StartsWith("-- PRAGMA 'main'.table_xinfo=", StringComparison.Ordinal)
        || command.StartsWith("-- PRAGMA 'main'.index_list=", StringComparison.Ordinal)
        || command.StartsWith("-- PRAGMA 'main'.index_xinfo=", StringComparison.Ordinal)
        || command.StartsWith("-- PRAGMA 'main'.foreign_key_list=", StringComparison.Ordinal);

    private static bool IsCatalogCommand(string command)
    {
        if (command.StartsWith("Command execution", StringComparison.Ordinal))
        {
            var separator = command.IndexOf(": ", StringComparison.Ordinal);
            if (separator >= 0)
                command = command[(separator + 2)..];
        }
        var sql = command.TrimStart();
        return sql.StartsWith("SELECT", StringComparison.OrdinalIgnoreCase) || sql.StartsWith("SET TRANSACTION", StringComparison.OrdinalIgnoreCase)
            || sql.StartsWith("BEGIN", StringComparison.OrdinalIgnoreCase) || sql.StartsWith("COMMIT", StringComparison.OrdinalIgnoreCase);
    }

    private static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    private static void Verify(string name, string actual, [CallerFilePath] string source = "")
    {
        if (Environment.GetEnvironmentVariable("SPO_UPDATE_GOLDEN") == "1")
        {
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(source)!, "Fixtures", name), actual + "\n");
            return;
        }

        Assert.Equal(Fixture(name).Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd(), actual);
    }

    private static async Task ExecuteAsync(DbConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private sealed class PostgreSqlCatalogFactAttribute : FactAttribute
    {
        public PostgreSqlCatalogFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("FRANKENSPO_PG"))
                && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("FRANKENSPO_PG_REQUIRED")))
                Skip = "PostgreSQL catalog execution runs on the provider gate.";
        }
    }
}
