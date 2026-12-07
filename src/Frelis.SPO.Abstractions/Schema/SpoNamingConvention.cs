namespace Frelis.SPO.Abstractions.Schema;

/// <summary>How C# names become table and column names in the database (D-48, D-56).</summary>
public enum SpoNamingConvention
{
    /// <summary>The C# names as they are: <c>LastPlayed</c> stays <c>LastPlayed</c>.</summary>
    None,

    /// <summary>Lower <c>snake_case</c> with acronyms as one word: <c>LastPlayed</c> becomes <c>last_played</c>, <c>HTTPServer</c> becomes <c>http_server</c>.</summary>
    SnakeCase,

    /// <summary>Lower-case names without separators: <c>LastPlayed</c> becomes <c>lastplayed</c>, <c>HTTPServer</c> becomes <c>httpserver</c>, <c>Url2Fa</c> becomes <c>url2fa</c> (D-56).</summary>
    LowerCase,
}
