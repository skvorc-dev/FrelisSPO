using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Provider.SqlServer.Sql;

namespace Frelis.SPO.Provider.SqlServer.Migrations;

/// <summary>Runs the operations of one migration inside the caller's transaction (D-68, card P1.F12.6).</summary>
/// <remarks>
/// DDL is transactional on SQL Server, so the operations of a migration commit together or not at all. Foreign keys of created tables
/// are added after every operation, which also checks the rows that are there. A lock that cannot be taken within the timeout fails
/// the operation; the session's previous lock timeout is put back afterwards, also on a connection the application owns.
/// </remarks>
internal static class SqlServerMigrationExecutor
{
    private const string Provider = "SQL Server";

    // The statement conflicted with a foreign key or check constraint.
    private const int ConstraintConflict = 547;

    /// <summary>CREATE UNIQUE INDEX ended because a duplicate key was found.</summary>
    private const int DuplicateKeyInIndex = 1505;

    // A migration waits this long for a lock, then fails with a code. The runner may choose another value (migrations.md).
    internal static readonly TimeSpan DefaultLockTimeout = TimeSpan.FromSeconds(5);

    /// <param name="connection">The connection.</param>
    /// <param name="transaction">The caller's transaction.</param>
    /// <param name="operations">The operations, in order.</param>
    /// <param name="dialect">The dialect with the schema.</param>
    /// <param name="tablePrefix">The application prefix.</param>
    /// <param name="lockTimeout">How long an operation waits for a lock.</param>
    /// <param name="model">The model the migrations lead to, or null. In tenant mode FrankenSPO's counter table is created in the tenant
    /// shape, and a tenant switch reads the declared text lengths from it (D-88, card P1.F10.3b-2).</param>
    public static void Apply(SqlConnection connection, SqlTransaction transaction, IReadOnlyList<SpoMigrationOperation> operations, SqlServerDialect dialect,
        string? tablePrefix, TimeSpan? lockTimeout = null, Frelis.SPO.Abstractions.Schema.SchemaModel? model = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(operations);
        ArgumentNullException.ThrowIfNull(dialect);
        // Card P1.F10.21: a table created in a mode takes the key length of the model's own table; a list that switches a mode leaves it to the switch.
        var switches = operations.Any(static o => o.Kind is SpoMigrationOperationKind.EnableTenantMode or SpoMigrationOperationKind.DisableTenantMode || IsCompanySwitch(o));
        var renderer = new SqlServerMigrationRenderer(dialect, tablePrefix)
        {
            TenantColumn = switches ? null : model?.TenantColumn,
            CompanyMode = !switches && model?.CompanyColumn is not null,
        };
        var milliseconds = (int)(lockTimeout ?? DefaultLockTimeout).TotalMilliseconds;
        int previous;
        try
        {
            // SET LOCK_TIMEOUT belongs to the session, not to the transaction: the value before is read and put back.
            previous = Convert.ToInt32(Scalar(connection, transaction, "SELECT @@LOCK_TIMEOUT"), CultureInfo.InvariantCulture);
            Execute(connection, transaction, "SET LOCK_TIMEOUT " + milliseconds.ToString(CultureInfo.InvariantCulture));
        }
        catch (Exception ex) when (Map(ex, null, null) is { } mapped)
        {
            throw mapped;
        }

        try
        {
            // A foreign key of a created table waits for the end of the list (a table may refer to one created after it), but not past a
            // tenant switch: the switch reads it from the catalog and rebuilds it led by the tenant column, behind the keys it refers to
            // (card P1.F10.5b). Each key keeps the operation and table it belongs to, for the message of a failure.
            var foreignKeys = new List<(string Sql, SpoMigrationOperation Operation, string Table)>();
            foreach (var operation in operations)
            {
                var isCompanySwitch = IsCompanySwitch(operation);
                var table = operation.Kind is SpoMigrationOperationKind.Sql or SpoMigrationOperationKind.EnableTenantMode or SpoMigrationOperationKind.DisableTenantMode
                    or SpoMigrationOperationKind.MarkCompanyOwned or SpoMigrationOperationKind.UnmarkCompanyOwned
                    ? null : renderer.Table(operation.Table);
                if (operation.Kind is SpoMigrationOperationKind.EnableTenantMode or SpoMigrationOperationKind.DisableTenantMode || isCompanySwitch)
                    AddForeignKeys(connection, transaction, foreignKeys);
                try
                {
                    if (operation.Kind == SpoMigrationOperationKind.Sql)
                        RunRawSql(connection, transaction, operation);
                    else if (operation.Kind is SpoMigrationOperationKind.EnableTenantMode or SpoMigrationOperationKind.DisableTenantMode)
                        SqlServerTenantSwitch.Run(connection, transaction, operation, dialect, tablePrefix, model);
                    else if (isCompanySwitch)
                        SqlServerCompanySwitch.Run(connection, transaction, operation, dialect, tablePrefix, model);
                    else
                    {
                        if (operation.Kind == SpoMigrationOperationKind.DropColumn)
                            RefuseKeyColumn(connection, transaction, dialect, table!, operation.Name!);
                        var shaped = TenantSwitchPlan.TenantShaped(operation, model?.TenantColumn, model?.CompanyColumn);
                        foreach (var sql in renderer.Render(shaped))
                            Execute(connection, transaction, sql);
                        foreignKeys.AddRange(renderer.RenderForeignKeys(shaped).Select(sql => (sql, operation, table!)));
                    }
                }
                catch (Exception ex) when (Map(ex, operation, table) is { } mapped)
                {
                    throw mapped;
                }
            }

            // Adding a foreign key checks every row that is there, so a row that refers to nothing fails the upgrade before the commit.
            AddForeignKeys(connection, transaction, foreignKeys);
        }
        finally
        {
            try
            {
                Execute(connection, transaction, "SET LOCK_TIMEOUT " + previous.ToString(CultureInfo.InvariantCulture));
            }
            catch (Exception ex) when (ex is SqlException or InvalidOperationException)
            {
                // The transaction or the connection is gone; there is no session setting left to put back.
            }
        }
    }

    private static bool IsCompanySwitch(SpoMigrationOperation operation) => operation.Kind is SpoMigrationOperationKind.MarkCompanyOwned
        or SpoMigrationOperationKind.UnmarkCompanyOwned or SpoMigrationOperationKind.EnableCompanyMode or SpoMigrationOperationKind.DisableCompanyMode;

    // Adds the foreign keys that wait and empties the list; a failure names the operation and the table of the key.
    private static void AddForeignKeys(SqlConnection connection, SqlTransaction transaction, List<(string Sql, SpoMigrationOperation Operation, string Table)> foreignKeys)
    {
        foreach (var (sql, operation, table) in foreignKeys)
        {
            try
            {
                Execute(connection, transaction, sql);
            }
            catch (Exception ex) when (Map(ex, operation, table) is { } mapped)
            {
                throw mapped;
            }
        }
        foreignKeys.Clear();
    }

    public static void ApplyInTransaction(SqlConnection connection, IReadOnlyList<SpoMigrationOperation> operations, SqlServerDialect dialect, string? tablePrefix,
        TimeSpan? lockTimeout = null)
    {
        using var transaction = connection.BeginTransaction();
        Apply(connection, transaction, operations, dialect, tablePrefix, lockTimeout);
        transaction.Commit();
    }

    // A foreign-key violation has its own code and names the table; any other database or naming failure is an operation failure.
    // The driver's exception is kept as the inner exception; its text never becomes part of FrankenSPO's message.
    private static SpoMigrationOperationException? Map(Exception ex, SpoMigrationOperation? operation, string? table) => ex switch
    {
        SqlException { Number: ConstraintConflict } => new SpoMigrationOperationException(
            SpoMigrationOperationFailureKind.ForeignKeysViolated, Provider, null, table, null, ex),
        // Duplicate key while a unique index is created: the rows that are there hold the same values twice.
        SqlException { Number: DuplicateKeyInIndex } when operation is { Kind: SpoMigrationOperationKind.CreateUniqueIndex } => new SpoMigrationOperationException(
            SpoMigrationOperationFailureKind.DuplicateRows, Provider, operation.Kind.ToString(), table, operation.Name, ex),
        SqlException or ArgumentException => new SpoMigrationOperationException(
            SpoMigrationOperationFailureKind.OperationFailed, Provider, operation?.Kind.ToString(), table, null, ex),
        _ => null,
    };

    // SQL Server refuses DROP COLUMN on a column of an index or a key with an error that names internals; refusing first gives a code and a reason.
    private static void RefuseKeyColumn(SqlConnection connection, SqlTransaction transaction, SqlServerDialect dialect, string table, string column)
    {
        var sql =
            "SELECT 1 FROM sys.columns c WHERE c.object_id = OBJECT_ID(@t) AND c.name = @c AND (" +
            "EXISTS (SELECT 1 FROM sys.index_columns ic WHERE ic.object_id = c.object_id AND ic.column_id = c.column_id) " +
            "OR EXISTS (SELECT 1 FROM sys.foreign_key_columns k WHERE k.parent_object_id = c.object_id AND k.parent_column_id = c.column_id) " +
            "OR EXISTS (SELECT 1 FROM sys.foreign_key_columns k WHERE k.referenced_object_id = c.object_id AND k.referenced_column_id = c.column_id))";
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.Parameters.Add(new SqlParameter("@t", System.Data.SqlDbType.NVarChar, 600) { Value = dialect.QuoteTable(table) });
        command.Parameters.Add(new SqlParameter("@c", System.Data.SqlDbType.NVarChar, 128) { Value = column });
        if (command.ExecuteScalar() is not (null or DBNull))
            throw new SpoMigrationOperationException(SpoMigrationOperationFailureKind.Refused, Provider, nameof(SpoMigrationOperationKind.DropColumn), table, column);
    }

    // Raw SQL is a trust boundary: the text is a constant of application code and every value is a parameter.
    private static void RunRawSql(SqlConnection connection, SqlTransaction transaction, SpoMigrationOperation operation)
    {
        if (!string.Equals(operation.Provider, Provider, StringComparison.OrdinalIgnoreCase))
            return;
        var sql = operation.Sql ?? string.Empty;
        var parameters = new List<SqlParameter>();
        foreach (var (name, value) in operation.Parameters)
        {
            if (!IsParameterName(name))
                throw new SpoMigrationOperationException(SpoMigrationOperationFailureKind.ValueNotRenderable, Provider, nameof(SpoMigrationOperationKind.Sql), null, name);
            // Rewrites only the placeholders the caller named; the name is a validated identifier, so the pattern is exact.
            sql = Regex.Replace(sql, "\\$" + Regex.Escape(name) + "(?![A-Za-z0-9_])", "@" + name);
            parameters.Add(new SqlParameter("@" + name, Converted(name, value)));
        }
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.Parameters.AddRange(parameters.ToArray());
        command.ExecuteNonQuery();
    }

    private static bool IsParameterName(string name)
    {
        try
        {
            _ = new SqlIdentifier(name);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    // Only values whose SQL Server form is unambiguous; dates, GUIDs and decimals depend on a column's stored format, which raw SQL does not have.
    private static object Converted(string name, object? value) => value switch
    {
        null => DBNull.Value,
        bool or int or long or double or string or byte[] => value,
        _ => throw new SpoMigrationOperationException(SpoMigrationOperationFailureKind.ValueNotRenderable, Provider, nameof(SpoMigrationOperationKind.Sql), null, name),
    };

    private static void Execute(SqlConnection connection, SqlTransaction transaction, string sql)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static object? Scalar(SqlConnection connection, SqlTransaction transaction, string sql)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return command.ExecuteScalar();
    }
}
