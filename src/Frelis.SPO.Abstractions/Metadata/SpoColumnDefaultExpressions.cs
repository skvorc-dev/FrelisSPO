namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>The trusted provider-specific expressions of a field declared with <see cref="SpoColumnDefaultAttribute"/>.</summary>
/// <remarks>Each expression is validated when the model binds to its provider. Experimental (D-64).</remarks>
/// <param name="sqlite">The SQLite default expression, or null.</param>
/// <param name="postgreSql">The PostgreSQL default expression, or null.</param>
/// <param name="sqlServer">The SQL Server default expression, or null.</param>
public sealed class SpoColumnDefaultExpressions(string? sqlite, string? postgreSql, string? sqlServer)
{
    /// <summary>The SQLite expression, if declared.</summary>
    public string? Sqlite { get; } = sqlite;

    /// <summary>The PostgreSQL expression, if declared.</summary>
    public string? PostgreSql { get; } = postgreSql;

    /// <summary>The SQL Server expression, if declared.</summary>
    public string? SqlServer { get; } = sqlServer;

    internal string? ForProvider(string provider) => provider switch
    {
        "SQLite" => Sqlite,
        "PostgreSQL" => PostgreSql,
        "SQL Server" => SqlServer,
        _ => null,
    };
}
