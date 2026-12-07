using System.Text.RegularExpressions;
using Npgsql;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Provider.PostgreSQL.Migrations;

/// <summary>Runs the operations of migrations on PostgreSQL inside the caller's transaction (D-68, D-61, MG-06).</summary>
/// <remarks>
/// <see cref="Apply"/> is the internal seam the runner calls (MG-07): the caller owns the transaction. It sets, for the transaction only,
/// <c>lock_timeout</c> (so a migration fails with a code instead of queueing behind a long transaction), <c>standard_conforming_strings</c>
/// (so a quoted default is data, whatever the server's setting), and deferred constraints. Operations run in order; the foreign keys of
/// created tables are added after the list, or before a tenant switch, which rebuilds them; then the deferred constraints are checked
/// before the caller commits. A violation is
/// <see cref="SpoMigrationOperationFailureKind.ForeignKeysViolated"/>; any other failure is <see cref="SpoMigrationOperationFailureKind.OperationFailed"/>.
/// Raw SQL keeps the SQLite spelling of its parameters, <c>$name</c>; it is bound as Npgsql's <c>@name</c>, and only the names the
/// caller supplied are rewritten. There is no public runner and no Migrate mode yet; CreateOrCheck and CheckOnly never call this.
/// </remarks>
internal static class PostgreSqlMigrationExecutor
{
    private const string Provider = "PostgreSQL";

    // A migration waits this long for a lock, then fails with a code. The runner may choose another value (migrations.md).
    internal static readonly TimeSpan DefaultLockTimeout = TimeSpan.FromSeconds(5);

    /// <summary>Applies the operations inside <paramref name="transaction"/>; the caller commits or rolls back.</summary>
    /// <param name="connection">The connection.</param>
    /// <param name="transaction">The caller's transaction.</param>
    /// <param name="operations">The operations, in order.</param>
    /// <param name="tablePrefix">The application prefix.</param>
    /// <param name="lockTimeout">How long an operation waits for a lock.</param>
    /// <param name="tenantColumn">The tenant column of a model in tenant mode, or null: FrankenSPO's counter table is then created in
    /// the tenant shape (D-88, card P1.F10.3b-2).</param>
    /// <param name="companyColumn">The company column of a model in company mode, or null: the counter table then has it behind the
    /// tenant column (D-157 (4), card P1.F10.5b).</param>
    public static void Apply(NpgsqlConnection connection, NpgsqlTransaction transaction, IReadOnlyList<SpoMigrationOperation> operations, string? tablePrefix,
        TimeSpan? lockTimeout = null, string? tenantColumn = null, string? companyColumn = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(operations);
        var renderer = new PostgreSqlMigrationRenderer(tablePrefix);
        var milliseconds = (int)(lockTimeout ?? DefaultLockTimeout).TotalMilliseconds;
        try
        {
            Execute(connection, transaction, $"SET LOCAL lock_timeout = '{milliseconds}ms'");
            Execute(connection, transaction, "SET LOCAL standard_conforming_strings = on");
            Execute(connection, transaction, "SET CONSTRAINTS ALL DEFERRED");
        }
        catch (Exception ex) when (Map(ex, null, null) is { } mapped)
        {
            throw mapped;
        }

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
                    PostgreSqlTenantSwitch.Run(connection, transaction, operation, tablePrefix, companyColumn);
                else if (isCompanySwitch)
                    PostgreSqlCompanySwitch.Run(connection, transaction, operation, tablePrefix, tenantColumn);
                else
                {
                    if (operation.Kind == SpoMigrationOperationKind.DropColumn)
                        RefuseKeyColumn(connection, transaction, table!, operation.Name!);
                    var shaped = TenantSwitchPlan.TenantShaped(operation, tenantColumn, companyColumn);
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

        AddForeignKeys(connection, transaction, foreignKeys);
        try
        {
            // Checks every deferred constraint now, so a row that still refers to nothing fails the upgrade before the commit.
            Execute(connection, transaction, "SET CONSTRAINTS ALL IMMEDIATE");
        }
        catch (Exception ex) when (Map(ex, null, null) is { } mapped)
        {
            throw mapped;
        }
    }

    private static bool IsCompanySwitch(SpoMigrationOperation operation) => operation.Kind is SpoMigrationOperationKind.MarkCompanyOwned
        or SpoMigrationOperationKind.UnmarkCompanyOwned or SpoMigrationOperationKind.EnableCompanyMode or SpoMigrationOperationKind.DisableCompanyMode;

    // Adds the foreign keys that wait and empties the list; a failure names the operation and the table of the key.
    private static void AddForeignKeys(NpgsqlConnection connection, NpgsqlTransaction transaction, List<(string Sql, SpoMigrationOperation Operation, string Table)> foreignKeys)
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

    /// <summary>Runs the operations in a transaction of their own and commits, or rolls everything back.</summary>
    public static void ApplyInTransaction(NpgsqlConnection connection, IReadOnlyList<SpoMigrationOperation> operations, string? tablePrefix,
        TimeSpan? lockTimeout = null)
    {
        using var transaction = connection.BeginTransaction();
        Apply(connection, transaction, operations, tablePrefix, lockTimeout);
        transaction.Commit();
    }

    // A foreign-key violation has its own code and names the table; any other database or naming failure is an operation failure.
    private static SpoMigrationOperationException? Map(Exception ex, SpoMigrationOperation? operation, string? table) => ex switch
    {
        PostgresException { SqlState: "23503" } violation => new SpoMigrationOperationException(
            SpoMigrationOperationFailureKind.ForeignKeysViolated, Provider, null, violation.TableName, null, ex),
        // Unique violation while a unique index is created: the rows that are there hold the same values twice.
        PostgresException { SqlState: "23505" } when operation is { Kind: SpoMigrationOperationKind.CreateUniqueIndex } => new SpoMigrationOperationException(
            SpoMigrationOperationFailureKind.DuplicateRows, Provider, operation.Kind.ToString(), table, operation.Name, ex),
        PostgresException or NpgsqlException or ArgumentException => new SpoMigrationOperationException(
            SpoMigrationOperationFailureKind.OperationFailed, Provider, operation?.Kind.ToString(), table, null, ex),
        _ => null,
    };

    // PostgreSQL refuses DROP COLUMN on some of these with an opaque error, and drops others silently; refusing first gives a code and a reason.
    // From version 18 a NOT NULL is a row of pg_constraint (contype 'n') too; it goes with its column, so it is no reason to refuse.
    private static void RefuseKeyColumn(NpgsqlConnection connection, NpgsqlTransaction transaction, string table, string column)
    {
        const string sql = """
            SELECT 1 FROM pg_attribute a
            JOIN pg_class c ON c.oid = a.attrelid
            JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = COALESCE(@s, current_schema()) AND c.relname = @t AND a.attname = @c AND a.attnum > 0 AND NOT a.attisdropped
              AND (EXISTS (SELECT 1 FROM pg_index i WHERE i.indrelid = c.oid AND a.attnum = ANY (i.indkey::int2[]))
                OR EXISTS (SELECT 1 FROM pg_constraint k WHERE k.conrelid = c.oid AND k.contype <> 'n' AND a.attnum = ANY (k.conkey))
                OR EXISTS (SELECT 1 FROM pg_constraint k WHERE k.confrelid = c.oid AND a.attnum = ANY (k.confkey)))
            """;
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.Parameters.AddWithValue("t", QualifiedName.Bare(table));
        command.Parameters.Add(new NpgsqlParameter("s", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)QualifiedName.SchemaOf(table) ?? DBNull.Value });
        command.Parameters.AddWithValue("c", column);
        if (command.ExecuteScalar() is not null)
            throw new SpoMigrationOperationException(SpoMigrationOperationFailureKind.Refused, Provider, nameof(SpoMigrationOperationKind.DropColumn), table, column);
    }

    // Raw SQL is a trust boundary: the text is a constant of application code and every value is a parameter.
    private static void RunRawSql(NpgsqlConnection connection, NpgsqlTransaction transaction, SpoMigrationOperation operation)
    {
        if (!string.Equals(operation.Provider, Provider, StringComparison.OrdinalIgnoreCase))
            return;
        var sql = operation.Sql ?? string.Empty;
        var parameters = new List<NpgsqlParameter>();
        foreach (var (name, value) in operation.Parameters)
        {
            if (!IsParameterName(name))
                throw new SpoMigrationOperationException(SpoMigrationOperationFailureKind.ValueNotRenderable, Provider, nameof(SpoMigrationOperationKind.Sql), null, name);
            // Rewrites only the placeholders the caller named; the name is a validated identifier, so the pattern is exact.
            sql = Regex.Replace(sql, "\\$" + Regex.Escape(name) + "(?![A-Za-z0-9_])", "@" + name);
            parameters.Add(new NpgsqlParameter(name, Convert(name, value)));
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

    // Only values whose PostgreSQL form is unambiguous; dates, GUIDs and decimals depend on a column's stored format, which raw SQL does not have.
    private static object Convert(string name, object? value) => value switch
    {
        null => DBNull.Value,
        bool or int or long or double or string or byte[] => value,
        _ => throw new SpoMigrationOperationException(SpoMigrationOperationFailureKind.ValueNotRenderable, Provider, nameof(SpoMigrationOperationKind.Sql), null, name),
    };

    private static void Execute(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
