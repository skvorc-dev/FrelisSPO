using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.Query;

/// <summary>Thrown when <c>ToPage</c> or <c>ToPageAfter</c> is called on a query without a sort order (card P1.F18.3).</summary>
/// <remarks>The message never contains SQL text or values. A page size or number outside its range is an <see cref="ArgumentOutOfRangeException"/> instead.</remarks>
public sealed class SpoPagingException : Exception
{
    /// <summary>The same code in every language.</summary>
    public const string ErrorCode = "SPO1280";

    private SpoPagingException(string message) : base(message) { }

    /// <summary>The stable error code, <see cref="ErrorCode"/>.</summary>
    public string Code => ErrorCode;

    internal static SpoPagingException NeedsOrder() => new(CoreMessages.PagingNeedsOrder);

    /// <summary><c>ToPageAfter</c> (card P1.F18.4) on a query without a sort order: a cursor means "after this row of the order".</summary>
    internal static SpoPagingException NeedsOrderAfter() => new(CoreMessages.PagingAfterNeedsOrder);
}
