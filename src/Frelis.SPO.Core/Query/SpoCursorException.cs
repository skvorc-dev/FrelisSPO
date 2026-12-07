using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.Query;

/// <summary>Thrown by <c>ToPageAfter</c> when a cursor is refused, or the next cursor cannot be issued (card P1.F18.4).</summary>
/// <remarks>
/// The message is one fixed text per <see cref="Failure"/> and language: it never contains the cursor, a key id, a key value, SQL text
/// or a column value, and there is no inner exception. The check runs before any SQL. SPO1282 (<see cref="SpoCursorFailure.Invalid"/>),
/// SPO1283 (<see cref="SpoCursorFailure.Expired"/>), SPO1284 (<see cref="SpoCursorFailure.NotThisQuery"/>), SPO1285 (<see cref="SpoCursorFailure.NotIssuable"/>).
/// </remarks>
public sealed class SpoCursorException : Exception
{
    /// <summary>The code of <see cref="SpoCursorFailure.Invalid"/>.</summary>
    public const string InvalidCode = "SPO1282";

    /// <summary>The code of <see cref="SpoCursorFailure.Expired"/>.</summary>
    public const string ExpiredCode = "SPO1283";

    /// <summary>The code of <see cref="SpoCursorFailure.NotThisQuery"/>.</summary>
    public const string NotThisQueryCode = "SPO1284";

    /// <summary>The code of <see cref="SpoCursorFailure.NotIssuable"/>.</summary>
    public const string NotIssuableCode = "SPO1285";

    private SpoCursorException(SpoCursorFailure failure, string code, string message) : base(message)
    {
        Failure = failure;
        Code = code;
    }

    /// <summary>Why the cursor was refused.</summary>
    public SpoCursorFailure Failure { get; }

    /// <summary>The stable error code of <see cref="Failure"/>.</summary>
    public string Code { get; }

    internal static SpoCursorException Invalid() => new(SpoCursorFailure.Invalid, InvalidCode, CoreMessages.CursorInvalid);

    internal static SpoCursorException Expired() => new(SpoCursorFailure.Expired, ExpiredCode, CoreMessages.CursorExpired);

    internal static SpoCursorException NotThisQuery() => new(SpoCursorFailure.NotThisQuery, NotThisQueryCode, CoreMessages.CursorNotThisQuery);

    // The entity id of the class whose cursor could not be issued, for the middle tier's error envelope (card P1.F26.24b); null where unknown.
    internal Guid? Entity { get; private init; }

    /// <summary>Names the class only: never a value.</summary>
    internal static SpoCursorException NotIssuable(string entity, Guid? entityId = null) =>
        new(SpoCursorFailure.NotIssuable, NotIssuableCode, CoreMessages.CursorNotIssuable(entity)) { Entity = entityId };
}
