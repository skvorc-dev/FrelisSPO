using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

public enum CvByte : byte { None = 0, Low = 1, High = 200 }

public enum CvSByte : sbyte { Minus = -100, Zero = 0, Plus = 100 }

public enum CvShort : short { Minus = -30000, Zero = 0, Plus = 30000 }

public enum CvUShort : ushort { Zero = 0, Mid = 40000, Top = 65535 }

public enum CvInt { Minus = int.MinValue, Zero = 0, Plus = int.MaxValue }

public enum CvUInt : uint { Zero = 0, Mid = 3_000_000_000, Top = uint.MaxValue }

public enum CvLong : long { Minus = long.MinValue, Zero = 0, Plus = long.MaxValue }

/// <summary>One property of every type a sort column can have, plain and nullable where the narrowing differs.</summary>
[SpoEntity("3b8e2c47-91d5-4a0f-b6c3-7e1a9d54f201")]
public partial class CvRow : SPOBaseObject
{
    [SpoField(1)] public bool Flag { get => field; set => SetPropertyValue(nameof(Flag), ref field, value); }
    [SpoField(2)] public bool? MaybeFlag { get => field; set => SetPropertyValue(nameof(MaybeFlag), ref field, value); }
    [SpoField(3)] public int Whole { get => field; set => SetPropertyValue(nameof(Whole), ref field, value); }
    [SpoField(4)] public int? MaybeWhole { get => field; set => SetPropertyValue(nameof(MaybeWhole), ref field, value); }
    [SpoField(5)] public long Big { get => field; set => SetPropertyValue(nameof(Big), ref field, value); }
    [SpoField(6)] public long? MaybeBig { get => field; set => SetPropertyValue(nameof(MaybeBig), ref field, value); }
    [SpoField(7)] public double Real { get => field; set => SetPropertyValue(nameof(Real), ref field, value); }
    [SpoField(8), SpoPrecision(18, 2)] public decimal Money { get => field; set => SetPropertyValue(nameof(Money), ref field, value); }
    [SpoField(9), SpoMaxLength(40)] public string? Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); }
    [SpoField(10)] public Guid Key { get => field; set => SetPropertyValue(nameof(Key), ref field, value); }
    [SpoField(11)] public DateTime At { get => field; set => SetPropertyValue(nameof(At), ref field, value); }
    [SpoField(12)] public DateTime? MaybeAt { get => field; set => SetPropertyValue(nameof(MaybeAt), ref field, value); }
    [SpoField(13)] public DateTimeOffset Offset { get => field; set => SetPropertyValue(nameof(Offset), ref field, value); }
    [SpoField(14)] public DateOnly Day { get => field; set => SetPropertyValue(nameof(Day), ref field, value); }
    [SpoField(15)] public DateOnly? MaybeDay { get => field; set => SetPropertyValue(nameof(MaybeDay), ref field, value); }
    [SpoField(16)] public TimeOnly Time { get => field; set => SetPropertyValue(nameof(Time), ref field, value); }
    [SpoField(17)] public TimeOnly? MaybeTime { get => field; set => SetPropertyValue(nameof(MaybeTime), ref field, value); }
    [SpoField(18)] public CvByte Byte { get => field; set => SetPropertyValue(nameof(Byte), ref field, value); }
    [SpoField(19)] public CvByte? MaybeByte { get => field; set => SetPropertyValue(nameof(MaybeByte), ref field, value); }
    [SpoField(20)] public CvSByte SByte { get => field; set => SetPropertyValue(nameof(SByte), ref field, value); }
    [SpoField(21)] public CvShort Short { get => field; set => SetPropertyValue(nameof(Short), ref field, value); }
    [SpoField(22)] public CvShort? MaybeShort { get => field; set => SetPropertyValue(nameof(MaybeShort), ref field, value); }
    [SpoField(23)] public CvUShort UShort { get => field; set => SetPropertyValue(nameof(UShort), ref field, value); }
    [SpoField(24)] public CvInt Int { get => field; set => SetPropertyValue(nameof(Int), ref field, value); }
    [SpoField(25)] public CvUInt UInt { get => field; set => SetPropertyValue(nameof(UInt), ref field, value); }
    [SpoField(26)] public CvLong Long { get => field; set => SetPropertyValue(nameof(Long), ref field, value); }
    [SpoField(27), SpoEnumFormat(SpoEnumFormat.TextPascalCase)] public CvByte ByteText { get => field; set => SetPropertyValue(nameof(ByteText), ref field, value); }
    [SpoField(28), SpoEnumFormat(SpoEnumFormat.TextPascalCase)] public CvLong? MaybeLongText { get => field; set => SetPropertyValue(nameof(MaybeLongText), ref field, value); }
}

public sealed class CvModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [CvRow.SpoMetadata];
}

/// <summary>
/// Card P1.F18.4d: a keyset cursor writes each sort value from what the row read and reads it back as the column's type, so every type a
/// sort column can have must page past the first page. Each order is checked against offset paging on the same rows.
/// </summary>
public abstract class CursorValueTypeTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private const int Rows = 17;

    private static T Pick<T>(int i, params T[] values) => values[i % values.Length];

    private SpoModel Seeded()
    {
        // The forms of decimal and DateTimeOffset that SQLite can order (D-46, D-67).
        var formats = new SpoStorageFormats { Decimal = SpoDecimalFormat.ScaledInteger, DateTimeOffset = SpoDateTimeOffsetFormat.TextUtc };
        var builder = new SpoModelBuilder().AddModule<CvModule>();
        var model = (NewProvider().Name == "SQLite" ? builder.UseStorageFormats(formats) : builder).Build(NewProvider());
        using var space = Open(model);
        var day = new DateTime(2026, 3, 1, 12, 30, 0, DateTimeKind.Utc);
        for (var i = 0; i < Rows; i++)
        {
            var row = space.CreateObject<CvRow>();
            row.Flag = i % 2 == 0;
            row.MaybeFlag = Pick<bool?>(i, null, false, true);
            row.Whole = Pick(i, int.MinValue, -1, 0, 7, int.MaxValue);
            row.MaybeWhole = Pick<int?>(i, null, int.MinValue, 3, int.MaxValue);
            row.Big = Pick(i, long.MinValue, -1L, 0L, 5_000_000_000L, long.MaxValue);
            row.MaybeBig = Pick<long?>(i, null, long.MinValue, 4L, long.MaxValue);
            row.Real = Pick(i, -1.5, 0.0, 2.25, 1e30);
            row.Money = Pick(i, -10.50m, 0m, 0.01m, 12345.67m);
            row.Text = Pick<string?>(i, null, "a", "b", "č");
            row.Key = new Guid(Pick(i, 1, 2, 3, 4), 0, 0, new byte[8]);
            row.At = day.AddDays(i % 5);
            row.MaybeAt = Pick<DateTime?>(i, null, day, day.AddTicks(10));
            row.Offset = new DateTimeOffset(day.AddHours(i % 4));
            row.Day = DateOnly.FromDateTime(day).AddDays(i % 5);
            row.MaybeDay = Pick<DateOnly?>(i, null, DateOnly.MinValue, new DateOnly(2026, 3, 1), DateOnly.MaxValue);
            row.Time = new TimeOnly(i % 6, 15);
            row.MaybeTime = Pick<TimeOnly?>(i, null, TimeOnly.MinValue, new TimeOnly(8, 0), new TimeOnly(23, 59, 59));
            row.Byte = Pick(i, CvByte.None, CvByte.Low, CvByte.High);
            row.MaybeByte = Pick<CvByte?>(i, null, CvByte.Low, CvByte.High);
            row.SByte = Pick(i, CvSByte.Minus, CvSByte.Zero, CvSByte.Plus);
            row.Short = Pick(i, CvShort.Minus, CvShort.Zero, CvShort.Plus);
            row.MaybeShort = Pick<CvShort?>(i, null, CvShort.Minus, CvShort.Plus);
            row.UShort = Pick(i, CvUShort.Zero, CvUShort.Mid, CvUShort.Top);
            row.Int = Pick(i, CvInt.Minus, CvInt.Zero, CvInt.Plus);
            row.UInt = Pick(i, CvUInt.Zero, CvUInt.Mid, CvUInt.Top);
            row.Long = Pick(i, CvLong.Minus, CvLong.Zero, CvLong.Plus);
            row.ByteText = Pick(i, CvByte.None, CvByte.Low, CvByte.High);
            row.MaybeLongText = Pick<CvLong?>(i, null, CvLong.Minus, CvLong.Zero, CvLong.Plus);
        }
        space.CommitChanges();
        return model;
    }

    private static IQueryable<CvRow> Ordered(IQueryable<CvRow> rows, string by, bool descending)
    {
        IOrderedQueryable<CvRow> Order<TKey>(System.Linq.Expressions.Expression<Func<CvRow, TKey>> key) =>
            descending ? rows.OrderByDescending(key) : rows.OrderBy(key);
        return by switch
        {
            nameof(CvRow.Flag) => Order(r => r.Flag),
            nameof(CvRow.MaybeFlag) => Order(r => r.MaybeFlag),
            nameof(CvRow.Whole) => Order(r => r.Whole),
            nameof(CvRow.MaybeWhole) => Order(r => r.MaybeWhole),
            nameof(CvRow.Big) => Order(r => r.Big),
            nameof(CvRow.MaybeBig) => Order(r => r.MaybeBig),
            nameof(CvRow.Real) => Order(r => r.Real),
            nameof(CvRow.Money) => Order(r => r.Money),
            nameof(CvRow.Text) => Order(r => r.Text),
            nameof(CvRow.Key) => Order(r => r.Key),
            nameof(CvRow.At) => Order(r => r.At),
            nameof(CvRow.MaybeAt) => Order(r => r.MaybeAt),
            nameof(CvRow.Offset) => Order(r => r.Offset),
            nameof(CvRow.Day) => Order(r => r.Day),
            nameof(CvRow.MaybeDay) => Order(r => r.MaybeDay),
            nameof(CvRow.Time) => Order(r => r.Time),
            nameof(CvRow.MaybeTime) => Order(r => r.MaybeTime),
            nameof(CvRow.Byte) => Order(r => r.Byte),
            nameof(CvRow.MaybeByte) => Order(r => r.MaybeByte),
            nameof(CvRow.SByte) => Order(r => r.SByte),
            nameof(CvRow.Short) => Order(r => r.Short),
            nameof(CvRow.MaybeShort) => Order(r => r.MaybeShort),
            nameof(CvRow.UShort) => Order(r => r.UShort),
            nameof(CvRow.Int) => Order(r => r.Int),
            nameof(CvRow.UInt) => Order(r => r.UInt),
            nameof(CvRow.Long) => Order(r => r.Long),
            nameof(CvRow.ByteText) => Order(r => r.ByteText),
            nameof(CvRow.MaybeLongText) => Order(r => r.MaybeLongText),
            _ => throw new ArgumentOutOfRangeException(nameof(by)),
        };
    }

    [ConformanceTheory]
    [InlineData(nameof(CvRow.Flag))]
    [InlineData(nameof(CvRow.MaybeFlag))]
    [InlineData(nameof(CvRow.Whole))]
    [InlineData(nameof(CvRow.MaybeWhole))]
    [InlineData(nameof(CvRow.Big))]
    [InlineData(nameof(CvRow.MaybeBig))]
    [InlineData(nameof(CvRow.Real))]
    [InlineData(nameof(CvRow.Money))]
    [InlineData(nameof(CvRow.Text))]
    [InlineData(nameof(CvRow.Key))]
    [InlineData(nameof(CvRow.At))]
    [InlineData(nameof(CvRow.MaybeAt))]
    [InlineData(nameof(CvRow.Offset))]
    [InlineData(nameof(CvRow.Day))]
    [InlineData(nameof(CvRow.MaybeDay))]
    [InlineData(nameof(CvRow.Time))]
    [InlineData(nameof(CvRow.MaybeTime))]
    [InlineData(nameof(CvRow.Byte))]
    [InlineData(nameof(CvRow.MaybeByte))]
    [InlineData(nameof(CvRow.SByte))]
    [InlineData(nameof(CvRow.Short))]
    [InlineData(nameof(CvRow.MaybeShort))]
    [InlineData(nameof(CvRow.UShort))]
    [InlineData(nameof(CvRow.Int))]
    [InlineData(nameof(CvRow.UInt))]
    [InlineData(nameof(CvRow.Long))]
    [InlineData(nameof(CvRow.ByteText))]
    [InlineData(nameof(CvRow.MaybeLongText))]
    public void EveryPageAfterACursorFollowsTheOrderOfAnyColumnType(string by)
    {
        var model = Seeded();
        using var space = Open(model);
        foreach (var descending in new[] { false, true })
        {
            var query = Ordered(space.Query<CvRow>(), by, descending);
            var expected = query.ToList().Select(static r => r.Id).ToList();
            Assert.Equal(Rows, expected.Count);
            foreach (var size in new[] { 1, 4 })
                Assert.Equal(expected, KeysetWalk.Ids(query, size, static r => r.Id));
        }
    }
}

/// <summary>Walks a query page by page with <c>ToPageAfter</c> and returns the keys in the order they came.</summary>
internal static class KeysetWalk
{
    public static List<Guid> Ids<T>(IQueryable<T> query, int size, Func<T, Guid> id) where T : class
    {
        var ids = new List<Guid>();
        string? cursor = null;
        for (var pages = 0; pages < 200; pages++)
        {
            var page = query.ToPageAfter(cursor, size);
            ids.AddRange(page.Items.Select(id));
            if ((cursor = page.NextCursor) is null)
                return ids;
        }
        throw new InvalidOperationException("the cursor never ended");
    }
}
