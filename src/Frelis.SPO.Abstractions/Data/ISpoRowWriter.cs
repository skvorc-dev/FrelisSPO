using System.ComponentModel;

namespace Frelis.SPO.Abstractions.Data;

/// <summary>Writes one row of one table by slot, with typed writers and no boxing (D-107).</summary>
/// <remarks>
/// A provider implements it over its own statement parameters; entities call it from <c>WriteBase</c> and generated <c>WriteOwn</c>.
/// A slot is the fixed position of a persistent field (slot 0 is <c>Id</c>). Every value reaches the database as a parameter.
/// A write to a slot whose column is absent from the bound table (a switched-off feature) is ignored; the provider binds slot → parameter
/// at activation (-1 = absent). Not thread-safe. New members are added only with default implementations (D-64).
/// </remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
public interface ISpoRowWriter
{
    /// <summary>Writes NULL for the slot.</summary>
    /// <param name="slot">The slot.</param>
    void WriteNull(int slot);

    /// <summary>Writes a Guid value for the slot.</summary>
    /// <param name="slot">The slot.</param>
    /// <param name="value">The value.</param>
    void WriteGuid(int slot, Guid value);

    /// <summary>Writes a short value for the slot.</summary>
    /// <param name="slot">The slot.</param>
    /// <param name="value">The value.</param>
    void WriteInt16(int slot, short value);

    /// <summary>Writes a int value for the slot.</summary>
    /// <param name="slot">The slot.</param>
    /// <param name="value">The value.</param>
    void WriteInt32(int slot, int value);

    /// <summary>Writes a long value for the slot.</summary>
    /// <param name="slot">The slot.</param>
    /// <param name="value">The value.</param>
    void WriteInt64(int slot, long value);

    /// <summary>Writes a double value for the slot.</summary>
    /// <param name="slot">The slot.</param>
    /// <param name="value">The value.</param>
    void WriteDouble(int slot, double value);

    /// <summary>Writes a float value for the slot.</summary>
    /// <param name="slot">The slot.</param>
    /// <param name="value">The value.</param>
    void WriteSingle(int slot, float value);

    /// <summary>Writes a decimal value for the slot.</summary>
    /// <param name="slot">The slot.</param>
    /// <param name="value">The value.</param>
    void WriteDecimal(int slot, decimal value);

    /// <summary>Writes a bool value for the slot.</summary>
    /// <param name="slot">The slot.</param>
    /// <param name="value">The value.</param>
    void WriteBoolean(int slot, bool value);

    /// <summary>Writes a byte value for the slot.</summary>
    /// <param name="slot">The slot.</param>
    /// <param name="value">The value.</param>
    void WriteByte(int slot, byte value);

    /// <summary>Writes a DateTime value for the slot.</summary>
    /// <param name="slot">The slot.</param>
    /// <param name="value">The value.</param>
    void WriteDateTime(int slot, DateTime value);

    /// <summary>Writes a DateTimeOffset value for the slot.</summary>
    /// <param name="slot">The slot.</param>
    /// <param name="value">The value.</param>
    void WriteDateTimeOffset(int slot, DateTimeOffset value);

    /// <summary>Writes a DateOnly value for the slot.</summary>
    /// <param name="slot">The slot.</param>
    /// <param name="value">The value.</param>
    void WriteDateOnly(int slot, DateOnly value);

    /// <summary>Writes a TimeOnly value for the slot.</summary>
    /// <param name="slot">The slot.</param>
    /// <param name="value">The value.</param>
    void WriteTimeOnly(int slot, TimeOnly value);

    /// <summary>Writes a string value for the slot.</summary>
    /// <param name="slot">The slot.</param>
    /// <param name="value">The value.</param>
    void WriteString(int slot, string value);

    /// <summary>Writes a byte array value for the slot.</summary>
    /// <param name="slot">The slot.</param>
    /// <param name="value">The value.</param>
    void WriteBytes(int slot, byte[] value);

    /// <summary>Writes an enum value for the slot in the model's storage format.</summary>
    /// <typeparam name="TEnum">The enum type.</typeparam>
    /// <param name="slot">The slot.</param>
    /// <param name="value">The value.</param>
    void WriteEnum<TEnum>(int slot, TEnum value)
        where TEnum : struct, Enum;
}
