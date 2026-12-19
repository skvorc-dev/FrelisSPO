namespace Frelis.SPO.Abstractions.Migrations;

/// <summary>The forward migration SQL for the state of a database at the time the script was generated.</summary>
/// <remarks>Experimental (D-64). Regenerate after another administrator migrates or changes the schema.</remarks>
public sealed class SpoMigrationScript
{
    internal SpoMigrationScript(string sql) => Sql = sql;

    /// <summary>The SQL to review and run, or an empty string when the database has no pending work.</summary>
    public string Sql { get; }

    /// <summary>Whether the database had no pending work.</summary>
    public bool IsEmpty => Sql.Length == 0;
}
