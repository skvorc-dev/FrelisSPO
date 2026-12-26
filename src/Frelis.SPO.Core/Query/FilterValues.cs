using Frelis.SPO.Abstractions.Query;

namespace Frelis.SPO.Core.Query;

/// <summary>The value rules a filter shares between building and rendering, so SQL and memory see the same values (card P1.F10.6a).</summary>
internal static class FilterValues
{
    /// <summary>A <see cref="DateTime"/> compares as UTC ticks: a local time is converted, an unspecified kind is refused (SPO1013).</summary>
    public static object? Time(string field, object? value) => value is DateTime moment
        ? moment.Kind switch
        {
            DateTimeKind.Utc => moment,
            DateTimeKind.Local => moment.ToUniversalTime(),
            _ => throw SpoQueryNotSupportedException.ForUnspecifiedTime(field),
        }
        : value;

    /// <summary>
    /// The field types a set membership takes: those a single comparison takes, except <c>byte[]</c> (no list of binary keys on any
    /// provider). A type is checked against its stored form when the filter is rendered.
    /// </summary>
    public static bool IsListType(Type type) => type.IsEnum || type == typeof(Guid) || type == typeof(string) || type == typeof(int) || type == typeof(long)
        || type == typeof(bool) || type == typeof(decimal) || type == typeof(double) || type == typeof(DateOnly) || type == typeof(TimeOnly)
        || type == typeof(DateTime) || type == typeof(DateTimeOffset);

    /// <summary>A constant set without duplicates in a fixed order (strings ordinal), so equal sets give equal filters and the same SQL.</summary>
    public static SpoFilterLiteralSet Set(IEnumerable<object> values) =>
        new([.. values.Distinct().Order(Comparer<object>.Create(Compare))]);

    private static int Compare(object a, object b) => (a, b) switch
    {
        (string s, string t) => string.CompareOrdinal(s, t),
        (IComparable c, _) => c.CompareTo(b),
        _ => 0,
    };
}
