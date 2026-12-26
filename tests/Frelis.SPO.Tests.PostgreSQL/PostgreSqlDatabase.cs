using Frelis.SPO.Abstractions.Schema;
using System.Globalization;
using System.Text.RegularExpressions;
using Npgsql;
using Frelis.SPO.Provider.PostgreSQL.Schema;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Provider.PostgreSQL;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

/// <summary>One schema for one test, reached through an application-style data source whose search path is that schema; the schema is dropped afterwards.</summary>
public sealed class PostgreSqlDatabase : ProviderDatabase
{
    private static readonly object CleanupLock = new();
    private static bool _leftoversCleaned;

    private readonly string _schema = "spo_" + Guid.NewGuid().ToString("N");
    private readonly NpgsqlDataSource _dataSource;
    private readonly string _connectionString;

    public PostgreSqlDatabase(string? sessionTimeZone = null)
    {
        var admin = PostgreSqlServer.ConnectionString ?? (PostgreSqlServer.Required
            ? throw new InvalidOperationException("FRANKENSPO_PG_REQUIRED is set but there is no server: " + PostgreSqlServer.Problem)
            : throw new InvalidOperationException(PostgreSqlServer.Problem));
        EnsureLeftoverDatabasesDropped(admin);
        var run = PostgreSqlServer.RunConnectionString!; // set whenever the admin string is
        using (var connection = new NpgsqlConnection(run))
        {
            connection.Open();
            using var create = connection.CreateCommand();
            create.CommandText = $"CREATE SCHEMA \"{_schema}\"";
            create.ExecuteNonQuery();
        }

        var schemaConnection = new NpgsqlConnectionStringBuilder(run) { SearchPath = _schema };
        if (sessionTimeZone is not null)
            schemaConnection.Timezone = sessionTimeZone;
        _connectionString = schemaConnection.ConnectionString;
        _dataSource = new NpgsqlDataSourceBuilder(_connectionString).Build();
    }

    /// <summary>A database name carrying a UTC timestamp so pg_database cleanup can tell its age.</summary>
    public static string NewDatabaseName(string kind) =>
        LeftoverDatabaseCleanup.NewTimestampedDatabaseName(kind, DateTimeOffset.UtcNow);

    internal static void EnsureLeftoverDatabasesDropped(string adminConnectionString)
    {
        lock (CleanupLock)
        {
            if (_leftoversCleaned)
                return;
            _leftoversCleaned = true;
            DropLeftoverDatabases(adminConnectionString);
        }
    }

    private static void DropLeftoverDatabases(string adminConnectionString)
    {
        var candidates = new List<string>();
        try
        {
            using var connection = new NpgsqlConnection(adminConnectionString);
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                "SELECT datname FROM pg_database " +
                "WHERE NOT datistemplate AND datallowconn AND datname <> current_database() " +
                "AND (datname LIKE 'spo\\_run\\_%' ESCAPE '\\' OR datname LIKE 'spo\\_scratch\\_%' ESCAPE '\\' OR datname LIKE 'spo\\_counter\\_%' ESCAPE '\\')";
            using var reader = command.ExecuteReader();
            while (reader.Read())
                candidates.Add(reader.GetString(0));
        }
        catch (Exception ex) when (ex is NpgsqlException or InvalidOperationException)
        {
            return;
        }

        foreach (var database in LeftoverDatabaseCleanup.SelectByEmbeddedUtcTimestamp(candidates, DateTimeOffset.UtcNow))
            DropDatabaseBestEffort(adminConnectionString, database);
    }

    private static void DropDatabaseBestEffort(string adminConnectionString, string database)
    {
        try
        {
            using var connection = new NpgsqlConnection(adminConnectionString);
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"DROP DATABASE IF EXISTS \"{database}\" WITH (FORCE)";
            command.ExecuteNonQuery();
        }
        catch (Exception ex) when (ex is NpgsqlException or InvalidOperationException)
        {
        }
    }

    /// <summary>A second data source on this test's schema, for a test that configures it (logging); the caller disposes it.</summary>
    public NpgsqlDataSource CreateDataSource(Action<NpgsqlDataSourceBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var builder = new NpgsqlDataSourceBuilder(_connectionString);
        configure(builder);
        return builder.Build();
    }

    internal NpgsqlConnection OpenLegacyConnection() => _dataSource.OpenConnection();

    public override bool KeyListsAreArrays => true;

    public override bool StoresOffsets => false;

    public override bool StoresTimeAsText => false;

    public override long TimestampResolutionTicks => TimeSpan.TicksPerMicrosecond;

    // The provider takes no connection string.
    public override string ConnectionString => "data-source";

    public override ISpoObjectSpace OpenObjectSpace(SpoModel model) => model.OpenObjectSpace();

    public override ISpoConnection OpenConnection(ISpoProvider provider) => provider.Open();

    public override ISpoObjectSpace OpenObjectSpace(SpoModel model, ISpoExecutionContext context) => model.OpenObjectSpace(context);

    public override ISpoObjectSpace OpenObjectSpace(SpoModel model, Frelis.SPO.Abstractions.ObjectSpace.SpoObjectSpaceOptions options) => model.OpenObjectSpace(options);

    public override Frelis.SPO.Abstractions.Migrations.SpoMigrationStatus GetMigrationStatus(SpoModel model) => model.GetMigrationStatus();

    public override void ApplyMigrations(SpoModel model) => model.ApplyMigrations();

    public override Task ApplyMigrationsAsync(SpoModel model) => model.ApplyMigrationsAsync();

    public override void Adopt(SpoModel model) => model.Adopt();

    protected override ApplicationConnection OpenApplicationConnectionCore() => new PostgreSqlApplicationConnection(_dataSource);

    protected override IDisposable HoldMigrationLockCore()
    {
        var held = _dataSource.OpenConnection();
        using (var command = held.CreateCommand())
        {
            command.CommandText = $"SELECT pg_advisory_lock({Frelis.SPO.Provider.PostgreSQL.Migrations.PostgreSqlMigrationRunner.LockKey(held, null, "spo_migrations")})";
            command.ExecuteNonQuery();
        }
        return held;
    }

    public override void RepairChecksum(SpoModel model, string stream, long version) => model.RepairMigrationChecksum(stream, version);

    public NpgsqlDataSource DataSource => _dataSource;

    internal string SchemaConnectionString => _connectionString;

    public override ISpoProvider CreateProvider() => new PostgreSqlProvider(_dataSource);

    public override void Execute(string sql)
    {
        using var command = _dataSource.CreateCommand(sql);
        command.ExecuteNonQuery();
    }

    public override object? Scalar(string sql)
    {
        using var command = _dataSource.CreateCommand(sql);
        var value = command.ExecuteScalar();
        return value is DBNull ? null : value;
    }

    public object? Scalar(string sql, params NpgsqlParameter[] parameters)
    {
        using var command = _dataSource.CreateCommand(sql);
        foreach (var p in parameters)
            command.Parameters.Add(p);
        var value = command.ExecuteScalar();
        return value is DBNull ? null : value;
    }

    // EXPLAIN on one connection that prefers an index to a scan of a small table; the setting ends with the connection.
    public override string QueryPlan(string sql)
    {
        using var connection = _dataSource.OpenConnection();
        using (var setting = connection.CreateCommand())
        {
            setting.CommandText = "SET enable_seqscan = off";
            setting.ExecuteNonQuery();
        }
        using var command = connection.CreateCommand();
        command.CommandText = "EXPLAIN " + sql;
        using var reader = command.ExecuteReader();
        var lines = new List<string>();
        while (reader.Read())
            lines.Add(reader.GetString(0));
        return string.Join("\n", lines);
    }

    public override IReadOnlyList<IReadOnlyList<object?>> Rows(string sql)
    {
        using var command = _dataSource.CreateCommand(sql);
        using var reader = command.ExecuteReader();
        var rows = new List<IReadOnlyList<object?>>();
        while (reader.Read())
        {
            var row = new object?[reader.FieldCount];
            for (var i = 0; i < row.Length; i++)
                row[i] = reader.IsDBNull(i) ? null : reader.GetValue(i);
            rows.Add(row);
        }

        return rows;
    }

    public override string GuidLiteral(Guid id) => $"'{id:D}'::uuid";

    public override Guid ToGuid(object stored) => (Guid)stored;

    public override bool ToBoolean(object stored) => (bool)stored;

    public override DateTime ToUtc(object stored) => ((DateTime)stored).ToUniversalTime();

    // INTEGER is 64 bit in the neutral DDL, as in SQLite; BLOB stands for a GUID key, which is a native uuid here (D-61).
    // DECIMAL is the size the shared entities declare.
    public override string Ddl(string neutralSql) =>
        Regex.Replace(neutralSql, @"\b(TEXT250|TEXT|INTEGER|BLOB|GUIDTEXT|INT32|BOOL|DECIMAL|TICKS|UTCTEXT|BYTES)\b", m => m.Value switch
        {
            "TEXT250" => "character varying(250)", // the audit "by" columns (D-130)
            "TEXT" => "text",
            "INTEGER" => "bigint",
            "BLOB" or "GUIDTEXT" => "uuid", // a Guid is uuid whatever the storage format says (D-153)
            "INT32" => "integer",
            "BOOL" => "boolean",
            "DECIMAL" => "numeric(18,4)",
            "BYTES" => "bytea",
            _ => "timestamptz",
        });

    public override string SchemaFingerprint() => string.Join("\n",
        Rows("SELECT 'column|' || table_name || '|' || column_name || '|' || data_type || '|' || is_nullable FROM information_schema.columns " +
             "WHERE table_schema = current_schema() ORDER BY table_name COLLATE \"C\", ordinal_position").Select(r => (string)r[0]!)
        .Concat(Rows("SELECT 'index|' || tablename || '|' || indexname || '|' || indexdef FROM pg_indexes WHERE schemaname = current_schema() " +
                     "ORDER BY indexname COLLATE \"C\"").Select(r => ((string)r[0]!).Replace(_schema + ".", string.Empty, StringComparison.Ordinal))));

    protected override void ApplyOperationsCore(IReadOnlyList<Frelis.SPO.Abstractions.Migrations.SpoMigrationOperation> operations, string? tablePrefix)
    {
        using var connection = _dataSource.OpenConnection();
        Frelis.SPO.Provider.PostgreSQL.Migrations.PostgreSqlMigrationExecutor.ApplyInTransaction(connection, operations, tablePrefix);
    }

    protected override void CreateStampedSchema(Frelis.SPO.Abstractions.Schema.SchemaModel schema)
    {
        using var connection = _dataSource.OpenConnection();
        PostgreSqlSchemaInitializer.CreateStamped(connection, schema);
    }

    public override IReadOnlyList<string> TableNames() =>
        [.. Rows("SELECT table_name::text FROM information_schema.tables WHERE table_schema = current_schema() AND table_type = 'BASE TABLE' " +
                 "ORDER BY table_name COLLATE \"C\"").Select(r => (string)r[0]!)];

    public override IReadOnlyList<string> ColumnNames(string table) =>
        [.. Rows($"SELECT column_name::text FROM information_schema.columns WHERE table_schema = current_schema() AND lower(table_name) = lower('{Quote(table)}') " +
                 "ORDER BY ordinal_position").Select(r => (string)r[0]!)];

    public override void RenameForeignKey(string table, string name, string newName) =>
        Execute($"ALTER TABLE \"{table}\" RENAME CONSTRAINT \"{name}\" TO \"{newName}\"");

    public override void DropForeignKeys(string table)
    {
        var keys = Rows("SELECT k.conname::text FROM pg_constraint k JOIN pg_class c ON c.oid = k.conrelid " +
                        $"WHERE c.relnamespace = to_regnamespace(current_schema()) AND c.relname = '{Quote(table)}' AND k.contype = 'f'");
        foreach (var key in keys)
            Execute($"ALTER TABLE \"{table}\" DROP CONSTRAINT \"{key[0]}\"");
    }

    // PostgreSQL has no switch for foreign keys without superuser rights: the keys are dropped, the statement runs, and they come back
    // NOT VALID, so the rows that are there are not checked until a key is validated or created again.
    public override void ExecuteWithoutForeignKeys(string table, string sql)
    {
        var keys = Rows("SELECT k.conname::text, pg_get_constraintdef(k.oid) FROM pg_constraint k JOIN pg_class c ON c.oid = k.conrelid " +
                        $"WHERE c.relnamespace = to_regnamespace(current_schema()) AND c.relname = '{Quote(table)}' AND k.contype = 'f'");
        foreach (var key in keys)
            Execute($"ALTER TABLE \"{table}\" DROP CONSTRAINT \"{key[0]}\"");
        Execute(sql);
        foreach (var key in keys)
            Execute($"ALTER TABLE \"{table}\" ADD CONSTRAINT \"{key[0]}\" {key[1]} NOT VALID");
    }

    public override IReadOnlyList<string> ForeignKeyDescriptions(string table) =>
        [.. Rows("SELECT ARRAY(SELECT a.attname::text FROM unnest(c.conkey) WITH ORDINALITY AS k(attnum, ord) " +
                 "JOIN pg_attribute a ON a.attrelid = c.conrelid AND a.attnum = k.attnum ORDER BY k.ord) FROM pg_constraint c JOIN pg_class t ON t.oid = c.conrelid " +
                 $"WHERE c.contype = 'f' AND t.relnamespace = to_regnamespace(current_schema()) AND t.relname = '{Quote(table)}'")
            .Select(r => string.Join(",", (string[])r[0]!))];

    public override IndexShape? IndexDescription(string table, string name)
    {
        var rows = Rows("SELECT pg_get_expr(x.indpred, x.indrelid), ARRAY(SELECT a.attname::text FROM unnest(x.indkey::int2[]) WITH ORDINALITY AS k(attnum, ord) " +
                        "JOIN pg_attribute a ON a.attrelid = x.indrelid AND a.attnum = k.attnum WHERE k.ord <= x.indnkeyatts ORDER BY k.ord) " +
                        "FROM pg_index x JOIN pg_class i ON i.oid = x.indexrelid JOIN pg_class t ON t.oid = x.indrelid " +
                        $"WHERE t.relnamespace = to_regnamespace(current_schema()) AND t.relname = '{Quote(table)}' AND i.relname = '{Quote(name)}'");
        return rows.Count == 0 ? null : new IndexShape((string[])rows[0][1]!, rows[0][0] as string);
    }

    public override string UnrebuiltIndexSql(string name, string table, string column, string otherColumn) =>
        $"CREATE INDEX \"{name}\" ON \"{table}\" (\"{column}\") INCLUDE (\"{otherColumn}\")";

    public override string? PrimaryKeyColumn(string table) =>
        Scalar("SELECT a.attname::text FROM pg_index i JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = ANY(i.indkey) " +
               $"WHERE i.indisprimary AND i.indrelid = (SELECT c.oid FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace WHERE n.nspname = current_schema() AND lower(c.relname) = lower('{Quote(table)}')) ORDER BY array_position(i.indkey::int2[], a.attnum) LIMIT 1") as string;

    public override string ColumnType(string table, string column) =>
        DataType(table, column) switch
        {
            "integer" or "bigint" or "smallint" or "boolean" => "INTEGER",
            "text" or "character varying" => "TEXT",
            "bytea" or "uuid" => "BLOB",
            var other => other.ToUpperInvariant(),
        };

    // A uuid has no length(); it is stored as 16 bytes.
    public override long StoredLength(string table, string column) =>
        Convert.ToInt64(Scalar(DataType(table, column) == "uuid"
            ? $"SELECT 16 FROM \"{table}\" LIMIT 1"
            : $"SELECT length(\"{column}\") FROM \"{table}\" LIMIT 1"), CultureInfo.InvariantCulture);

    public override ValueFailure CaptureValueError(Action action)
    {
        var ex = Assert.Throws<SpoValueException>(action);
        return new ValueFailure(ex.Code, ex.Table, ex.Column);
    }

    public override void Dispose()
    {
        _dataSource.Dispose();
        var run = PostgreSqlServer.RunConnectionString;
        if (run is null)
            return;
        using var connection = new NpgsqlConnection(run);
        connection.Open();
        using var drop = connection.CreateCommand();
        drop.CommandText = $"DROP SCHEMA \"{_schema}\" CASCADE";
        drop.ExecuteNonQuery();
    }

    public override int? ColumnLength(string table, string column)
    {
        var length = Scalar($"SELECT character_maximum_length FROM information_schema.columns WHERE table_schema = current_schema() AND lower(table_name) = lower('{Quote(table)}') " +
                            $"AND column_name = '{Quote(column)}'");
        return length is null or DBNull ? null : Convert.ToInt32(length, System.Globalization.CultureInfo.InvariantCulture);
    }

    private string DataType(string table, string column) =>
        (string)Scalar($"SELECT data_type::text FROM information_schema.columns WHERE table_schema = current_schema() AND lower(table_name) = lower('{Quote(table)}') " +
                       $"AND column_name = '{Quote(column)}'")!;

    private static string Quote(string value) => value.Replace("'", "''", StringComparison.Ordinal);
}

internal sealed class PostgreSqlApplicationConnection(NpgsqlDataSource dataSource) : ApplicationConnection
{
    private readonly NpgsqlConnection _connection = dataSource.OpenConnection();
    private NpgsqlTransaction? _transaction;
    private NpgsqlConnection? _other;
    private NpgsqlTransaction? _otherTransaction;

    public override bool IsOpen => _connection.State == System.Data.ConnectionState.Open;

    public override void Begin() => _transaction = _connection.BeginTransaction();

    public override void Commit()
    {
        _transaction!.Commit();
        _transaction = null;
    }

    public override void Rollback()
    {
        _transaction!.Rollback();
        _transaction = null;
    }

    private NpgsqlCommand Command(string sql)
    {
        var command = _connection.CreateCommand();
        command.Transaction = _transaction;
        command.CommandText = sql;
        return command;
    }

    public override void Execute(string sql)
    {
        using var command = Command(sql);
        command.ExecuteNonQuery();
    }

    public override object? Scalar(string sql)
    {
        using var command = Command(sql);
        return command.ExecuteScalar();
    }

    public override ISpoObjectSpace OpenObjectSpace(SpoModel model, bool inTransaction, ISpoExecutionContext? context = null, SpoSchemaMode? schemaMode = null) =>
        model.OpenObjectSpace(_connection, inTransaction ? _transaction : null, context, schemaMode);

    public override ISpoObjectSpace OpenObjectSpaceWithForeignTransaction(SpoModel model)
    {
        _other = dataSource.OpenConnection();
        _otherTransaction = _other.BeginTransaction();
        return model.OpenObjectSpace(_connection, _otherTransaction);
    }

    public override void Close() => _connection.Close();

    public override void Dispose()
    {
        _transaction?.Dispose();
        _otherTransaction?.Dispose();
        _other?.Dispose();
        _connection.Dispose();
    }
}
