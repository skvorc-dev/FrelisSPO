namespace Frelis.SPO.Abstractions.Schema;

/// <summary>How a <see cref="SpoStorageType.Decimal"/> column is stored on SQLite (D-67); PostgreSQL always uses <c>numeric</c>.</summary>
public enum SpoDecimalFormat
{
    /// <summary>Invariant text with the scale kept (D-44). Not comparable in SQL on SQLite. The default.</summary>
    Text,

    /// <summary>
    /// The value times 10 to the power of the declared scale as an INTEGER, so equality, order and <c>SUM</c> are exact and the
    /// column is queryable. Every decimal property needs <c>[SpoPrecision]</c> with a precision of at most 18 (D-67).
    /// </summary>
    ScaledInteger,
}
