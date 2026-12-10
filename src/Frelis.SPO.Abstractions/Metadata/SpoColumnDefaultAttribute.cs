namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>Declares a database default for a stored scalar field, as one SQL expression per provider.</summary>
/// <remarks>
/// Declare only trusted application code. The provider emits the expression in DDL. Never use user input to build it.
/// Experimental (D-64).
/// </remarks>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = false)]
public sealed class SpoColumnDefaultAttribute : Attribute
{
    /// <summary>The default expression for SQLite, or null when the model does not target it.</summary>
    public string? Sqlite { get; set; }

    /// <summary>The default expression for PostgreSQL, or null when the model does not target it.</summary>
    public string? PostgreSql { get; set; }

    /// <summary>The default expression for SQL Server, or null when the model does not target it.</summary>
    public string? SqlServer { get; set; }
}
