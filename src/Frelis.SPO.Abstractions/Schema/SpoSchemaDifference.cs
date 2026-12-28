namespace Frelis.SPO.Abstractions.Schema;

/// <summary>One difference between a database and the model, as <see cref="SpoSchemaMismatchException.Differences"/> lists it.</summary>
/// <remarks>
/// It names the table, the column (or null for a table-level difference) and the kind; a difference of an
/// index names the index, and a difference of a primary or unique key names the key's columns in order, separated by <c>", "</c>
/// (P1.F9.1c). It never contains SQL text or values.
/// </remarks>
/// <param name="Kind">The kind of difference.</param>
/// <param name="Table">The model table the difference is in.</param>
/// <param name="Column">The column; for a key difference the key's columns, separated by <c>", "</c>; the key column for index collation drift. Missing-table and whole-index differences use null.</param>
public readonly record struct SpoSchemaDifference(SpoSchemaMismatchKind Kind, string Table, string? Column = null)
{
    /// <summary>The index, for <see cref="SpoSchemaMismatchKind.MissingIndex"/> and <see cref="SpoSchemaMismatchKind.IndexDiffers"/>; otherwise null.</summary>
    public string? Index { get; init; }

    /// <summary>The collation of the column backing the index key, or null for other differences.</summary>
    public string? ExpectedCollation { get; init; }

    /// <summary>The collation reported for that index key, or null when the catalog reports none.</summary>
    public string? ActualCollation { get; init; }

    /// <summary>The catalog type of an unsupported existing column, or null for other differences.</summary>
    public string? ActualType { get; init; }

    /// <summary>The type forms accepted for an unsupported existing column, or null for other differences.</summary>
    public string? AcceptedTypes { get; init; }
}
