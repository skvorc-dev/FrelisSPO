namespace Frelis.SPO.Core.Query;

/// <summary>The limits and switches of the text filter, JSON filter and text sort readers (card P1.F18.5).</summary>
/// <remarks>
/// Every limit is enforced while the input is read, not after: the reader stops at the place the limit is crossed and throws
/// <see cref="Abstractions.Exceptions.SpoFilterSyntaxException"/> (SPO1230). The defaults suit input from a user interface or an API;
/// raise them only for input the application itself writes. Experimental (D-64).
/// </remarks>
public sealed class SpoFilterOptions
{
    /// <summary>The defaults: 4096 characters (bytes for JSON), depth 16, 100 terms, 1024 characters per literal, 1000 list values, no context values.</summary>
    public static SpoFilterOptions Default { get; } = new();

    /// <summary>The longest input: characters for a text filter or sort, UTF-8 bytes for JSON. Default 4096.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is less than 1.</exception>
    public int MaxInputLength
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            field = value;
        }
    } = 4096;

    /// <summary>How deep parentheses, <c>not</c> and JSON groups may nest. Default 16.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is less than 1.</exception>
    public int MaxDepth
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            field = value;
        }
    } = 16;

    /// <summary>The most conditions in a filter, or keys in a sort. Default 100.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is less than 1.</exception>
    public int MaxTerms
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            field = value;
        }
    } = 100;

    /// <summary>The longest literal or name: characters for text, UTF-8 bytes of the raw token for JSON. Default 1024.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is less than 1.</exception>
    public int MaxLiteralLength
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            field = value;
        }
    } = 1024;

    /// <summary>The most values in one <c>in</c> list. Default 1000, below the parameter limit of every provider.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is less than 1.</exception>
    public int MaxListItems
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            field = value;
        }
    } = 1000;

    /// <summary>
    /// Whether a JSON filter may hold context values (<c>"context": "UserId"</c>, D-164). Default false: a filter from a client or another
    /// system must not choose whose context it reads, so a context node is refused with
    /// <see cref="Abstractions.Query.SpoFilterSyntaxError.ContextValueRefused"/>. Set it only for filters the application stored itself.
    /// </summary>
    public bool AllowContextValues { get; init; }

    /// <summary>
    /// Refuses <c>"op": "in"</c> with an empty list, which a saved filter may hold. Set for security rule criteria: under <c>not</c> such a
    /// list is true for every row, and a stored rule that was never readable must not start to grant rows.
    /// </summary>
    internal bool RefuseEmptyLists { get; init; }

    /// <summary>
    /// The classes a subtype condition of a text or JSON filter may name (card P1.F18.25): <c>is(CreditNote, Reason eq 'a')</c>,
    /// <c>{ "is": "CreditNote", "filter": { … } }</c>. Default null: no class, so every subtype condition is refused.
    /// </summary>
    /// <remarks>
    /// A name is the model's name of the class, its full name (<c>Billing.CreditNote</c>, nested classes with a dot), or its class name alone
    /// when exactly one listed class at or below the filter's class has it. Only the filter's class and the classes below it count; a listed
    /// class elsewhere is not found. The list is an allow list for input from outside: a filter can only probe a class that is listed here.
    /// The model checks the class again when the filter is used: it must be a class of the model in the filter's hierarchy (SPO1189).
    /// </remarks>
    public IReadOnlyCollection<Type>? Subtypes { get; init; }
}
