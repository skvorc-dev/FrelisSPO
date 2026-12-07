using Frelis.SPO.Abstractions.Data;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Core.Data;

namespace Frelis.SPO.Tests.Unit.Entities;

/// <summary>Records writes and serves reads by slot; stands in for a provider's reader and writer.</summary>
internal sealed class FakeRow : ISpoRowReader, ISpoRowWriter
{
    private readonly HashSet<int> absent = [];

    public Dictionary<int, object?> Values { get; } = [];

    public List<int> WrittenSlots { get; } = [];

    public FakeRow Set(int slot, object? value)
    {
        Values[slot] = value;
        return this;
    }

    public FakeRow Absent(params int[] slots)
    {
        absent.UnionWith(slots);
        return this;
    }

    public bool IsPresent(int slot) => !absent.Contains(slot);

    public bool IsNull(int slot) => Values.GetValueOrDefault(slot) is null;

    // Like a provider's reader: a typed getter on a NULL column throws the Core exception, never a cast error.
    private T Get<T>(int slot) => Values[slot] is T value ? value : throw SpoValueException.NullInNotNull("notes", $"column_{slot}");

    private void Put(int slot, object? value)
    {
        Values[slot] = value;
        WrittenSlots.Add(slot);
    }

    public Guid GetGuid(int slot) => Get<Guid>(slot);
    public short GetInt16(int slot) => Get<short>(slot);
    public int GetInt32(int slot) => Get<int>(slot);
    public long GetInt64(int slot) => Get<long>(slot);
    public double GetDouble(int slot) => Get<double>(slot);
    public float GetSingle(int slot) => Get<float>(slot);
    public decimal GetDecimal(int slot) => Get<decimal>(slot);
    public bool GetBoolean(int slot) => Get<bool>(slot);
    public byte GetByte(int slot) => Get<byte>(slot);
    public DateTime GetDateTime(int slot) => Get<DateTime>(slot);
    public DateTimeOffset GetDateTimeOffset(int slot) => Get<DateTimeOffset>(slot);
    public DateOnly GetDateOnly(int slot) => Get<DateOnly>(slot);
    public TimeOnly GetTimeOnly(int slot) => Get<TimeOnly>(slot);
    public string GetString(int slot) => Get<string>(slot);
    public byte[] GetBytes(int slot) => Get<byte[]>(slot);
    public TEnum GetEnum<TEnum>(int slot) where TEnum : struct, Enum => Get<TEnum>(slot);

    public void WriteNull(int slot) => Put(slot, null);
    public void WriteGuid(int slot, Guid value) => Put(slot, value);
    public void WriteInt16(int slot, short value) => Put(slot, value);
    public void WriteInt32(int slot, int value) => Put(slot, value);
    public void WriteInt64(int slot, long value) => Put(slot, value);
    public void WriteDouble(int slot, double value) => Put(slot, value);
    public void WriteSingle(int slot, float value) => Put(slot, value);
    public void WriteDecimal(int slot, decimal value) => Put(slot, value);
    public void WriteBoolean(int slot, bool value) => Put(slot, value);
    public void WriteByte(int slot, byte value) => Put(slot, value);
    public void WriteDateTime(int slot, DateTime value) => Put(slot, value);
    public void WriteDateTimeOffset(int slot, DateTimeOffset value) => Put(slot, value);
    public void WriteDateOnly(int slot, DateOnly value) => Put(slot, value);
    public void WriteTimeOnly(int slot, TimeOnly value) => Put(slot, value);
    public void WriteString(int slot, string value) => Put(slot, value);
    public void WriteBytes(int slot, byte[] value) => Put(slot, value);
    public void WriteEnum<TEnum>(int slot, TEnum value) where TEnum : struct, Enum => Put(slot, value);
}

internal sealed class LiteRow<TKey> : SPOLiteObject<TKey>
    where TKey : notnull
{
    public void Read(ISpoRowReader reader) => ReadBase(reader);

    public void Write(ISpoRowWriter writer, bool changedOnly) => WriteBase(writer, changedOnly);
}

internal sealed class FullRow<TKey> : SPOObject<TKey>
    where TKey : notnull
{
    // D-125: only the entity's own code sets these; the tests use them where an application would have its own method.
    public long OwnVersion { get => Version; set => Version = value; }

    public bool OwnIsDeleted { get => IsDeleted; set => IsDeleted = value; }

    public void Read(ISpoRowReader reader) => ReadBase(reader);

    public void Write(ISpoRowWriter writer, bool changedOnly) => WriteBase(writer, changedOnly);
}
