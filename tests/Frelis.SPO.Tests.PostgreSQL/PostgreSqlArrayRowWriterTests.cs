using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Provider.PostgreSQL.Data;
using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

public sealed class PostgreSqlArrayRowWriterTests
{
    private static readonly SchemaColumn Title = new("Title", SpoStorageType.String, true);
    private static readonly SchemaColumn Count = new("Count", SpoStorageType.Int32, true);

    private static (PostgreSqlArrayRowWriter Writer, PostgreSqlArrayBuffer Titles, PostgreSqlArrayBuffer Counts) Create()
    {
        var titles = PostgreSqlArrayBuffer.Create(Title);
        var counts = PostgreSqlArrayBuffer.Create(Count);
        return (new PostgreSqlArrayRowWriter("T", [Title, Count], [titles, counts]), titles, counts);
    }

    [Fact]
    public void NullsStayNullElementsAndRowsKeepTheirPosition()
    {
        var (writer, titles, counts) = Create();
        writer.BeginRow(0);
        writer.WriteString(0, "a");
        writer.WriteNull(1);
        writer.EndRow();
        writer.BeginRow(1);
        writer.WriteNull(0);
        writer.WriteInt32(1, 7);
        writer.EndRow();
        Assert.Equal(["a", null], (List<string?>)titles.Values);
        Assert.Equal([null, 7], (List<int?>)counts.Values);
    }

    [Fact]
    public void AnUnwrittenBoundSlotIsRefused()
    {
        var (writer, _, _) = Create();
        writer.BeginRow(0);
        writer.WriteString(0, "a");
        Assert.Throws<InvalidOperationException>(writer.EndRow);
    }

    [Fact]
    public void TextWithNulCharacterIsRefused()
    {
        var (writer, _, _) = Create();
        writer.BeginRow(0);
        Assert.ThrowsAny<Exception>(() => writer.WriteString(0, "a\0b"));
    }
    [Fact]
    public void NullElementsAcrossEveryStorageTypeKeepTheirPosition()
    {
        SchemaColumn[] columns =
        [
            new("Flag", SpoStorageType.Boolean, true),
            new("Count", SpoStorageType.Int32, true),
            new("Big", SpoStorageType.Int64, true),
            new("Amount", SpoStorageType.Decimal, true) { Precision = 18, Scale = 2 },
            new("Ratio", SpoStorageType.Double, true),
            new("Name", SpoStorageType.String, true),
            new("Key", SpoStorageType.Guid, true),
            new("CreatedAt", SpoStorageType.DateTime, true),
            new("ModifiedAt", SpoStorageType.DateTimeOffset, true),
            new("Data", SpoStorageType.Binary, true),
            new("Day", SpoStorageType.DateOnly, true),
            new("Time", SpoStorageType.TimeOnly, true),
        ];
        var buffers = columns.Select(PostgreSqlArrayBuffer.Create).ToArray();
        var writer = new PostgreSqlArrayRowWriter("Wide", columns, buffers);

        var guid = Guid.NewGuid();
        var when = new DateTime(2026, 3, 4, 5, 6, 7, DateTimeKind.Utc);
        var whenOffset = new DateTimeOffset(2026, 4, 5, 6, 7, 8, TimeSpan.Zero);
        var day = new DateOnly(2026, 3, 4);
        var time = new TimeOnly(5, 6, 7);
        byte[] bytes = [1, 2, 3];

        writer.BeginRow(0);
        for (var i = 0; i < columns.Length; i++)
            writer.WriteNull(i);
        writer.EndRow();

        writer.BeginRow(1);
        writer.WriteBoolean(0, true);
        writer.WriteInt32(1, 42);
        writer.WriteInt64(2, 99L);
        writer.WriteDecimal(3, 12.50m);
        writer.WriteDouble(4, 3.25);
        writer.WriteString(5, "ok");
        writer.WriteGuid(6, guid);
        writer.WriteDateTime(7, when);
        writer.WriteDateTimeOffset(8, whenOffset);
        writer.WriteBytes(9, bytes);
        writer.WriteDateOnly(10, day);
        writer.WriteTimeOnly(11, time);
        writer.EndRow();

        Assert.Equal([null, true], (List<bool?>)buffers[0].Values);
        Assert.Equal([null, 42], (List<int?>)buffers[1].Values);
        Assert.Equal([null, 99L], (List<long?>)buffers[2].Values);
        Assert.Equal([null, 12.50m], (List<decimal?>)buffers[3].Values);
        Assert.Equal([null, 3.25], (List<double?>)buffers[4].Values);
        Assert.Equal([null, "ok"], (List<string?>)buffers[5].Values);
        Assert.Equal([null, guid], (List<Guid?>)buffers[6].Values);
        Assert.Equal([null, when], (List<DateTime?>)buffers[7].Values);
        Assert.Equal([null, whenOffset.UtcDateTime], (List<DateTime?>)buffers[8].Values);
        Assert.Equal([null, bytes], (List<byte[]?>)buffers[9].Values);
        Assert.Equal([null, day], (List<DateOnly?>)buffers[10].Values);
        Assert.Equal([null, time], (List<TimeOnly?>)buffers[11].Values);
    }

    [Fact]
    public void UnequalArrayLengthsAreRefusedWhenSealingAnInsertBatch()
    {
        var (writer, titles, counts) = Create();
        using var command = new Npgsql.NpgsqlCommand();
        command.Parameters.Add(new Npgsql.NpgsqlParameter("@p0", NpgsqlTypes.NpgsqlDbType.Array | NpgsqlTypes.NpgsqlDbType.Text));
        command.Parameters.Add(new Npgsql.NpgsqlParameter("@p1", NpgsqlTypes.NpgsqlDbType.Array | NpgsqlTypes.NpgsqlDbType.Integer));
        var prepared = new PostgreSqlPreparedInsertBatch(command, writer, [titles, counts]);

        titles.SetNull(0);
        Assert.Throws<InvalidOperationException>(() => prepared.Seal(1));
    }
}
