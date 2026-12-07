namespace Frelis.SPO.Abstractions.Schema;

/// <summary>The key of a table in a named schema, <c>schema.table</c> (D-135, card P1.F20.5).</summary>
/// <remarks>An identifier holds no dot, so the key splits in one way; each part is checked as an identifier where it is rendered.</remarks>
internal static class QualifiedName
{
    public static string Of(string? schema, string name) => schema is null ? name : schema + "." + name;

    public static string? SchemaOf(string key) => key.IndexOf('.') is var dot and > 0 ? key[..dot] : null;

    public static string Bare(string key) => key.IndexOf('.') is var dot and > 0 ? key[(dot + 1)..] : key;

    /// <summary>The key with the application table prefix in front of the table's own name (D-56).</summary>
    public static string Prefixed(string? prefix, string key) => Of(SchemaOf(key), prefix + Bare(key));
}
