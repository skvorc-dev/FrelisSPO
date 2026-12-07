using Frelis.SPO.Abstractions.Resources;

namespace Frelis.SPO.Abstractions.Exceptions;

/// <summary>Thrown when a NOT NULL constraint was violated during a save; nothing was written and the transaction was rolled back (D-62, SPO1030).</summary>
public sealed class SpoNotNullViolationException : SpoConstraintViolationException
{
    /// <summary>The stable error code.</summary>
    public new const string ErrorCode = "SPO1030";

    internal SpoNotNullViolationException(
        Exception? innerException = null,
        string? table = null,
        string? constraint = null,
        IReadOnlyList<string>? columns = null,
        string? entity = null)
        : base(ErrorCode, AbstractionsMessages.NotNullViolation, innerException, table, constraint, columns, entity)
    {
    }

    internal override SpoConstraintViolationException With(string? entity, string? table = null) =>
        new SpoNotNullViolationException(InnerException, table ?? Table, Constraint, Columns, entity ?? Entity);
}
