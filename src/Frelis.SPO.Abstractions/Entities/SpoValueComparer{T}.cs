namespace Frelis.SPO.Abstractions.Entities;

/// <summary>The D-30 comparer for one value type, chosen once per <typeparamref name="T"/>: a setter reports only a real change.</summary>
/// <typeparam name="T">The property type.</typeparam>
/// <remarks>
/// <see cref="decimal"/> compares by value (0.00 and 0 are the same value; a scale-only difference is not a change), <see cref="DateTime"/> compares ticks and kind,
/// <see cref="DateTimeOffset"/> ticks and offset, <c>byte[]</c> its content, <see cref="string"/> ordinal; the nullable forms of the
/// value types follow the same rules. Every other type uses <see cref="EqualityComparer{T}.Default"/>. Comparing allocates nothing.
/// A <c>byte[]</c> edited in place is not a change: the setter sees the same array (D-106).
/// </remarks>
internal static class SpoValueComparer<T>
{
    /// <summary>The comparer for <typeparamref name="T"/>.</summary>
    public static readonly IEqualityComparer<T> Default = Create();

    private static IEqualityComparer<T> Create()
    {
        object comparer =
            typeof(T) == typeof(decimal) ? DecimalComparer.Instance
            : typeof(T) == typeof(decimal?) ? new NullableComparer<decimal>(DecimalComparer.Instance)
            : typeof(T) == typeof(DateTime) ? DateTimeComparer.Instance
            : typeof(T) == typeof(DateTime?) ? new NullableComparer<DateTime>(DateTimeComparer.Instance)
            : typeof(T) == typeof(DateTimeOffset) ? DateTimeOffsetComparer.Instance
            : typeof(T) == typeof(DateTimeOffset?) ? new NullableComparer<DateTimeOffset>(DateTimeOffsetComparer.Instance)
            : typeof(T) == typeof(byte[]) ? ByteArrayComparer.Instance
            : typeof(T) == typeof(string) ? StringComparer.Ordinal
            : EqualityComparer<T>.Default;
        return (IEqualityComparer<T>)comparer;
    }
}

// The comparers below serve SpoValueComparer<T> only; they are not generic so each exists once.

internal sealed class DecimalComparer : IEqualityComparer<decimal>
{
    public static readonly DecimalComparer Instance = new();

    public bool Equals(decimal x, decimal y) => x == y;

    // decimal.GetHashCode is equal for equal values whatever the scale.
    public int GetHashCode(decimal obj) => obj.GetHashCode();
}

internal sealed class DateTimeComparer : IEqualityComparer<DateTime>
{
    public static readonly DateTimeComparer Instance = new();

    public bool Equals(DateTime x, DateTime y) => x.Ticks == y.Ticks && x.Kind == y.Kind;

    public int GetHashCode(DateTime obj) => HashCode.Combine(obj.Ticks, obj.Kind);
}

internal sealed class DateTimeOffsetComparer : IEqualityComparer<DateTimeOffset>
{
    public static readonly DateTimeOffsetComparer Instance = new();

    public bool Equals(DateTimeOffset x, DateTimeOffset y) => x.Ticks == y.Ticks && x.Offset == y.Offset;

    public int GetHashCode(DateTimeOffset obj) => HashCode.Combine(obj.Ticks, obj.Offset);
}

internal sealed class ByteArrayComparer : IEqualityComparer<byte[]>
{
    public static readonly ByteArrayComparer Instance = new();

    public bool Equals(byte[]? x, byte[]? y) =>
        ReferenceEquals(x, y) || (x is not null && y is not null && x.AsSpan().SequenceEqual(y));

    public int GetHashCode(byte[] obj)
    {
        var hash = new HashCode();
        hash.AddBytes(obj);
        return hash.ToHashCode();
    }
}

internal sealed class NullableComparer<TValue>(IEqualityComparer<TValue> inner) : IEqualityComparer<TValue?>
    where TValue : struct
{
    public bool Equals(TValue? x, TValue? y) =>
        x.HasValue ? y.HasValue && inner.Equals(x.GetValueOrDefault(), y.GetValueOrDefault()) : !y.HasValue;

    public int GetHashCode(TValue? obj) => obj.HasValue ? inner.GetHashCode(obj.GetValueOrDefault()) : 0;
}
