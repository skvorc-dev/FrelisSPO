using Frelis.SPO.Abstractions.Resources;

namespace Frelis.SPO.Abstractions.Exceptions;

/// <summary>Thrown when a database constraint was violated during a save; nothing was written and the transaction was rolled back (D-62, SPO1027).</summary>
/// <remarks>
/// Base class for typed constraint exceptions. The message and properties never contain saved values or SQL text (D-32, D-40).
/// The inner exception preserves the provider's database exception.
/// </remarks>
public class SpoConstraintViolationException : Exception
{
    /// <summary>The stable error code.</summary>
    public const string ErrorCode = "SPO1027";

    /// <summary>Initializes a new instance for derived classes.</summary>
    private protected SpoConstraintViolationException(
        string code,
        string message,
        Exception? innerException,
        string? table,
        string? constraint,
        IReadOnlyList<string>? columns,
        string? entity)
        : base(message, innerException)
    {
        Code = code;
        Table = table;
        Constraint = constraint;
        Columns = columns ?? [];
        Entity = entity;
    }

    /// <summary>The stable error code.</summary>
    public string Code { get; }

    /// <summary>The table name the violation occurred on, or null when unknown.</summary>
    public string? Table { get; }

    /// <summary>The constraint or index name reported by the database, or null when unknown.</summary>
    public string? Constraint { get; }

    /// <summary>The columns involved in the violation (empty when unknown, never null).</summary>
    public IReadOnlyList<string> Columns { get; }

    /// <summary>The entity name being saved, or null when unknown.</summary>
    public string? Entity { get; }

    /// <summary>The key of the saved object whose row broke the constraint, when the save wrote its rows in a batch and found the row by running them one by one (card P1.F6.10); otherwise null. Never a value of a column.</summary>
    public Entities.SpoKeyValue? Key { get; internal set; }

    internal virtual SpoConstraintViolationException With(string? entity, string? table = null) =>
        new(ErrorCode, Message, InnerException, table ?? Table, Constraint, Columns, entity ?? Entity);

    /// <summary>The same violation with the index of the model it hit: its name and its columns (D-130). Only a unique violation has one.</summary>
    internal virtual SpoConstraintViolationException WithIndex(string index, IReadOnlyList<string> columns) => this;
}
