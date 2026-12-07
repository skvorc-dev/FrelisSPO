using Frelis.SPO.Abstractions.Entities;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Entities;

public sealed class SpoValueComparerTests
{
    [Fact]
    public void DecimalComparesByValueNotScale()
    {
        Assert.True(SpoValueComparer<decimal>.Default.Equals(1.50m, 1.50m));
        Assert.True(SpoValueComparer<decimal>.Default.Equals(1.5m, 1.50m));
        Assert.True(SpoValueComparer<decimal>.Default.Equals(0.00m, 0m));
        Assert.True(SpoValueComparer<decimal?>.Default.Equals(1.5m, 1.50m));
        Assert.False(SpoValueComparer<decimal?>.Default.Equals(0.00m, 0.01m));
        Assert.Equal(SpoValueComparer<decimal>.Default.GetHashCode(1.5m), SpoValueComparer<decimal>.Default.GetHashCode(1.50m));
        Assert.True(SpoValueComparer<decimal?>.Default.Equals(null, null));
        Assert.False(SpoValueComparer<decimal?>.Default.Equals(null, 0m));
        Assert.False(SpoValueComparer<decimal?>.Default.Equals(0m, null));
    }

    [Fact]
    public void DateTimeComparesTicksAndKind()
    {
        var utc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        Assert.True(SpoValueComparer<DateTime>.Default.Equals(utc, new DateTime(utc.Ticks, DateTimeKind.Utc)));
        Assert.False(SpoValueComparer<DateTime>.Default.Equals(utc, new DateTime(utc.Ticks, DateTimeKind.Local)));
        Assert.False(SpoValueComparer<DateTime?>.Default.Equals(utc, new DateTime(utc.Ticks, DateTimeKind.Unspecified)));
        Assert.False(SpoValueComparer<DateTime?>.Default.Equals(utc, null));
    }

    [Fact]
    public void DateTimeOffsetComparesTicksAndOffset()
    {
        var a = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.FromHours(2));
        Assert.True(SpoValueComparer<DateTimeOffset>.Default.Equals(a, new DateTimeOffset(a.Ticks, TimeSpan.FromHours(2))));
        Assert.False(SpoValueComparer<DateTimeOffset>.Default.Equals(a, a.ToUniversalTime()));
        Assert.False(SpoValueComparer<DateTimeOffset?>.Default.Equals(a, a.ToUniversalTime()));
    }

    [Fact]
    public void ByteArrayComparesContentAndNull()
    {
        var comparer = SpoValueComparer<byte[]?>.Default;
        Assert.True(comparer.Equals([1, 2], [1, 2]));
        Assert.False(comparer.Equals([1, 2], [1, 3]));
        Assert.False(comparer.Equals([1], [1, 2]));
        Assert.True(comparer.Equals(null, null));
        Assert.False(comparer.Equals(null, []));
    }

    [Fact]
    public void StringIsOrdinal()
    {
        var comparer = SpoValueComparer<string?>.Default;
        Assert.True(comparer.Equals("a", new string('a', 1)));
        Assert.False(comparer.Equals("a", "A"));
        Assert.False(comparer.Equals("é", "é"));
        Assert.False(comparer.Equals(null, ""));
    }

    [Fact]
    public void TheComparerIsChosenOncePerType()
    {
        Assert.Same(SpoValueComparer<decimal>.Default, SpoValueComparer<decimal>.Default);
        Assert.Same(EqualityComparer<int>.Default, SpoValueComparer<int>.Default);
        Assert.Same(EqualityComparer<Guid>.Default, SpoValueComparer<Guid>.Default);
    }
}
