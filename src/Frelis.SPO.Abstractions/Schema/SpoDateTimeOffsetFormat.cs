namespace Frelis.SPO.Abstractions.Schema;

/// <summary>How a <see cref="SpoStorageType.DateTimeOffset"/> column is stored (D-50).</summary>
public enum SpoDateTimeOffsetFormat
{
    /// <summary>The round-trip text of D-44 that keeps the offset. Not comparable in SQL, so not usable in Where or OrderBy (D-46). The default.</summary>
    TextRoundTrip,

    /// <summary>
    /// UTC text <c>yyyy-MM-ddTHH:mm:ss.ffffffZ</c>, always 27 characters, so text order is instant order. Saving a value with a
    /// non-zero offset or sub-microsecond ticks is rejected; a value read back has offset zero.
    /// </summary>
    TextUtc,
}
