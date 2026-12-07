using Frelis.SPO.Abstractions.Resources;

namespace Frelis.SPO.Abstractions.Exceptions;

/// <summary>Thrown when a foreign key constraint was violated during a save; nothing was written and the transaction was rolled back (D-62, SPO1029).</summary>
public sealed class SpoForeignKeyViolationException : SpoConstraintViolationException
{
    /// <summary>The stable error code.</summary>
    public new const string ErrorCode = "SPO1029";

    internal SpoForeignKeyViolationException(
        Exception? innerException = null,
        string? table = null,
        string? constraint = null,
        IReadOnlyList<string>? columns = null,
        string? entity = null)
        : base(ErrorCode, AbstractionsMessages.ForeignKeyViolation, innerException, table, constraint, columns, entity)
    {
    }

    // P1.F10.2: the name of the model's foreign key, for a database that does not report it (SQLite).
    internal SpoForeignKeyViolationException WithConstraint(string constraint) =>
        new(InnerException, Table, constraint, Columns, Entity);

    internal override SpoConstraintViolationException With(string? entity, string? table = null) =>
        new SpoForeignKeyViolationException(InnerException, table ?? Table, Constraint, Columns, entity ?? Entity);
}
