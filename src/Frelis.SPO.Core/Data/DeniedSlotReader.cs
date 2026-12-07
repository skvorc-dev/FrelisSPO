using Frelis.SPO.Abstractions.Data;

namespace Frelis.SPO.Core.Data;

/// <summary>
/// A row reader that hides the slots of columns the context may not read (card P1.F6.3b, P1.F10.9): the statement selects such a column as
/// NULL, and the generated row code leaves a slot it finds absent at its default, as the boxed path does for a withheld field.
/// </summary>
/// <remarks>One instance serves every row of a statement: <see cref="Read"/> points it at the provider's reader, so no row allocates.</remarks>
internal sealed class DeniedSlotReader : ISpoRowReader
{
    private ISpoRowReader inner = null!; // Safe: Read sets it before any slot is read.
    private bool[] denied = [];

    /// <summary>Points the reader at <paramref name="reader"/>, hiding the slots flagged in <paramref name="deniedSlots"/> (indexed by slot).</summary>
    public DeniedSlotReader Read(ISpoRowReader reader, bool[] deniedSlots)
    {
        inner = reader;
        denied = deniedSlots;
        return this;
    }

    public bool IsPresent(int slot) => !((uint)slot < (uint)denied.Length && denied[slot]) && inner.IsPresent(slot);

    public bool IsNull(int slot) => inner.IsNull(slot);

    public Guid GetGuid(int slot) => inner.GetGuid(slot);

    public short GetInt16(int slot) => inner.GetInt16(slot);

    public int GetInt32(int slot) => inner.GetInt32(slot);

    public long GetInt64(int slot) => inner.GetInt64(slot);

    public double GetDouble(int slot) => inner.GetDouble(slot);

    public float GetSingle(int slot) => inner.GetSingle(slot);

    public decimal GetDecimal(int slot) => inner.GetDecimal(slot);

    public bool GetBoolean(int slot) => inner.GetBoolean(slot);

    public byte GetByte(int slot) => inner.GetByte(slot);

    public DateTime GetDateTime(int slot) => inner.GetDateTime(slot);

    public DateTimeOffset GetDateTimeOffset(int slot) => inner.GetDateTimeOffset(slot);

    public DateOnly GetDateOnly(int slot) => inner.GetDateOnly(slot);

    public TimeOnly GetTimeOnly(int slot) => inner.GetTimeOnly(slot);

    public string GetString(int slot) => inner.GetString(slot);

    public byte[] GetBytes(int slot) => inner.GetBytes(slot);

    public TEnum GetEnum<TEnum>(int slot)
        where TEnum : struct, Enum => inner.GetEnum<TEnum>(slot);
}
