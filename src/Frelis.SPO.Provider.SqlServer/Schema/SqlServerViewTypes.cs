namespace Frelis.SPO.Provider.SqlServer.Schema;

/// <summary>Compares the type SQL Server reports for a view column with the type the model gives it (card P1.F19.5b follow-up).</summary>
/// <remarks>
/// Lengths, precisions and scales are not compared: an expression column has none of the table column's. An integer column may read as another
/// integer type, because an aggregate widens (<c>COUNT_BIG</c> is <c>bigint</c>). Any other kind of type is a difference, so a sum of
/// <c>float</c> never passes for an integer and a <c>decimal</c> never for an integer where a fraction could hide.
/// </remarks>
internal static class SqlServerViewTypes
{
    /// <summary>True when <paramref name="actual"/> (the name from <c>sys.types</c>) is the kind of <paramref name="expected"/> (a column type of the dialect, such as <c>nvarchar(max)</c>).</summary>
    public static bool Matches(string actual, string expected)
    {
        var (a, e) = (Kind(actual), Kind(expected));
        return a == e || (IsInteger(e) && IsInteger(a));
    }

    private static bool IsInteger(string kind) => kind is "tinyint" or "smallint" or "int" or "bigint";

    private static string Kind(string type)
    {
        var paren = type.IndexOf('(');
        var core = (paren >= 0 ? type[..paren] : type).Trim().ToLowerInvariant();
        return core switch
        {
            "nvarchar" or "varchar" or "nchar" or "char" or "ntext" or "text" or "sysname" => "text",
            "varbinary" or "binary" or "image" => "binary",
            "decimal" or "numeric" => "decimal",
            _ => core,
        };
    }
}
