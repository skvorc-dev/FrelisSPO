using Frelis.SPO.Abstractions.Data;

namespace Frelis.SPO.Core.Data;

/// <summary>
/// A row reader that reads another reader under a different slot layout (D-84, card P1.F2b.6b): the select list of a hierarchy read is
/// bound once with one slot per position, and each row is read by its concrete class's slots through the map of that class.
/// </summary>
/// <remarks>
/// One instance serves every row of a statement; <see cref="Map"/> is switched per row, so no row allocates. Sibling classes of a hierarchy
/// give their own fields the same slot numbers (D-106), which is why one bound table cannot carry the slots of every class.
/// </remarks>
internal sealed class SlotMapReader : ISpoRowReader
{
    private ISpoRowReader inner = null!; // Safe: Read sets it before any slot is read.

    /// <summary>Points the reader at a row of <paramref name="reader"/> under the slots of <paramref name="map"/>.</summary>
    public SlotMapReader Read(ISpoRowReader reader, int[] map)
    {
        inner = reader;
        Map = map;
        return this;
    }

    /// <summary>Per slot of the class being read: the slot of <c>inner</c> (the select list position), or -1 for a slot without a column.</summary>
    public int[] Map { get; private set; } = [];

    public bool IsPresent(int slot) => (uint)slot < (uint)Map.Length && Map[slot] >= 0;

    public bool IsNull(int slot) => inner.IsNull(Map[slot]);

    public Guid GetGuid(int slot) => inner.GetGuid(Map[slot]);

    public short GetInt16(int slot) => inner.GetInt16(Map[slot]);

    public int GetInt32(int slot) => inner.GetInt32(Map[slot]);

    public long GetInt64(int slot) => inner.GetInt64(Map[slot]);

    public double GetDouble(int slot) => inner.GetDouble(Map[slot]);

    public float GetSingle(int slot) => inner.GetSingle(Map[slot]);

    public decimal GetDecimal(int slot) => inner.GetDecimal(Map[slot]);

    public bool GetBoolean(int slot) => inner.GetBoolean(Map[slot]);

    public byte GetByte(int slot) => inner.GetByte(Map[slot]);

    public DateTime GetDateTime(int slot) => inner.GetDateTime(Map[slot]);

    public DateTimeOffset GetDateTimeOffset(int slot) => inner.GetDateTimeOffset(Map[slot]);

    public DateOnly GetDateOnly(int slot) => inner.GetDateOnly(Map[slot]);

    public TimeOnly GetTimeOnly(int slot) => inner.GetTimeOnly(Map[slot]);

    public string GetString(int slot) => inner.GetString(Map[slot]);

    public byte[] GetBytes(int slot) => inner.GetBytes(Map[slot]);

    public TEnum GetEnum<TEnum>(int slot)
        where TEnum : struct, Enum => inner.GetEnum<TEnum>(Map[slot]);
}
