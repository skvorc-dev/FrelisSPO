using Frelis.SPO.Abstractions.Resources;

namespace Frelis.SPO.Abstractions.Exceptions;

/// <summary>Thrown when a unique constraint or unique index was violated during a save; nothing was written and the transaction was rolled back (D-62, SPO1028).</summary>
/// <remarks>
/// When the violated index is an index of the model (a declared <c>[SpoIndex]</c>, or the index of a one-to-one reference),
/// <see cref="SpoConstraintViolationException.Constraint"/> is its name and <see cref="SpoConstraintViolationException.Columns"/> are its columns,
/// in index order, on every provider (D-130). It never carries a value.
/// </remarks>
public sealed class SpoUniqueViolationException : SpoConstraintViolationException
{
    /// <summary>The stable error code.</summary>
    public new const string ErrorCode = "SPO1028";

    /// <summary>Maps a provider constraint error to a localized FrankenSPO exception.</summary>
    /// <param name="innerException">The original provider exception, retained for local diagnostics.</param>
    /// <param name="table">The validated table name, or null when unknown.</param>
    /// <param name="constraint">The validated constraint name, or null when unknown.</param>
    /// <param name="columns">The validated column names in constraint order, or null when unknown.</param>
    /// <param name="entity">The model entity name, or null when unknown.</param>
    public SpoUniqueViolationException(
        Exception? innerException = null,
        string? table = null,
        string? constraint = null,
        IReadOnlyList<string>? columns = null,
        string? entity = null)
        : base(ErrorCode, AbstractionsMessages.UniqueViolation, innerException, table, constraint, columns, entity)
    {
    }

    internal override SpoConstraintViolationException With(string? entity, string? table = null) =>
        new SpoUniqueViolationException(InnerException, table ?? Table, Constraint, Columns, entity ?? Entity);

    internal override SpoConstraintViolationException WithIndex(string index, IReadOnlyList<string> columns) =>
        new SpoUniqueViolationException(InnerException, Table, index, columns, Entity);
}
