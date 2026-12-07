using System.Globalization;
using Frelis.SPO.Abstractions.Migrations;

namespace Frelis.SPO.Provider.PostgreSQL.Migrations;

/// <summary>The PostgreSQL script of migration operations: what <see cref="PostgreSqlMigrationExecutor"/> runs, as text (P1.F9.4b).</summary>
internal static class PostgreSqlMigrationScript
{
    public static IReadOnlyList<string> Render(IReadOnlyList<SpoMigrationOperation> operations, string? tablePrefix)
    {
        ArgumentNullException.ThrowIfNull(operations);
        var renderer = new PostgreSqlMigrationRenderer(tablePrefix);
        var milliseconds = ((int)PostgreSqlMigrationExecutor.DefaultLockTimeout.TotalMilliseconds).ToString(CultureInfo.InvariantCulture);
        var lines = new List<string>
        {
            "BEGIN",
            $"SET LOCAL lock_timeout = '{milliseconds}ms'",
            "SET LOCAL standard_conforming_strings = on",
            "SET CONSTRAINTS ALL DEFERRED",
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
        lines.Add("SET CONSTRAINTS ALL IMMEDIATE");
        lines.Add("COMMIT");
        return lines;
    }
}
