using Frelis.SPO.Abstractions.Migrations;

namespace Frelis.SPO.Provider.SQLite.Migrations;

/// <summary>The SQLite script of migration operations: what <see cref="SqliteMigrationExecutor"/> runs, as text (P1.F9.4b).</summary>
internal static class SqliteMigrationScript
{
    public static IReadOnlyList<string> Render(IReadOnlyList<SpoMigrationOperation> operations, string? tablePrefix)
    {
        ArgumentNullException.ThrowIfNull(operations);
        var renderer = new SqliteMigrationRenderer(tablePrefix);
        var lines = new List<string>
        {
            "-- Needs SQLite " + SqliteMigrationExecutor.MinimumVersion.ToString(3) + " or later (SELECT sqlite_version()).",
            "BEGIN",
            "PRAGMA defer_foreign_keys = ON",
        };
        foreach (var operation in operations)
        {
            if (operation.Kind == SpoMigrationOperationKind.DropColumn)
                lines.Add("-- Check: the column is in no primary key, index or foreign key, or SQLite refuses the drop.");
            lines.AddRange(renderer.Render(operation));
        }
        lines.Add("-- Check: PRAGMA foreign_key_check returns no row before the commit.");
        lines.Add("COMMIT");
        return lines;
    }
}
