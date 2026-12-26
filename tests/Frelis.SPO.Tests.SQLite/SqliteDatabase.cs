using Frelis.SPO.Core.Model;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Abstractions.ObjectSpace;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Provider.SQLite;
using Frelis.SPO.Provider.SQLite.Schema;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

/// <summary>One temp file database for one test, with no idle connections held by the model or the driver.</summary>
public sealed class SqliteDatabase : ProviderDatabase
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"spo-cf-{Guid.NewGuid():N}.db");

    public override string ConnectionString => $"Data Source={_path};Pooling=False";

    public override ISpoProvider CreateProvider() => new SqliteProvider();

    public override void Execute(string sql)
    {
        using var raw = Open();
        using var command = raw.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    public override object? Scalar(string sql)
    {
        using var raw = Open();
        using var command = raw.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    // EXPLAIN QUERY PLAN: the fourth column is the step's text, for example "SEARCH T USING INDEX ix_T_a (a=?)".
    public override string QueryPlan(string sql) => string.Join("\n", Rows("EXPLAIN QUERY PLAN " + sql).Select(r => Convert.ToString(r[3], System.Globalization.CultureInfo.InvariantCulture)));

    public override IReadOnlyList<IReadOnlyList<object?>> Rows(string sql)
    {
        using var raw = Open();
        using var command = raw.CreateCommand();
        command.CommandText = sql;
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

    // Keys are stored as big-endian BLOBs (D-44), so SQL compares them with a blob literal.
    public override string GuidLiteral(Guid id) => $"X'{Convert.ToHexString(id.ToByteArray(bigEndian: true))}'";

    public override Guid ToGuid(object stored) => new((byte[])stored, bigEndian: true);

    public override bool ToBoolean(object stored) => Convert.ToInt64(stored, System.Globalization.CultureInfo.InvariantCulture) != 0;

    public override DateTime ToUtc(object stored) => new(Convert.ToInt64(stored, System.Globalization.CultureInfo.InvariantCulture), DateTimeKind.Utc);

    public override string SchemaFingerprint() => string.Join("\n",
        Rows("SELECT type || '|' || name || '|' || tbl_name || '|' || ifnull(sql, '') FROM sqlite_master ORDER BY type, name").Select(r => (string)r[0]!));

    protected override void CreateStampedSchema(Frelis.SPO.Abstractions.Schema.SchemaModel schema)
    {
        using var connection = new SqliteProvider().Open(ConnectionString);
        SqliteSchemaInitializer.CreateStamped(connection, schema);
    }

    protected override ApplicationConnection OpenApplicationConnectionCore() => new SqliteApplicationConnection(ConnectionString);

    protected override IDisposable HoldMigrationLockCore()
    {
        var held = new SqliteProvider().Open(ConnectionString);
        using var command = held.CreateCommand();
        command.CommandText = "BEGIN IMMEDIATE";
        command.ExecuteNonQuery();
        return held;
    }

    protected override void ApplyOperationsCore(IReadOnlyList<Frelis.SPO.Abstractions.Migrations.SpoMigrationOperation> operations, string? tablePrefix)
    {
        using var connection = new SqliteProvider().Open(ConnectionString);
        Frelis.SPO.Provider.SQLite.Migrations.SqliteMigrationExecutor.ApplyInTransaction(connection, operations, tablePrefix);
    }

    public override IReadOnlyList<string> TableNames() =>
        [.. Rows("SELECT name FROM sqlite_master WHERE type = 'table' AND substr(name, 1, 7) <> 'sqlite_' ORDER BY name").Select(r => (string)r[0]!)];

    public override IReadOnlyList<string> ColumnNames(string table) =>
        [.. Rows($"SELECT name FROM pragma_table_info('{table.Replace("'", "''")}') ORDER BY cid").Select(r => (string)r[0]!)];

    // SQLite cannot rename a constraint: the table is rebuilt from its own CREATE statement with the name replaced, and its indexes after it.
    public override void RenameForeignKey(string table, string name, string newName)
    {
        var quoted = table.Replace("'", "''");
        var create = (string)Scalar($"SELECT sql FROM sqlite_master WHERE type = 'table' AND name = '{quoted}'")!;
        var indexes = Rows($"SELECT sql FROM sqlite_master WHERE type = 'index' AND tbl_name = '{quoted}' AND sql IS NOT NULL").Select(r => (string)r[0]!).ToArray();
        Assert.Contains($"\"{name}\"", create, StringComparison.Ordinal);
        Execute($"PRAGMA foreign_keys = OFF; ALTER TABLE \"{table}\" RENAME TO \"{table}__old\"; " +
                create.Replace($"\"{name}\"", $"\"{newName}\"", StringComparison.Ordinal) + $"; INSERT INTO \"{table}\" SELECT * FROM \"{table}__old\"; " +
                $"DROP TABLE \"{table}__old\"; " + string.Concat(indexes.Select(sql => sql + "; ")) + "PRAGMA foreign_keys = ON;");
    }

    // The table is rebuilt from its own CREATE statement without the CONSTRAINT ... FOREIGN KEY clauses, and its indexes after it.
    public override void DropForeignKeys(string table)
    {
        var quoted = table.Replace("'", "''");
        var create = (string)Scalar($"SELECT sql FROM sqlite_master WHERE type = 'table' AND name = '{quoted}'")!;
        var indexes = Rows($"SELECT sql FROM sqlite_master WHERE type = 'index' AND tbl_name = '{quoted}' AND sql IS NOT NULL").Select(r => (string)r[0]!).ToArray();
        var without = System.Text.RegularExpressions.Regex.Replace(create, @",\s*CONSTRAINT\s+""[^""]+""\s+FOREIGN KEY\s*\([^)]*\)\s*REFERENCES\s+""[^""]+""\s*\([^)]*\)", string.Empty,
            System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        Assert.NotEqual(create, without);
        Execute($"PRAGMA foreign_keys = OFF; ALTER TABLE \"{table}\" RENAME TO \"{table}__old\"; " + without + $"; INSERT INTO \"{table}\" SELECT * FROM \"{table}__old\"; " +
                $"DROP TABLE \"{table}__old\"; " + string.Concat(indexes.Select(sql => sql + "; ")) + "PRAGMA foreign_keys = ON;");
    }

    public override void ExecuteWithForeignKeys(string sql) => Execute("PRAGMA foreign_keys = ON; " + sql);

    public override void ExecuteWithoutForeignKeys(string table, string sql) => Execute("PRAGMA foreign_keys = OFF; " + sql);

    // The condition is the text behind the WHERE of the database's own statement, as the schema check and the tenant switch read it.
    public override IReadOnlyList<string> ForeignKeyDescriptions(string table) =>
        [.. Rows($"SELECT id, \"from\" FROM pragma_foreign_key_list('{table.Replace("'", "''", StringComparison.Ordinal)}') ORDER BY id, seq")
            .GroupBy(r => r[0]).Select(k => string.Join(",", k.Select(r => (string)r[1]!)))];

    public override IndexShape? IndexDescription(string table, string name)
    {
        var quoted = name.Replace("'", "''", StringComparison.Ordinal);
        if (Scalar($"SELECT sql FROM sqlite_master WHERE type = 'index' AND name = '{quoted}' AND tbl_name = '{table.Replace("'", "''", StringComparison.Ordinal)}'") is not string statement)
            return null;
        var columns = Rows($"SELECT name FROM pragma_index_info('{quoted}') ORDER BY seqno").Select(r => (string)r[0]!).ToArray();
        var where = statement.IndexOf(") WHERE ", StringComparison.OrdinalIgnoreCase);
        return new IndexShape(columns, where < 0 ? null : statement[(where + 8)..]);
    }

    public override string UnrebuiltIndexSql(string name, string table, string column, string otherColumn) =>
        $"CREATE INDEX \"{name}\" ON \"{table}\" ((lower(\"{column}\")))";

    // SQLite adds a foreign key only with a new column, never to the columns a table has.
    public override bool TryAddCascadingForeignKey(string table, string name, string column, string referencedTable, string referencedColumn) => false;

    public override string? PrimaryKeyColumn(string table) =>
        Scalar($"SELECT name FROM pragma_table_info('{table.Replace("'", "''")}') WHERE pk = 1") as string;

    public override string ColumnType(string table, string column) =>
        (string)Scalar($"SELECT type FROM pragma_table_info('{table.Replace("'", "''")}') WHERE name = '{column.Replace("'", "''")}'")!;

    public override long StoredLength(string table, string column) =>
        Convert.ToInt64(Scalar($"SELECT length(\"{column}\") FROM \"{table}\" LIMIT 1"), System.Globalization.CultureInfo.InvariantCulture);

    public override ValueFailure CaptureValueError(Action action)
    {
        var ex = Assert.Throws<SpoValueException>(action);
        return new ValueFailure(ex.Code, ex.Table, ex.Column);
    }

    // Everything but TEXT, BLOB and the text time format is an integer in SQLite; decimals are text (D-44). TEXT250 is the audit
    // "by" column, a text of at most 250 characters: SQLite has no bounded text, so it is TEXT.
    public override string Ddl(string neutralSql) =>
        Regex.Replace(neutralSql, @"\b(INT32|BOOL|DECIMAL|TICKS|UTCTEXT|BYTES|TEXT250|GUIDTEXT)\b", m => m.Value switch { "DECIMAL" or "UTCTEXT" or "TEXT250" or "GUIDTEXT" => "TEXT", "BYTES" => "BLOB", _ => "INTEGER" });

    public override void Dispose()
    {
        // Windows keeps a file locked while a pooled or just-closed handle lingers; cleanup must never fail a test.
        SqliteConnection.ClearAllPools();
        foreach (var file in new[] { _path, _path + "-wal", _path + "-shm", _path + "-journal" })
        {
            for (var attempt = 0; attempt < 10; attempt++)
            {
                try
                {
                    File.Delete(file);
                    break;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    if (attempt == 9)
                        break; // leave the temp file behind: it is cleanup, not what the test proves
                    Thread.Sleep(50);
                }
            }
        }
    }

    // A raw connection can open the file before the provider does. Start it in WAL mode to avoid a journal-mode switch during
    // a test that uses the file from both the raw fixture and the remote server (P1.F26.29).
    private readonly Lock _walGate = new();
    private bool _walSet;

    private SqliteConnection Open()
    {
        var raw = new SqliteConnection(ConnectionString);
        try
        {
            raw.Open();
            lock (_walGate)
            {
                if (!_walSet)
                {
                    using var wal = raw.CreateCommand();
                    wal.CommandText = "PRAGMA journal_mode = WAL";
                    wal.ExecuteNonQuery();
                    _walSet = true;
                }
            }
            return raw;
        }
        catch
        {
            raw.Dispose();
            throw;
        }
    }
}

internal sealed class SqliteApplicationConnection(string connectionString) : ApplicationConnection
{
    private readonly SqliteConnection _connection = new SqliteProvider().Open(connectionString);
    private SqliteTransaction? _transaction;
    private SqliteConnection? _other;
    private SqliteTransaction? _otherTransaction;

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

    private SqliteCommand Command(string sql)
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
        _other = new SqliteProvider().Open(connectionString);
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
