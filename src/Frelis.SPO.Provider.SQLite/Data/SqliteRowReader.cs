using System.Globalization;
using Microsoft.Data.Sqlite;
using Frelis.SPO.Abstractions.Data;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Data;

namespace Frelis.SPO.Provider.SQLite.Data;

/// <summary>Reads a row from a <see cref="SqliteDataReader"/> by slot with typed getters, in the stored formats of <see cref="SqliteValueConverter"/>.</summary>
/// <remarks>Create it once per table and result set, move the data reader with <see cref="Attach"/>. A NULL read by a typed getter is <c>SPO1075</c>, never a driver cast error.</remarks>
internal sealed class SqliteRowReader(SqliteRowBinding binding) : ISpoRowReader
{
    private const string UtcTextFormat = "yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'";
    private const string DateOnlyFormat = "yyyy-MM-dd";
    private const string TimeOnlyFormat = "HH:mm:ss.fffffff";

    private SqliteDataReader? _reader;

    public void Attach(SqliteDataReader reader) => _reader = reader;

    public bool IsPresent(int slot) => (uint)slot < (uint)binding.Ordinals.Length && binding.Ordinals[slot] >= 0;

    public bool IsNull(int slot) => _reader!.IsDBNull(binding.Ordinals[slot]);

    public Guid GetGuid(int slot)
    {
        try
        {
            if (binding.Columns[slot] is { ExistingStorage: { } storage } existing)
                return (Guid)ExistingColumnValues.Read(_reader!, binding.Ordinals[slot], existing, storage, binding.Table);
            var (column, ordinal) = Locate(slot);
            return column.GuidFormat == SpoGuidFormat.TextLower
                ? Guid.Parse(_reader!.GetString(ordinal))
                : new Guid(_reader!.GetFieldValue<byte[]>(ordinal), bigEndian: true);
        }
        catch (Exception ex) when (IsNullRead(ex, slot))
        {
            throw NullIn(slot);
        }
    }

    public short GetInt16(int slot)
    {
        try
        {
            var (_, ordinal) = Locate(slot);
            return checked((short)_reader!.GetInt64(ordinal));
        }
        catch (Exception ex) when (IsNullRead(ex, slot))
        {
            throw NullIn(slot);
        }
    }

    public int GetInt32(int slot)
    {
        try
        {
            if (binding.Columns[slot] is { ExistingStorage: { } storage } existing)
                return (int)ExistingColumnValues.Read(_reader!, binding.Ordinals[slot], existing, storage, binding.Table);
            var (_, ordinal) = Locate(slot);
            return checked((int)_reader!.GetInt64(ordinal));
        }
        catch (Exception ex) when (IsNullRead(ex, slot))
        {
            throw NullIn(slot);
        }
    }

    public long GetInt64(int slot)
    {
        try
        {
            if (binding.Columns[slot] is { ExistingStorage: { } storage } existing)
                return (long)ExistingColumnValues.Read(_reader!, binding.Ordinals[slot], existing, storage, binding.Table);
            var (column, ordinal) = Locate(slot);
            // D-135: a legacy lock counter reads as the long Version, NULL as 0.
            return column.IsLockCounter && _reader!.IsDBNull(ordinal) ? 0 : _reader!.GetInt64(ordinal);
        }
        catch (Exception ex) when (IsNullRead(ex, slot))
        {
            throw NullIn(slot);
        }
    }

    public double GetDouble(int slot)
    {
        try
        {
            var (_, ordinal) = Locate(slot);
            return _reader!.GetDouble(ordinal);
        }
        catch (Exception ex) when (IsNullRead(ex, slot))
        {
            throw NullIn(slot);
        }
    }

    public float GetSingle(int slot)
    {
        try
        {
            var (_, ordinal) = Locate(slot);
            return (float)_reader!.GetDouble(ordinal);
        }
        catch (Exception ex) when (IsNullRead(ex, slot))
        {
            throw NullIn(slot);
        }
    }

    public decimal GetDecimal(int slot)
    {
        try
        {
            if (binding.Columns[slot] is { ExistingStorage: { } storage } existing)
                return (decimal)ExistingColumnValues.Read(_reader!, binding.Ordinals[slot], existing, storage, binding.Table);
            var (column, ordinal) = Locate(slot);
            return column.DecimalFormat == SpoDecimalFormat.ScaledInteger
                ? DecimalStorage.FromScaledInteger(column, _reader!.GetInt64(ordinal))
                : decimal.Parse(_reader!.GetString(ordinal), NumberStyles.Number, CultureInfo.InvariantCulture);
        }
        catch (Exception ex) when (IsNullRead(ex, slot))
        {
            throw NullIn(slot);
        }
    }

    public bool GetBoolean(int slot)
    {
        try
        {
            if (binding.Columns[slot] is { ExistingStorage: { } storage } existing)
                return (bool)ExistingColumnValues.Read(_reader!, binding.Ordinals[slot], existing, storage, binding.Table);
            var (column, ordinal) = Locate(slot);
            // D-135: a legacy delete marker reads as the bool IsDeleted, "it has a value".
            return column.IsDeleteMarker ? !_reader!.IsDBNull(ordinal) : _reader!.GetInt64(ordinal) != 0;
        }
        catch (Exception ex) when (IsNullRead(ex, slot))
        {
            throw NullIn(slot);
        }
    }

    public byte GetByte(int slot)
    {
        try
        {
            var (_, ordinal) = Locate(slot);
            return checked((byte)_reader!.GetInt64(ordinal));
        }
        catch (Exception ex) when (IsNullRead(ex, slot))
        {
            throw NullIn(slot);
        }
    }

    public DateTime GetDateTime(int slot)
    {
        try
        {
            if (binding.Columns[slot] is { ExistingStorage: { } storage } existing)
                return (DateTime)ExistingColumnValues.Read(_reader!, binding.Ordinals[slot], existing, storage, binding.Table);
            var (column, ordinal) = Locate(slot);
            // D-135: the unknown audit time of a legacy-mapped class reads as default(DateTime).
            if (column.IsLegacyAuditTime && _reader!.IsDBNull(ordinal))
                return DateTime.SpecifyKind(default, DateTimeKind.Utc);
            return column.DateTimeFormat == SpoDateTimeFormat.TextUtc
                ? DateTime.ParseExact(_reader!.GetString(ordinal), UtcTextFormat, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal)
                : new DateTime(_reader!.GetInt64(ordinal), DateTimeKind.Utc);
        }
        catch (Exception ex) when (IsNullRead(ex, slot))
        {
            throw NullIn(slot);
        }
    }

    public DateTimeOffset GetDateTimeOffset(int slot)
    {
        try
        {
            var (column, ordinal) = Locate(slot);
            return column.DateTimeOffsetFormat == SpoDateTimeOffsetFormat.TextUtc
                ? DateTimeOffset.ParseExact(_reader!.GetString(ordinal), UtcTextFormat, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal)
                : DateTimeOffset.Parse(_reader!.GetString(ordinal), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
        }
        catch (Exception ex) when (IsNullRead(ex, slot))
        {
            throw NullIn(slot);
        }
    }

    // Exact or rejected: the text must be the canonical form, so a value that parses to a different text is malformed (D-65).
    public DateOnly GetDateOnly(int slot)
    {
        try
        {
            var (column, ordinal) = Locate(slot);
            var stored = _reader!.GetString(ordinal);
            return DateOnly.TryParseExact(stored, DateOnlyFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
                && date.ToString(DateOnlyFormat, CultureInfo.InvariantCulture) == stored
                    ? date
                    : throw SpoValueException.StoredValueInvalid(binding.Table, column.Name);
        }
        catch (Exception ex) when (IsNullRead(ex, slot))
        {
            throw NullIn(slot);
        }
    }

    public TimeOnly GetTimeOnly(int slot)
    {
        try
        {
            var (column, ordinal) = Locate(slot);
            var stored = _reader!.GetString(ordinal);
            return TimeOnly.TryParseExact(stored, TimeOnlyFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)
                && time.ToString(TimeOnlyFormat, CultureInfo.InvariantCulture) == stored
                    ? time
                    : throw SpoValueException.StoredValueInvalid(binding.Table, column.Name);
        }
        catch (Exception ex) when (IsNullRead(ex, slot))
        {
            throw NullIn(slot);
        }
    }

    public string GetString(int slot)
    {
        try
        {
            if (binding.Columns[slot] is { ExistingStorage: { } storage } existing)
                return (string)ExistingColumnValues.Read(_reader!, binding.Ordinals[slot], existing, storage, binding.Table);
            var (_, ordinal) = Locate(slot);
            return _reader!.GetString(ordinal);
        }
        catch (Exception ex) when (IsNullRead(ex, slot))
        {
            throw NullIn(slot);
        }
    }

    public byte[] GetBytes(int slot)
    {
        try
        {
            var (_, ordinal) = Locate(slot);
            return _reader!.GetFieldValue<byte[]>(ordinal);
        }
        catch (Exception ex) when (IsNullRead(ex, slot))
        {
            throw NullIn(slot);
        }
    }

    public TEnum GetEnum<TEnum>(int slot)
        where TEnum : struct, Enum
    {
        try
        {
            var (column, ordinal) = Locate(slot);
            if (!column.EnumFormat.IsText())
                return SqliteEnumBits<TEnum>.FromInt64(_reader!.GetInt64(ordinal));
            var stored = _reader!.GetString(ordinal);
            foreach (var member in column.EnumMembers ?? [])
            {
                if (string.Equals(member.Name, stored, StringComparison.Ordinal))
                    return SqliteEnumBits<TEnum>.FromInt64(member.Value);
            }
            throw SpoValueException.EnumValueUnknown(binding.Table, column.Name);
        }
        catch (Exception ex) when (IsNullRead(ex, slot))
        {
            throw NullIn(slot);
        }
    }

    private (SchemaColumn Column, int Ordinal) Locate(int slot) => (binding.Columns[slot]!, binding.Ordinals[slot]);

    // The driver's typed getters throw on NULL (InvalidOperationException; checked against the driver in the tests), so the common path
    // pays no IsDBNull call. Only such an exception for a column that really is NULL becomes SPO1075; anything else stays what it is.
    private bool IsNullRead(Exception ex, int slot) => ex is InvalidOperationException or InvalidCastException && _reader!.IsDBNull(binding.Ordinals[slot]);

    private SpoValueException NullIn(int slot) => SpoValueException.NullInNotNull(binding.Table, binding.Columns[slot]!.Name);
}
