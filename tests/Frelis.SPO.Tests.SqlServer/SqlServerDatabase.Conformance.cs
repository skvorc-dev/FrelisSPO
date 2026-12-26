using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Provider.SqlServer;
using Frelis.SPO.Provider.SqlServer.Migrations;
using Frelis.SPO.Provider.SqlServer.Schema;
using Frelis.SPO.Provider.SqlServer.Sql;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// What the shared conformance suites need from a database (card P1.F12.7).
public sealed partial class SqlServerDatabase
{
    private SqlServerDialect Dialect => new(Schema);

    public override bool StoresOffsets => false;

    public override bool StoresTimeAsText => false;

    public override long TimestampResolutionTicks => TimeSpan.TicksPerMicrosecond;

    public override ISpoProvider CreateProvider() => CreateProvider(null);

    // The provider has its connection string; nothing is passed at the open.
    public override ISpoObjectSpace OpenObjectSpace(SpoModel model) => model.OpenObjectSpace();

    public override ISpoConnection OpenConnection(ISpoProvider provider) => provider.Open();

    public override ISpoObjectSpace OpenObjectSpace(SpoModel model, ISpoExecutionContext context) => model.OpenObjectSpace(context);

    public override ISpoObjectSpace OpenObjectSpace(SpoModel model, Frelis.SPO.Abstractions.ObjectSpace.SpoObjectSpaceOptions options) => model.OpenObjectSpace(options);

    public override Frelis.SPO.Abstractions.Migrations.SpoMigrationStatus GetMigrationStatus(SpoModel model) => model.GetMigrationStatus();

    public override void ApplyMigrations(SpoModel model) => model.ApplyMigrations();

    public override Task ApplyMigrationsAsync(SpoModel model) => model.ApplyMigrationsAsync();

    public override void Adopt(SpoModel model) => model.Adopt();

    public override void RepairChecksum(SpoModel model, string stream, long version) => model.RepairMigrationChecksum(stream, version);

    // SET SHOWPLAN_TEXT must be alone in its batch; while it is on, a statement returns its plan as text rows instead of running.
    public override string QueryPlan(string sql)
    {
        using var connection = new SqlConnection(_connectionString);
        connection.Open();
        using (var on = connection.CreateCommand())
        {
            on.CommandText = "SET SHOWPLAN_TEXT ON";
            on.ExecuteNonQuery();
        }
        var lines = new List<string>();
        using (var command = connection.CreateCommand())
        {
            command.CommandText = Qualify(sql);
            using var reader = command.ExecuteReader();
            do
            {
                while (reader.Read())
                    lines.Add(reader.GetString(0));
            }
            while (reader.NextResult());
        }
        using (var off = connection.CreateCommand())
        {
            off.CommandText = "SET SHOWPLAN_TEXT OFF";
            off.ExecuteNonQuery();
        }
        return string.Join("\n", lines);
    }

    public override IReadOnlyList<IReadOnlyList<object?>> Rows(string sql)
    {
        using var connection = new SqlConnection(_connectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = Qualify(sql);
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

    // Catalog reads can be the deadlock victim while another test changes its schema. Each attempt starts with a fresh reader and row buffer.
    private IReadOnlyList<IReadOnlyList<object?>> CatalogRows(string sql) =>
        SqlServerSchemaInitializer.RetryCatalogReadAsync(async: false, canRetry: true, _ => Task.FromResult(Rows(sql)), default)
            .GetAwaiter().GetResult();

    /// <summary>Makes the portable SQL of a shared suite run here (<see cref="SqlServerPortableSql"/>).</summary>
    public string Qualify(string sql) => SqlServerPortableSql.Qualify(sql, Schema, DeclaredType);

    // The column's type as its definition wrote it: ALTER COLUMN needs the whole type again.
    private string DeclaredType(string table, string column)
    {
        var row = CatalogRows("SELECT ty.name, c.max_length, c.precision, c.scale, c.collation_name FROM sys.columns c JOIN sys.types ty ON ty.user_type_id = c.system_type_id " +
                       $"WHERE c.object_id = OBJECT_ID(N'[{Schema}].[{Quote(table)}]') AND c.name = N'{Quote(column)}'").Single();
        var (name, length, collation) = ((string)row[0]!, Convert.ToInt32(row[1], CultureInfo.InvariantCulture), (string?)row[4]);
        var type = name switch
        {
            "nvarchar" => length < 0 ? "nvarchar(max)" : FormattableString.Invariant($"nvarchar({length / 2})"),
            "varbinary" => length < 0 ? "varbinary(max)" : FormattableString.Invariant($"varbinary({length})"),
            "decimal" => FormattableString.Invariant($"decimal({row[2]},{row[3]})"),
            "datetime2" or "time" => FormattableString.Invariant($"{name}({row[3]})"),
            _ => name,
        };
        return collation is null ? type : type + " COLLATE " + collation;
    }

    public override string GuidLiteral(Guid id) => SqlServerDialect.GuidLiteral(id);

    public override Guid ToGuid(object stored) => SqlServerGuids.FromStored((Guid)stored);

    public override bool ToBoolean(object stored) => (bool)stored;

    public override DateTime ToUtc(object stored) => DateTime.SpecifyKind((DateTime)stored, DateTimeKind.Utc);

    public override bool ForeignKeysAreDeferred => false;

    public override string EnumTextColumnType => "nvarchar(128) COLLATE " + SqlServerActivationChecks.RequiredCollation;

    public override string NativeSql(string portableSql) => Qualify(portableSql);

    // An nvarchar(max) cannot be an index key; a migration that indexes a text declares a length that fits (the provider refuses the index otherwise).
    public override int? IndexableTextLength => 450;

    public override string Ddl(string neutralSql) => SqlServerPortableSql.Ddl(neutralSql);

    // The run's database holds the tables of thousands of tests. From this schema's tables to their columns by key, whatever the statistics of
    // the catalog say: reading every column of the database first can take longer than the 30 seconds a command has.
    private const string FromTheSchema = " OPTION (FORCE ORDER, LOOP JOIN)";

    public override string SchemaFingerprint() => string.Join("\n",
        CatalogRows("SELECT CONCAT('column|', t.name, '|', c.name, '|', ty.name, '|', c.max_length, '|', c.is_nullable) FROM sys.tables t " +
             "JOIN sys.columns c ON c.object_id = t.object_id JOIN sys.types ty ON ty.user_type_id = c.system_type_id " +
             $"WHERE t.schema_id = SCHEMA_ID(N'{Schema}') ORDER BY t.name, c.column_id" + FromTheSchema).Select(r => (string)r[0]!)
        .Concat(CatalogRows("SELECT CONCAT('index|', t.name, '|', i.name, '|', i.is_unique, '|', i.filter_definition) FROM sys.tables t " +
                     $"JOIN sys.indexes i ON i.object_id = t.object_id AND i.name IS NOT NULL WHERE t.schema_id = SCHEMA_ID(N'{Schema}') ORDER BY i.name" + FromTheSchema).Select(r => (string)r[0]!)));

    protected override void ApplyOperationsCore(IReadOnlyList<Frelis.SPO.Abstractions.Migrations.SpoMigrationOperation> operations, string? tablePrefix)
    {
        using var connection = new SqlConnection(_connectionString);
        connection.Open();
        SqlServerMigrationExecutor.ApplyInTransaction(connection, operations, Dialect, tablePrefix);
    }

    protected override void CreateStampedSchema(SchemaModel schema)
    {
        using var connection = new SqlConnection(_connectionString);
        connection.Open();
        SqlServerSchemaInitializer.CreateStamped(connection, schema, Dialect);
    }

    public override IReadOnlyList<string> TableNames() =>
        [.. CatalogRows($"SELECT t.name FROM sys.tables t WHERE t.schema_id = SCHEMA_ID(N'{Schema}') ORDER BY t.name").Select(r => (string)r[0]!)];

    public override IReadOnlyList<string> ColumnNames(string table) =>
        [.. CatalogRows("SELECT c.name FROM sys.columns c JOIN sys.tables t ON t.object_id = c.object_id " +
                 $"WHERE t.schema_id = SCHEMA_ID(N'{Schema}') AND LOWER(t.name) = LOWER(N'{Quote(table)}') ORDER BY c.column_id").Select(r => (string)r[0]!)];

    public override void RenameForeignKey(string table, string name, string newName) =>
        Execute($"EXEC sp_rename N'[{Schema}].[{Quote(name)}]', N'{Quote(newName)}', N'OBJECT'");

    public override void DropForeignKeys(string table)
    {
        var keys = CatalogRows($"SELECT f.name FROM sys.foreign_keys f WHERE f.parent_object_id = OBJECT_ID(N'[{Schema}].[{Quote(table)}]')");
        foreach (var key in keys)
            Execute($"ALTER TABLE [{Schema}].[{Quote(table)}] DROP CONSTRAINT [{Quote((string)key[0]!)}]");
    }

    // NOCHECK lets the statement through; CHECK without WITH CHECK turns the keys on again without checking the rows that are there.
    public override void ExecuteWithoutForeignKeys(string table, string sql) =>
        Execute($"ALTER TABLE [{Schema}].[{Quote(table)}] NOCHECK CONSTRAINT ALL; {sql}; ALTER TABLE [{Schema}].[{Quote(table)}] CHECK CONSTRAINT ALL");

    public override IReadOnlyList<string> ForeignKeyDescriptions(string table) =>
        [.. CatalogRows("SELECT k.constraint_object_id, c.name FROM sys.foreign_key_columns k JOIN sys.columns c ON c.object_id = k.parent_object_id AND c.column_id = k.parent_column_id " +
                        $"WHERE k.parent_object_id = OBJECT_ID(N'[{Schema}].[{Quote(table)}]') ORDER BY k.constraint_object_id, k.constraint_column_id")
            .GroupBy(r => r[0]).Select(k => string.Join(",", k.Select(r => (string)r[1]!)))];

    public override IndexShape? IndexDescription(string table, string name)
    {
        var id = $"OBJECT_ID(N'[{Schema}].[{Quote(table)}]')";
        var rows = CatalogRows($"SELECT i.index_id, i.filter_definition FROM sys.indexes i WHERE i.object_id = {id} AND i.name = N'{Quote(name)}'");
        if (rows.Count == 0)
            return null;
        var columns = CatalogRows("SELECT c.name FROM sys.index_columns ic JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id " +
                           $"WHERE ic.object_id = {id} AND ic.index_id = {rows[0][0]} AND ic.key_ordinal > 0 ORDER BY ic.key_ordinal").Select(r => (string)r[0]!).ToArray();
        return new IndexShape(columns, rows[0][1] as string);
    }

    public override string UnrebuiltIndexSql(string name, string table, string column, string otherColumn) =>
        $"CREATE INDEX [{Quote(name)}] ON [{Schema}].[{Quote(table)}] ([{Quote(column)}]) INCLUDE ([{Quote(otherColumn)}])";

    public override string? PrimaryKeyColumn(string table) =>
        (string?)Scalar("SELECT TOP 1 c.name FROM sys.indexes i JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id " +
                        "JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id " +
                        $"WHERE i.is_primary_key = 1 AND i.object_id = OBJECT_ID(N'[{Schema}].[{Quote(table)}]') ORDER BY ic.key_ordinal");

    public override string ColumnType(string table, string column) =>
        DataType(table, column) switch
        {
            "int" or "bigint" or "smallint" or "tinyint" or "bit" => "INTEGER",
            "nvarchar" => "TEXT",
            "varbinary" or "uniqueidentifier" => "BLOB",
            var other => other.ToUpperInvariant(),
        };

    // A uniqueidentifier is 16 bytes; text is counted in characters, as on the other providers.
    public override long StoredLength(string table, string column) =>
        Convert.ToInt64(Scalar(DataType(table, column) switch
        {
            "uniqueidentifier" => $"SELECT TOP 1 16 FROM [{Schema}].[{Quote(table)}]",
            "nvarchar" => $"SELECT TOP 1 DATALENGTH([{Quote(column)}]) / 2 FROM [{Schema}].[{Quote(table)}]",
            _ => $"SELECT TOP 1 DATALENGTH([{Quote(column)}]) FROM [{Schema}].[{Quote(table)}]",
        }), CultureInfo.InvariantCulture);

    public override ValueFailure CaptureValueError(Action action)
    {
        var ex = Assert.Throws<SpoValueException>(action);
        return new ValueFailure(ex.Code, ex.Table, ex.Column);
    }

    protected override ApplicationConnection OpenApplicationConnectionCore() => new SqlServerApplicationConnection(this);

    protected override IDisposable HoldMigrationLockCore()
    {
        var held = new SqlConnection(_connectionString);
        held.Open();
        var transaction = held.BeginTransaction();
        using (var command = held.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "EXEC sp_getapplock @Resource = @resource, @LockMode = N'Exclusive', @LockOwner = N'Transaction', @LockTimeout = 0";
            command.Parameters.AddWithValue("@resource", SqlServerMigrationRunner.LockName(Dialect, "spo_migrations"));
            command.ExecuteNonQuery();
        }
        return new Held(held, transaction);
    }

    private sealed class Held(SqlConnection connection, SqlTransaction transaction) : IDisposable
    {
        public void Dispose()
        {
            transaction.Dispose();
            connection.Dispose();
        }
    }

    // nvarchar: max_length is in bytes, two per character, and -1 for nvarchar(max).
    public override int? ColumnLength(string table, string column)
    {
        var bytes = Convert.ToInt32(
            Scalar($"SELECT CAST(c.max_length AS int) FROM sys.columns c WHERE c.object_id = OBJECT_ID(N'[{Schema}].[{Quote(table)}]') AND c.name = N'{Quote(column)}'"),
            CultureInfo.InvariantCulture);
        return bytes > 0 ? bytes / 2 : null;
    }

    private string DataType(string table, string column) =>
        (string)Scalar("SELECT ty.name FROM sys.columns c JOIN sys.types ty ON ty.user_type_id = c.system_type_id " +
                       $"WHERE c.object_id = OBJECT_ID(N'[{Schema}].[{Quote(table)}]') AND c.name = N'{Quote(column)}'")!;

    private static string Quote(string value) => value.Replace("'", "''", StringComparison.Ordinal).Replace("]", "]]", StringComparison.Ordinal);
}

internal sealed class SqlServerApplicationConnection(SqlServerDatabase database) : ApplicationConnection
{
    private readonly SqlConnection _connection = Opened(database.ConnectionString);
    private SqlTransaction? _transaction;
    private SqlConnection? _other;
    private SqlTransaction? _otherTransaction;

    private static SqlConnection Opened(string connectionString)
    {
        var connection = new SqlConnection(connectionString);
        connection.Open();
        return connection;
    }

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

    private SqlCommand Command(string sql)
    {
        var command = _connection.CreateCommand();
        command.Transaction = _transaction;
        command.CommandText = database.Qualify(sql);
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
        _other = Opened(database.ConnectionString);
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
