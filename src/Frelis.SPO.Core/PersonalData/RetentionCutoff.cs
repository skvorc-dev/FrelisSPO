using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Core.PersonalData;

/// <summary>
/// Calendar-clamped cut-off arithmetic for retention search and erase (D-94, D-61, card P1.F17.5).
/// Always produces typed SQL parameter values in each column's stored form.
/// </summary>
internal static class RetentionCutoff
{
    /// <summary>
    /// Computes <paramref name="todayUtc"/> minus <paramref name="period"/> with calendar clamping
    /// (31 March minus 1 month = 28/29 February; 29 February minus 1 year = 28 February).
    /// </summary>
    internal static DateOnly ComputeCutoffDate(DateOnly todayUtc, SpoRetentionPeriod period)
    {
        ArgumentNullException.ThrowIfNull(period);
        return period.SubtractFrom(todayUtc);
    }

    /// <summary>
    /// Converts <paramref name="cutoffDate"/> into the parameter value matching <paramref name="storageType"/>:
    /// <c>DateOnly</c> by day, <c>DateTime</c> as UTC midnight (UTC ticks on SQLite), <c>DateTimeOffset</c> as UTC midnight instant.
    /// A stored value strictly less than this parameter is expired.
    /// </summary>
    internal static object ToParameterValue(DateOnly cutoffDate, SpoStorageType storageType) => storageType switch
    {
        SpoStorageType.DateOnly => cutoffDate,
        SpoStorageType.DateTime => cutoffDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc),
        SpoStorageType.DateTimeOffset => new DateTimeOffset(cutoffDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc), TimeSpan.Zero),
        _ => throw new NotSupportedException($"RetentionFrom storage type '{storageType}' is not a date/time type."),
    };

    /// <summary>Computes the UTC date on which a row with <paramref name="storedRetentionFrom"/> expired under <paramref name="period"/>.</summary>
    internal static DateOnly ComputeExpiredSince(object storedRetentionFrom, SpoRetentionPeriod period)
    {
        ArgumentNullException.ThrowIfNull(storedRetentionFrom);
        ArgumentNullException.ThrowIfNull(period);
        var fromDate = storedRetentionFrom switch
        {
            DateOnly d => d,
            DateTime dt => DateOnly.FromDateTime(dt.Kind == DateTimeKind.Utc ? dt : dt.ToUniversalTime()),
            DateTimeOffset dto => DateOnly.FromDateTime(dto.UtcDateTime),
            _ => throw new NotSupportedException($"Unsupported RetentionFrom runtime value '{storedRetentionFrom.GetType().Name}'."),
        };
        return period.AddTo(fromDate);
    }
}
