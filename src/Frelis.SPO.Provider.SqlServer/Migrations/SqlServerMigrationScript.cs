using System.Globalization;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Provider.SqlServer.Sql;

namespace Frelis.SPO.Provider.SqlServer.Migrations;

/// <summary>The SQL Server script of migration operations: what <see cref="SqlServerMigrationExecutor"/> runs, as text (P1.F9.4b).</summary>
internal static class SqlServerMigrationScript
{
    public static IReadOnlyList<string> Render(IReadOnlyList<SpoMigrationOperation> operations, SqlServerDialect dialect, string? tablePrefix)
    {
        ArgumentNullException.ThrowIfNull(operations);
        ArgumentNullException.ThrowIfNull(dialect);
        var renderer = new SqlServerMigrationRenderer(dialect, tablePrefix);
        var milliseconds = ((int)SqlServerMigrationExecutor.DefaultLockTimeout.TotalMilliseconds).ToString(CultureInfo.InvariantCulture);
        var lines = new List<string>
        {
            "SET XACT_ABORT ON",
            "BEGIN TRANSACTION",
            "SET LOCK_TIMEOUT " + milliseconds,
        };
        var foreignKeys = new List<string>();
        foreach (var operation in operations)
        {
            // As the executor does: the foreign keys that wait are added before a tenant or company switch, which rebuilds them (card P1.F10.5b, P1.F10.5c-2).
            if (operation.Kind is SpoMigrationOperationKind.EnableTenantMode or SpoMigrationOperationKind.DisableTenantMode
                or SpoMigrationOperationKind.MarkCompanyOwned or SpoMigrationOperationKind.UnmarkCompanyOwned
                or SpoMigrationOperationKind.EnableCompanyMode or SpoMigrationOperationKind.DisableCompanyMode)
            {
                lines.AddRange(foreignKeys);
                foreignKeys.Clear();
            }
            if (operation.Kind == SpoMigrationOperationKind.DropColumn)
                lines.Add("-- Check: the column is in no primary key, index or foreign key, or the executor refuses the drop.");
            lines.AddRange(renderer.Render(operation));
            foreignKeys.AddRange(renderer.RenderForeignKeys(operation));
        }
        lines.AddRange(foreignKeys);
        lines.Add("COMMIT TRANSACTION");
        return lines;
    }
}
