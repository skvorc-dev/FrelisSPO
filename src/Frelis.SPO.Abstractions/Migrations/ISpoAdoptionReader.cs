namespace Frelis.SPO.Abstractions.Migrations;

/// <summary>Reads the foreign version of a database that an interim migrator created, inside FrankenSPO's transaction (D-68, MG-12).</summary>
/// <remarks>
/// A documented trust boundary like raw SQL (security.md): the text must be a constant of application code, never built from input. It can
/// only read; FrankenSPO never changes the foreign table. Experimental (D-64).
/// </remarks>
public interface ISpoAdoptionReader
{
    /// <summary>Runs a query and returns the first column of the first row as text.</summary>
    /// <param name="sql">A constant SELECT, for example <c>SELECT "version" FROM "schema_version"</c>.</param>
    /// <returns>The value as text, or null when there is no row or the value is NULL.</returns>
    string? ReadText(string sql);
}
