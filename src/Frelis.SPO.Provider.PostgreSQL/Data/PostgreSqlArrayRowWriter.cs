using Frelis.SPO.Abstractions.Data;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Data;

namespace Frelis.SPO.Provider.PostgreSQL.Data;

/// <summary>Writes the columns of the rows of a batched INSERT (card P1.F6.9) or UPDATE (card P1.F6.10) into one array buffer per column, by slot, with the checks of <see cref="PostgreSqlRowWriter"/>.</summary>
/// <remarks>A write to an absent slot is ignored. <see cref="EndRow"/> refuses a row that left a bound slot unwritten, as the single-row writer does.</remarks>
internal sealed class PostgreSqlArrayRowWriter : ISpoRowWriter
{
    private readonly string _table;
    private readonly SchemaColumn?[] _columns;
    private readonly PostgreSqlArrayBuffer?[] _buffers;
    private readonly int[] _writtenInRow;
    private readonly int _bound;
    private int _row = -1;
    private int _stamp;
    private int _remaining;

    public PostgreSqlArrayRowWriter(string table, SchemaColumn?[] columns, PostgreSqlArrayBuffer?[] buffers)
    {
        _table = table;
        _columns = columns;
        _buffers = buffers;
        _writtenInRow = new int[buffers.Length];
        _bound = buffers.Count(static b => b is not null);
    }

    /// <summary>Starts row <paramref name="row"/>; every bound slot must be written before <see cref="EndRow"/>.</summary>
    public void BeginRow(int row)
    {
        _row = row;
        _stamp++;
        _remaining = _bound;
    }

    public void EndRow()
    {
        if (_remaining != 0)
            throw new InvalidOperationException($"The row for table '{_table}' left {_remaining} bound column(s) unwritten; nothing was written.");
    }

    private PostgreSqlArrayBuffer? Buffer(int slot)
    {
        if ((uint)slot >= (uint)_buffers.Length || _buffers[slot] is not { } buffer)
            return null;
        if (_writtenInRow[slot] != _stamp)
        {
            _writtenInRow[slot] = _stamp;
            _remaining--;
        }
        return buffer;
    }

    public void WriteNull(int slot) => Buffer(slot)?.SetNull(_row);

    public void WriteGuid(int slot, Guid value)
    {
        if (Buffer(slot) is not { } b)
            return;
        Column(slot, SpoStorageType.Guid);
        ((PostgreSqlArrayBuffer.ValueBuffer<Guid>)b).Set(_row, value);
    }

    public void WriteInt16(int slot, short value) => WriteInteger(slot, value);

    public void WriteInt32(int slot, int value) => WriteInteger(slot, value);

    public void WriteInt64(int slot, long value) => WriteInteger(slot, value);

    public void WriteByte(int slot, byte value) => WriteInteger(slot, value);

    public void WriteDouble(int slot, double value) => WriteReal(slot, value);

    public void WriteSingle(int slot, float value) => WriteReal(slot, value);

    public void WriteDecimal(int slot, decimal value)
    {
        if (Buffer(slot) is not { } b)
            return;
        var column = Column(slot, SpoStorageType.Decimal);
        DecimalStorage.Validate(column, value, _table);
        ((PostgreSqlArrayBuffer.ValueBuffer<decimal>)b).Set(_row, DecimalStorage.WithDeclaredScale(column, value));
    }

    public void WriteBoolean(int slot, bool value)
    {
        if (Buffer(slot) is not { } b)
            return;
        Column(slot, SpoStorageType.Boolean);
        ((PostgreSqlArrayBuffer.ValueBuffer<bool>)b).Set(_row, value);
    }

    public void WriteDateTime(int slot, DateTime value)
    {
        if (Buffer(slot) is not { } b)
            return;
        var column = Column(slot, SpoStorageType.DateTime);
        if (value.Kind != DateTimeKind.Utc)
            throw SpoValueException.DateTimeNotUtc(_table, column.Name);
        if (value.Ticks % TimeSpan.TicksPerMicrosecond != 0)
            throw SpoValueException.DateTimeNotRepresentable(_table, column.Name);
        ((PostgreSqlArrayBuffer.ValueBuffer<DateTime>)b).Set(_row, value);
    }

    public void WriteDateTimeOffset(int slot, DateTimeOffset value)
    {
        if (Buffer(slot) is not { } b)
            return;
        var column = Column(slot, SpoStorageType.DateTimeOffset);
        if (value.Offset != TimeSpan.Zero || value.Ticks % TimeSpan.TicksPerMicrosecond != 0)
            throw SpoValueException.DateTimeOffsetNotRepresentable(_table, column.Name);
        ((PostgreSqlArrayBuffer.ValueBuffer<DateTime>)b).Set(_row, value.UtcDateTime);
    }

    public void WriteDateOnly(int slot, DateOnly value)
    {
        if (Buffer(slot) is not { } b)
            return;
        Column(slot, SpoStorageType.DateOnly);
        ((PostgreSqlArrayBuffer.ValueBuffer<DateOnly>)b).Set(_row, value);
    }

    public void WriteTimeOnly(int slot, TimeOnly value)
    {
        if (Buffer(slot) is not { } b)
            return;
        var column = Column(slot, SpoStorageType.TimeOnly);
        if (value.Ticks % 10 != 0)
            throw SpoValueException.TimeOnlyNotRepresentable(_table, column.Name);
        ((PostgreSqlArrayBuffer.ValueBuffer<TimeOnly>)b).Set(_row, value);
    }

    public void WriteString(int slot, string value)
    {
        if (Buffer(slot) is not { } b)
            return;
        var column = Column(slot, SpoStorageType.String);
        if (value.Contains('\0'))
            throw SpoValueException.TextContainsNul(_table, column.Name);
        // A database would store another character in place of a surrogate without its pair.
        if (UnicodeText.HasLoneSurrogate(value))
            throw SpoValueException.TextNotUnicode(_table, column.Name);
        ((PostgreSqlArrayBuffer.RefBuffer<string>)b).Set(_row, value);
    }

    public void WriteBytes(int slot, byte[] value)
    {
        if (Buffer(slot) is not { } b)
            return;
        Column(slot, SpoStorageType.Binary);
        ((PostgreSqlArrayBuffer.RefBuffer<byte[]>)b).Set(_row, value);
    }

    public void WriteEnum<TEnum>(int slot, TEnum value)
        where TEnum : struct, Enum
    {
        if (Buffer(slot) is not { } b)
            return;
        var column = _columns[slot]!;
        var number = PostgreSqlEnumBits<TEnum>.ToInt64(value);
        if (!column.EnumFormat.IsText())
        {
            if (column.StorageType == SpoStorageType.Int64)
                ((PostgreSqlArrayBuffer.ValueBuffer<long>)b).Set(_row, number);
            else
                ((PostgreSqlArrayBuffer.ValueBuffer<int>)b).Set(_row, checked((int)number));
            return;
        }
        foreach (var member in column.EnumMembers ?? [])
        {
            if (member.Value == number)
            {
                ((PostgreSqlArrayBuffer.RefBuffer<string>)b).Set(_row, member.Name);
                return;
            }
        }
        throw SpoValueException.EnumValueUnknown(_table, column.Name);
    }

    private void WriteInteger(int slot, long value)
    {
        if (Buffer(slot) is not { } b)
            return;
        if (Column(slot, null).StorageType == SpoStorageType.Int64)
            ((PostgreSqlArrayBuffer.ValueBuffer<long>)b).Set(_row, value);
        else
            ((PostgreSqlArrayBuffer.ValueBuffer<int>)b).Set(_row, checked((int)value));
    }

    private void WriteReal(int slot, double value)
    {
        if (Buffer(slot) is not { } b)
            return;
        Column(slot, SpoStorageType.Double);
        ((PostgreSqlArrayBuffer.ValueBuffer<double>)b).Set(_row, value);
    }

    private SchemaColumn Column(int slot, SpoStorageType? expected)
    {
        var column = _columns[slot]!;
        var ok = !column.EnumFormat.IsText()
            && (expected is null ? column.StorageType is SpoStorageType.Int32 or SpoStorageType.Int64 : column.StorageType == expected);
        return ok ? column : throw new InvalidCastException();
    }
}
