using System.ComponentModel;

namespace Frelis.SPO.Abstractions.Data;

/// <summary>Reads one row of one table by slot, with typed getters and no boxing (D-107).</summary>
/// <remarks>
/// <para>
/// A provider implements it over its own data reader; entities call it from <c>ReadBase</c> and generated <c>ReadOwn</c>. A slot is the
/// fixed position of a persistent field (slot 0 is <c>Id</c>). Call a getter only for a slot that <see cref="IsPresent"/> and that is
/// not <see cref="IsNull"/>. A typed getter for a value that cannot be null throws <c>SpoValueException</c> (Core) when the column is NULL,
/// never a driver cast error; a slot that can be null is read with <see cref="IsNull"/> first. Not thread-safe. New members are added only with default implementations (D-64).
/// </para>
/// </remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
public interface ISpoRowReader
{
    /// <summary>Whether the current row has a column for the slot; a slot the query did not select is absent and is skipped.</summary>
    /// <param name="slot">The slot.</param>
    /// <returns>True when the slot can be read.</returns>
    bool IsPresent(int slot);

    /// <summary>Whether the value of the slot is NULL.</summary>
    /// <param name="slot">The slot.</param>
    /// <returns>True for NULL.</returns>
    bool IsNull(int slot);

    /// <summary>Reads the slot as <see cref="Guid"/>.</summary>
    /// <param name="slot">The slot.</param>
    /// <returns>The value.</returns>
    Guid GetGuid(int slot);

    /// <summary>Reads the slot as <see cref="short"/>.</summary>
    /// <param name="slot">The slot.</param>
    /// <returns>The value.</returns>
    short GetInt16(int slot);

    /// <summary>Reads the slot as <see cref="int"/>.</summary>
    /// <param name="slot">The slot.</param>
    /// <returns>The value.</returns>
    int GetInt32(int slot);

    /// <summary>Reads the slot as <see cref="long"/>.</summary>
    /// <param name="slot">The slot.</param>
    /// <returns>The value.</returns>
    long GetInt64(int slot);

    /// <summary>Reads the slot as <see cref="double"/>.</summary>
    /// <param name="slot">The slot.</param>
    /// <returns>The value.</returns>
    double GetDouble(int slot);

    /// <summary>Reads the slot as <see cref="float"/>.</summary>
    /// <param name="slot">The slot.</param>
    /// <returns>The value.</returns>
    float GetSingle(int slot);

    /// <summary>Reads the slot as <see cref="decimal"/>.</summary>
    /// <param name="slot">The slot.</param>
    /// <returns>The value.</returns>
    decimal GetDecimal(int slot);

    /// <summary>Reads the slot as <see cref="bool"/>.</summary>
    /// <param name="slot">The slot.</param>
    /// <returns>The value.</returns>
    bool GetBoolean(int slot);

    /// <summary>Reads the slot as <see cref="byte"/>.</summary>
    /// <param name="slot">The slot.</param>
    /// <returns>The value.</returns>
    byte GetByte(int slot);

    /// <summary>Reads the slot as <see cref="DateTime"/>.</summary>
    /// <param name="slot">The slot.</param>
    /// <returns>The value.</returns>
    DateTime GetDateTime(int slot);

    /// <summary>Reads the slot as <see cref="DateTimeOffset"/>.</summary>
    /// <param name="slot">The slot.</param>
    /// <returns>The value.</returns>
    DateTimeOffset GetDateTimeOffset(int slot);

    /// <summary>Reads the slot as <see cref="DateOnly"/>.</summary>
    /// <param name="slot">The slot.</param>
    /// <returns>The value.</returns>
    DateOnly GetDateOnly(int slot);

    /// <summary>Reads the slot as <see cref="TimeOnly"/>.</summary>
    /// <param name="slot">The slot.</param>
    /// <returns>The value.</returns>
    TimeOnly GetTimeOnly(int slot);

    /// <summary>Reads the slot as <see cref="string"/>.</summary>
    /// <param name="slot">The slot.</param>
    /// <returns>The value.</returns>
    string GetString(int slot);

    /// <summary>Reads the slot as <c>byte[]</c>.</summary>
    /// <param name="slot">The slot.</param>
    /// <returns>The value.</returns>
    byte[] GetBytes(int slot);

    /// <summary>Reads the slot as an enum value in the model's storage format.</summary>
    /// <typeparam name="TEnum">The enum type.</typeparam>
    /// <param name="slot">The slot.</param>
    /// <returns>The value.</returns>
    TEnum GetEnum<TEnum>(int slot)
        where TEnum : struct, Enum;
}
