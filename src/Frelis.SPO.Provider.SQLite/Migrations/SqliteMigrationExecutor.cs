using System.Globalization;
using Microsoft.Data.Sqlite;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Provider.SQLite.Migrations;

/// <summary>Runs the operations of migrations on SQLite inside the caller's transaction (D-68, MG-05).</summary>
/// <remarks>
/// <see cref="Apply"/> is the internal seam the runner calls (MG-07): the caller owns the transaction, so all pending migrations can
/// share one. It checks <c>sqlite_version()</c>, sets <c>defer_foreign_keys</c>, runs each operation, and ends with
/// <c>foreign_key_check</c>. Any failure throws <see cref="SpoMigrationOperationException"/>; the caller rolls back.
/// There is no public runner and no Migrate mode yet; CreateOrCheck and CheckOnly never call this.
/// </remarks>
internal static class SqliteMigrationExecutor
{
    private const string Provider = "SQLite";

    /// <summary>DROP COLUMN needs 3.35 (RENAME COLUMN 3.25).</summary>
    internal static readonly Version MinimumVersion = new(3, 35, 0);

    /// <param name="tenantColumn">The tenant column of a model in tenant mode, or null. FrankenSPO's own counter table is then created with
    /// it (D-88, card P1.F10.3b-1): a model that switched before it numbered anything gets the table in the tenant shape.</param>
    /// <param name="companyColumn">The company column of a model in company mode, or null: the counter table then has it behind the
    /// tenant column (D-157 (4), card P1.F10.5b).</param>
    /// <param name="afterStatement">The runner's test seam (card P1.F9.10): called after each statement an operation renders to, and after
    /// each raw SQL or mode switch operation; null in an application.</param>
    public static void Apply(SqliteConnection connection, SqliteTransaction transaction, IReadOnlyList<SpoMigrationOperation> operations, string? tablePrefix,
        Version? minimumVersion = null, string? tenantColumn = null, string? companyColumn = null, Action? afterStatement = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(operations);
        CheckVersion(connection, transaction, minimumVersion ?? MinimumVersion);
        // A tenant switch rebuilds tables, which SQLite allows only with foreign-key enforcement off; that can be set only outside a
        // transaction, so the caller must have done it (ForeignKeysOff). The foreign_key_check at the end still decides.
        if (NeedsForeignKeysOff(operations) && System.Convert.ToInt64(Scalar(connection, transaction, "PRAGMA foreign_keys"), CultureInfo.InvariantCulture) != 0)
            throw new InvalidOperationException("A table rebuild needs foreign-key enforcement off before the migration transaction begins.");
        // Rows may be orphaned and repaired inside the migration; the check below decides at the end.
        Execute(connection, transaction, "PRAGMA defer_foreign_keys = ON");

        var renderer = new SqliteMigrationRenderer(tablePrefix);
        RegisterCollations(connection, operations);
        foreach (var operation in operations)
        {
            try
            {
                if (operation.Kind == SpoMigrationOperationKind.Sql)
                {
                    RunRawSql(connection, transaction, operation);
                    afterStatement?.Invoke();
                }
                else if (operation.Kind is SpoMigrationOperationKind.EnableTenantMode or SpoMigrationOperationKind.DisableTenantMode)
                {
                    SqliteTenantSwitch.Run(connection, transaction, operation, tablePrefix, companyColumn);
                    afterStatement?.Invoke();
                }
                else if (operation.Kind == SpoMigrationOperationKind.ChangeGeneratedKey)
                {
                    SqliteGeneratedKeyMigration.Run(connection, transaction, operation, renderer.Table(operation.Table));
                    afterStatement?.Invoke();
                }
                else if (IsDefaultRebuild(operation))
                {
                    SqliteDefaultMigration.Run(connection, transaction, operation, renderer.Table(operation.Table));
                    afterStatement?.Invoke();
                }
                else if (IsCompanySwitch(operation))
                {
                    SqliteCompanySwitch.Run(connection, transaction, operation, tablePrefix, tenantColumn);
                    afterStatement?.Invoke();
                }
                else
                {
                    if (operation.Kind == SpoMigrationOperationKind.DropColumn)
                        RefuseKeyColumn(connection, transaction, renderer.Table(operation.Table), operation.Name!);
                    // D-87: a database that never had a sequential property has no counter table, and so no counters to delete.
                    if (operation.Kind == SpoMigrationOperationKind.ResetSequence && !TableExists(connection, transaction, renderer.Table(operation.Table)))
                        continue;
                    foreach (var sql in renderer.Render(TenantSwitchPlan.TenantShaped(operation, tenantColumn, companyColumn)))
                    {
                        Execute(connection, transaction, sql);
                        afterStatement?.Invoke();
                    }
                }
            }
            catch (SqliteException ex) when (operation.Kind == SpoMigrationOperationKind.CreateUniqueIndex && ex.SqliteErrorCode == ConstraintError)
            {
                // The rows that are there hold the same values twice; the index is named, never a value.
                throw new SpoMigrationOperationException(SpoMigrationOperationFailureKind.DuplicateRows, Provider, operation.Kind.ToString(),
                    renderer.Table(operation.Table), operation.Name, ex);
            }
            catch (SqliteException ex)
            {
                throw new SpoMigrationOperationException(SpoMigrationOperationFailureKind.OperationFailed, Provider, operation.Kind.ToString(),
                    operation.Kind == SpoMigrationOperationKind.Sql ? null : renderer.Table(operation.Table), null, ex);
            }
            catch (ArgumentException ex)
            {
                // A name that is not a valid identifier; registration checks names, so this only guards a hand-built list.
                throw new SpoMigrationOperationException(SpoMigrationOperationFailureKind.OperationFailed, Provider, operation.Kind.ToString(),
                    operation.Kind == SpoMigrationOperationKind.Sql ? null : renderer.Table(operation.Table), null, ex);
            }
        }

        CheckForeignKeys(connection, transaction);
    }

    /// <summary>Whether the operations rebuild tables, so foreign-key enforcement must be off for their transaction (a tenant switch, D-88, or a company switch, D-159).</summary>
    public static bool NeedsForeignKeysOff(IEnumerable<SpoMigrationOperation> operations) =>
        operations.Any(static o => o.Kind is SpoMigrationOperationKind.EnableTenantMode or SpoMigrationOperationKind.DisableTenantMode
            or SpoMigrationOperationKind.ChangeGeneratedKey || IsCompanySwitch(o) || IsDefaultRebuild(o));

    internal static bool IsDefaultRebuild(SpoMigrationOperation operation) => operation.Kind == SpoMigrationOperationKind.ChangeColumnDefault
        || operation.Kind == SpoMigrationOperationKind.AddColumn && operation.Column?.ColumnDefault is not null;

    // D-159: a company switch rebuilds tables as a tenant switch does.
    private static bool IsCompanySwitch(SpoMigrationOperation operation) => operation.Kind is SpoMigrationOperationKind.MarkCompanyOwned
        or SpoMigrationOperationKind.UnmarkCompanyOwned or SpoMigrationOperationKind.EnableCompanyMode or SpoMigrationOperationKind.DisableCompanyMode;

    /// <summary>
    /// Turns foreign-key enforcement off before a transaction whose operations rebuild tables, and back to what it was when disposed.
    /// Returns null when nothing needs it. Call it outside any transaction: SQLite ignores the setting inside one.
    /// </summary>
    public static IDisposable? ForeignKeysOff(SqliteConnection connection, bool needed)
    {
        if (!needed || System.Convert.ToInt64(Scalar(connection, null, "PRAGMA foreign_keys"), CultureInfo.InvariantCulture) == 0)
            return null;
        Execute(connection, null, "PRAGMA foreign_keys = OFF");
        return new Restore(connection);
    }

    private sealed class Restore(SqliteConnection connection) : IDisposable
    {
        public void Dispose() => Execute(connection, null, "PRAGMA foreign_keys = ON");
    }

    /// <summary>Runs the operations in a transaction of their own and commits, or rolls everything back.</summary>
    public static void ApplyInTransaction(SqliteConnection connection, IReadOnlyList<SpoMigrationOperation> operations, string? tablePrefix,
        Version? minimumVersion = null)
    {
        using var keys = ForeignKeysOff(connection, NeedsForeignKeysOff(operations));
        using var transaction = connection.BeginTransaction();
        Apply(connection, transaction, operations, tablePrefix, minimumVersion);
        transaction.Commit();
    }

    // D-154: a migration may name a collation the current model no longer declares, so the connection learns every collation the
    // operations name before any of them runs. One this process cannot provide (an unknown culture, invariant globalization) is refused.
    private static void RegisterCollations(SqliteConnection connection, IReadOnlyList<SpoMigrationOperation> operations)
    {
        foreach (var operation in operations)
        {
            foreach (var column in operation.Column is { } single ? operation.Columns.Append(single) : operation.Columns)
            {
                if (column.Collation is not { } name)
                    continue;
                var collation = Frelis.SPO.Core.Text.TextCollation.TryResolve(name, column.CollationIgnoresCase, Frelis.SPO.Core.Text.TextCollation.InvariantGlobalization)
                    ?? throw new SpoMigrationOperationException(SpoMigrationOperationFailureKind.Refused, "SQLite", operation.Kind.ToString(), operation.Table, column.Name);
                connection.CreateCollation(collation.SqlName, collation.Comparison);
            }
        }
    }

    /// <summary>SQLITE_CONSTRAINT: creating a unique index over rows that hold the same values twice.</summary>
    private const int ConstraintError = 19;

    internal static bool TableExists(SqliteConnection connection, SqliteTransaction transaction, string table)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = $t";
        command.Parameters.AddWithValue("$t", table);
        return command.ExecuteScalar() is not null;
    }

    internal static void CheckVersion(SqliteConnection connection, SqliteTransaction transaction, Version minimum)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT sqlite_version()";
        var text = (string)command.ExecuteScalar()!;
        if (!Version.TryParse(text, out var version) || version < minimum)
            throw new SpoMigrationOperationException(SpoMigrationOperationFailureKind.EngineTooOld, Provider, text, minimum.ToString(3));
    }

    // SQLite refuses DROP COLUMN on these with an opaque error; refusing first gives a code and a reason (migrations.md).
    internal static IReadOnlyList<string> KeyColumnQueries { get; } =
    [
        "SELECT 1 FROM pragma_table_info($t) WHERE lower(name) = lower($c) AND pk > 0",
        "SELECT 1 FROM pragma_index_list($t) AS il, pragma_index_info(il.name) AS ii WHERE lower(ii.name) = lower($c)",
        "SELECT 1 FROM pragma_foreign_key_list($t) WHERE lower(\"from\") = lower($c)",
    ];

    private static void RefuseKeyColumn(SqliteConnection connection, SqliteTransaction transaction, string table, string column)
    {
        foreach (var sql in KeyColumnQueries)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = sql;
            command.Parameters.AddWithValue("$t", table);
            command.Parameters.AddWithValue("$c", column);
            if (command.ExecuteScalar() is not null)
                throw new SpoMigrationOperationException(SpoMigrationOperationFailureKind.Refused, Provider, nameof(SpoMigrationOperationKind.DropColumn), table, column);
        }
    }

    // Raw SQL is a trust boundary: the text is a constant of application code and every value is a parameter named $name.
    private static void RunRawSql(SqliteConnection connection, SqliteTransaction transaction, SpoMigrationOperation operation)
    {
        if (!string.Equals(operation.Provider, Provider, StringComparison.OrdinalIgnoreCase))
            return;
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = operation.Sql;
        foreach (var (name, value) in operation.Parameters)
        {
            if (!IsParameterName(name))
                throw new SpoMigrationOperationException(SpoMigrationOperationFailureKind.ValueNotRenderable, Provider, nameof(SpoMigrationOperationKind.Sql), null, name);
            command.Parameters.Add(new SqliteParameter("$" + name, Convert(name, value)));
        }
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

    // Only values whose SQLite form is unambiguous; dates, GUIDs and decimals depend on a column's stored format, which raw SQL does not have.
    private static object Convert(string name, object? value) => value switch
    {
        null => DBNull.Value,
        bool b => b ? 1L : 0L,
        int i => (long)i,
        long or double or string or byte[] => value,
        _ => throw new SpoMigrationOperationException(SpoMigrationOperationFailureKind.ValueNotRenderable, Provider, nameof(SpoMigrationOperationKind.Sql), null, name),
    };

    private static void CheckForeignKeys(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "PRAGMA foreign_key_check";
        using var reader = command.ExecuteReader();
        if (reader.Read())
            throw new SpoMigrationOperationException(SpoMigrationOperationFailureKind.ForeignKeysViolated, Provider, null, reader.GetString(0));
    }

    private static object? Scalar(SqliteConnection connection, SqliteTransaction? transaction, string sql)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    private static void Execute(SqliteConnection connection, SqliteTransaction? transaction, string sql)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
