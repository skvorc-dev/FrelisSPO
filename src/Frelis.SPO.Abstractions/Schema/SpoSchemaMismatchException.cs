using Frelis.SPO.Abstractions.Resources;

namespace Frelis.SPO.Abstractions.Schema;

/// <summary>Thrown when an existing database does not match the model; nothing has been changed (SPO1004).</summary>
/// <remarks>
/// It names the table, the column and the kind of difference, and <see cref="Differences"/> lists every difference found in one
/// check, in model order (CHK-01). The first difference is also exposed as <see cref="Kind"/>, <see cref="Table"/> and
/// <see cref="Column"/>. It never contains SQL text or values.
/// </remarks>
public sealed class SpoSchemaMismatchException : Exception
{
    /// <summary>The stable error code.</summary>
    public const string ErrorCode = "SPO1004";

    /// <summary>Creates the exception for one difference.</summary>
    /// <param name="kind">The kind of difference.</param>
    /// <param name="table">The model table the difference is in.</param>
    /// <param name="column">The column, or null for a table-level difference.</param>
    public SpoSchemaMismatchException(SpoSchemaMismatchKind kind, string table, string? column = null)
        : this(new[] { new SpoSchemaDifference(kind, table, column) })
    {
    }

    /// <summary>Creates the exception for every difference of one check, in the order given.</summary>
    /// <param name="differences">The differences; at least one.</param>
    /// <exception cref="ArgumentNullException"><paramref name="differences"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="differences"/> is empty.</exception>
    public SpoSchemaMismatchException(IReadOnlyList<SpoSchemaDifference> differences)
        : this(Copy(differences))
    {
    }

    internal SpoSchemaMismatchException(IReadOnlyList<SpoSchemaDifference> differences, string guidance)
        : this(Copy(differences), guidance)
    {
    }

    internal SpoSchemaMismatchException(Exception innerException, SpoSchemaMismatchKind kind, string table)
        : this([new SpoSchemaDifference(kind, table)], innerException: innerException)
    {
    }

    private SpoSchemaMismatchException(SpoSchemaDifference[] differences, string? guidance = null, Exception? innerException = null)
        : base(AbstractionsMessages.SchemaMismatch(differences) + (guidance is null ? string.Empty : " " + guidance), innerException)
    {
        Differences = differences;
        Kind = differences[0].Kind;
        Table = differences[0].Table;
        Column = differences[0].Column;
        Index = differences[0].Index;
    }

    /// <summary>The stable error code, <see cref="ErrorCode"/>.</summary>
    public string Code => ErrorCode;

    /// <summary>Every difference found, in model order. It has at least one entry.</summary>
    public IReadOnlyList<SpoSchemaDifference> Differences { get; }

    /// <summary>The kind of the first difference.</summary>
    public SpoSchemaMismatchKind Kind { get; }

    /// <summary>The model table of the first difference.</summary>
    public string Table { get; }

    /// <summary>The column of the first difference, or null for a table-level difference.</summary>
    public string? Column { get; }

    /// <summary>The index of the first difference, or null when it is not a difference of an index.</summary>
    public string? Index { get; }

    private static SpoSchemaDifference[] Copy(IReadOnlyList<SpoSchemaDifference> differences)
    {
        ArgumentNullException.ThrowIfNull(differences);
        if (differences.Count == 0)
            throw new ArgumentException("A schema mismatch needs at least one difference.", nameof(differences));
        return [.. differences];
    }
}
