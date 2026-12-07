namespace Frelis.SPO.Abstractions.Query;

/// <summary>Why a text filter, a JSON filter or a text sort was refused (card P1.F18.5); the reason of a <see cref="Exceptions.SpoFilterSyntaxException"/>.</summary>
/// <remarks>Experimental (D-64). New reasons may be added; code that switches over the values should have a default branch.</remarks>
public enum SpoFilterSyntaxError
{
    /// <summary>A token the grammar does not allow at this place, including a character that starts no token.</summary>
    UnexpectedToken,

    /// <summary>A text literal without its closing quote.</summary>
    UnterminatedString,

    /// <summary>A number in a form the grammar does not take (the invariant form only: digits, an optional point and exponent).</summary>
    InvalidNumber,

    /// <summary>A name that is not a member of the entity class (or of the class a reference points at).</summary>
    UnknownName,

    /// <summary>A word in the place of an operator that is not one of the grammar's operators.</summary>
    UnknownOperator,

    /// <summary>A name followed by a parenthesis: the grammar has no functions.</summary>
    FunctionCall,

    /// <summary>A path into a collection; filters and sorts over children are not part of the grammar.</summary>
    CollectionPath,

    /// <summary>A member that exists but cannot be filtered or sorted: not stored, or a field of a referenced object, which needs reference paths (card P1.F18.2).</summary>
    NotFilterable,

    /// <summary>An operator the member's type does not take, for example an order comparison of a <see cref="Guid"/> or a text match on a number.</summary>
    OperatorNotAllowed,

    /// <summary>A literal or JSON value of a form the member's type does not take.</summary>
    InvalidLiteral,

    /// <summary>A literal that does not fit the member's type or its declared precision and scale.</summary>
    LiteralOutOfRange,

    /// <summary>The input is longer than <c>SpoFilterOptions.MaxInputLength</c>.</summary>
    InputTooLong,

    /// <summary>Parentheses, <c>not</c> or JSON groups nest deeper than <c>SpoFilterOptions.MaxDepth</c>.</summary>
    TooDeep,

    /// <summary>More conditions (or sort keys) than <c>SpoFilterOptions.MaxTerms</c>.</summary>
    TooManyTerms,

    /// <summary>A literal or name longer than <c>SpoFilterOptions.MaxLiteralLength</c>.</summary>
    LiteralTooLong,

    /// <summary>An <c>in</c> list with more values than <c>SpoFilterOptions.MaxListItems</c>.</summary>
    ListTooLong,

    /// <summary>The number of <c>?</c> placeholders and the number of arguments differ.</summary>
    ArgumentCount,

    /// <summary>An argument of a type the member it is compared with does not take.</summary>
    ArgumentType,

    /// <summary>A JSON node with a context value, which <c>SpoFilterOptions.AllowContextValues</c> does not allow.</summary>
    ContextValueRefused,

    /// <summary>Text that is not well-formed JSON.</summary>
    InvalidJson,

    /// <summary>A JSON object with the same property twice.</summary>
    DuplicateMember,

    /// <summary>A JSON property the filter form does not define.</summary>
    UnknownMember,

    /// <summary>A JSON node without a property it needs, or with properties that do not belong together.</summary>
    MissingMember,

    /// <summary>The input holds no condition or sort key.</summary>
    Empty,
}
