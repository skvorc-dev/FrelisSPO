namespace Frelis.SPO.Abstractions.Schema;

/// <summary>How a <see cref="SpoStorageType.DateTime"/> column is stored (D-52).</summary>
public enum SpoDateTimeFormat
{
    /// <summary>UTC ticks as an integer, compared as numbers in SQL. The default.</summary>
    Ticks,

    /// <summary>
    /// UTC text <c>yyyy-MM-ddTHH:mm:ss.ffffffZ</c>, always 27 characters, so text order is instant order. Saving a value that is
    /// not UTC is rejected (SPO1007), and so is one with sub-microsecond ticks (SPO1022). The base audit columns follow this format;
    /// their timestamps are cut to the microsecond before they are stored.
    /// </summary>
    TextUtc,
}
