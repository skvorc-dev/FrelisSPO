namespace Frelis.SPO.Abstractions.Query;

/// <summary>
/// A table or column name in a raw SQL text (D-136, card P1.F21.1): the only way to put an identifier into the text of
/// <c>SqlQuery</c>. Made by <see cref="SpoSql"/>; a name is validated, and the provider quotes it.
/// </summary>
/// <remarks>Raw SQL is a trust boundary: the text is the application's; a value is always a parameter and an identifier is always one of these.</remarks>
public readonly struct SpoSqlIdentifier
{
    internal SpoSqlIdentifier(SpoSqlIdentifierKind kind, string? name, Type? entity, string? property)
    {
        Kind = kind;
        Name = name;
        Entity = entity;
        Property = property;
    }

    internal SpoSqlIdentifierKind Kind { get; }

    internal string? Name { get; }

    internal Type? Entity { get; }

    internal string? Property { get; }
}

internal enum SpoSqlIdentifierKind
{
    /// <summary>A validated name.</summary>
    Name,

    /// <summary>The table of a model class.</summary>
    Table,

    /// <summary>The column of a property of a model class.</summary>
    Column,
}
