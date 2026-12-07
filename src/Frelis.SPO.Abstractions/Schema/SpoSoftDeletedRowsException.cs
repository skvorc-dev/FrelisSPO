using Frelis.SPO.Abstractions.Resources;

namespace Frelis.SPO.Abstractions.Schema;

/// <summary>
/// Soft delete is switched off for a file table that still holds soft-deleted rows (D-90, card P1.F5d.1a): the column that says which
/// rows are deleted would go, and they would come back as live rows. Raised by the schema check and by a migration run; nothing is changed.
/// </summary>
/// <remarks>Experimental (D-64). The application purges the deleted rows first, then runs again.</remarks>
public sealed class SpoSoftDeletedRowsException : Exception
{
    /// <summary>The stable error code.</summary>
    public const string ErrorCode = "SPO1600";

    /// <summary>Creates the exception.</summary>
    /// <param name="table">The file table.</param>
    /// <param name="column">The soft-delete column the change would remove.</param>
    /// <param name="count">How many rows are soft-deleted.</param>
    public SpoSoftDeletedRowsException(string table, string column, long count)
        : base(AbstractionsMessages.SoftDeletedRows(table, column, count))
    {
        Table = table;
        Column = column;
        Count = count;
    }

    /// <summary>The stable error code, <see cref="ErrorCode"/>.</summary>
    public string Code => ErrorCode;

    /// <summary>The file table.</summary>
    public string Table { get; }

    /// <summary>The soft-delete column the change would remove.</summary>
    public string Column { get; }

    /// <summary>How many rows of the table are soft-deleted.</summary>
    public long Count { get; }
}
