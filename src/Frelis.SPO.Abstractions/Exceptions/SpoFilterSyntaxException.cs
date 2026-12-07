using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Resources;

namespace Frelis.SPO.Abstractions.Exceptions;

/// <summary>
/// Thrown when a text filter (<c>SpoFilter.Parse</c>), a JSON filter (<c>SpoFilter.FromJson</c>) or a text sort (<c>OrderBy(string)</c>)
/// is refused while it is read (card P1.F18.5, SPO1230): a syntax error, an unknown or unusable name, a literal of the wrong form, a
/// parser limit or an argument that does not fit.
/// </summary>
/// <remarks>
/// The message gives the position, the token kind and the reason, never the input text or SQL (D-32): the input may come from a user or
/// another system. Nothing was queried. A filter that reads well but that the provider cannot compare exactly fails later, when it is
/// rendered, with the same SPO1013 a lambda gets.
/// </remarks>
public sealed class SpoFilterSyntaxException : Exception
{
    /// <summary>The stable error code.</summary>
    public const string ErrorCode = "SPO1230";

    internal SpoFilterSyntaxException(int position, SpoFilterTokenKind tokenKind, SpoFilterSyntaxError reason)
        : base(AbstractionsMessages.FilterSyntax(position, tokenKind, reason))
    {
        Position = position;
        TokenKind = tokenKind;
        Reason = reason;
    }

    /// <summary>The stable error code, <see cref="ErrorCode"/>.</summary>
    public string Code => ErrorCode;

    /// <summary>
    /// Where the reader stopped: a zero-based offset in characters for a text filter or sort, in UTF-8 bytes for JSON. For a limit it is
    /// the place where the limit was crossed, so the input after it was not read.
    /// </summary>
    public int Position { get; }

    /// <summary>The kind of token at <see cref="Position"/>.</summary>
    public SpoFilterTokenKind TokenKind { get; }

    /// <summary>Why the input was refused.</summary>
    public SpoFilterSyntaxError Reason { get; }
}
