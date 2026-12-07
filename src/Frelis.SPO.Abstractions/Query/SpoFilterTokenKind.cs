namespace Frelis.SPO.Abstractions.Query;

/// <summary>The kind of input token a <see cref="Exceptions.SpoFilterSyntaxException"/> points at (card P1.F18.5).</summary>
/// <remarks>The kind is reported instead of the token's text, so an error never echoes the input (D-32). Experimental (D-64).</remarks>
public enum SpoFilterTokenKind
{
    /// <summary>The end of the input.</summary>
    End,

    /// <summary>A member name or a dotted member path, such as <c>Customer.Id</c>.</summary>
    Name,

    /// <summary>A word of the grammar, such as <c>and</c>, <c>eq</c>, <c>contains</c>, <c>null</c> or <c>desc</c>.</summary>
    Keyword,

    /// <summary>A text literal in single quotes.</summary>
    String,

    /// <summary>A number literal.</summary>
    Number,

    /// <summary>A <c>?</c> placeholder for an argument.</summary>
    Placeholder,

    /// <summary>An opening parenthesis.</summary>
    OpenParenthesis,

    /// <summary>A closing parenthesis.</summary>
    CloseParenthesis,

    /// <summary>A comma.</summary>
    Comma,

    /// <summary>A character that starts no token of the grammar, such as <c>;</c>, <c>"</c> or <c>*</c>.</summary>
    Character,

    /// <summary>A property name of the JSON form.</summary>
    JsonPropertyName,

    /// <summary>A value of the JSON form: a string, a number, <c>true</c>, <c>false</c> or <c>null</c>.</summary>
    JsonValue,

    /// <summary>The start or end of a JSON object or array.</summary>
    JsonStructure,
}
