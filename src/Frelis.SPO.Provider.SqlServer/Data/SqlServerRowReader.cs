using System.Globalization;
using Microsoft.Data.SqlClient;
using Frelis.SPO.Abstractions.Data;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Data;

namespace Frelis.SPO.Provider.SqlServer.Data;

/// <summary>Reads a row from an <see cref="SqlDataReader"/> by slot with typed getters, in the stored types of <see cref="SqlServerValueConverter"/>.</summary>
/// <remarks>Create it once per table and result set, move the data reader with <see cref="Attach"/>. A NULL read by a typed getter is <c>SPO1075</c>, never a driver cast error.</remarks>
internal sealed class SqlServerRowReader(SqlServerRowBinding binding) : ISpoRowReader
{
    private SqlDataReader? _reader;

    public void Attach(SqlDataReader reader) => _reader = reader;

    public bool IsPresent(int slot) => (uint)slot < (uint)binding.Ordinals.Length && binding.Ordinals[slot] >= 0;

    public bool IsNull(int slot) => _reader!.IsDBNull(binding.Ordinals[slot]);

    public Guid GetGuid(int slot)
    {
        var o = binding.Ordinals[slot];
        try
        {
            if (binding.Columns[slot] is { ExistingStorage: { } storage } existing)
                return (Guid)ExistingColumnValues.Read(_reader!, binding.Ordinals[slot], existing, storage, binding.Table);
            return SqlServerGuids.FromStored(_reader!.GetGuid(o));
        }
        catch (Exception ex) when (IsNullRead(ex, o))
        {
            throw NullIn(slot);
        }
    }

    public short GetInt16(int slot)
    {
        var o = binding.Ordinals[slot];
        try
        {
            return checked((short)_reader!.GetInt32(o));
        }
        catch (Exception ex) when (IsNullRead(ex, o))
        {
            throw NullIn(slot);
        }
    }

    public int GetInt32(int slot)
    {
        var o = binding.Ordinals[slot];
        try
        {
            if (binding.Columns[slot] is { ExistingStorage: { } storage } existing)
                return (int)ExistingColumnValues.Read(_reader!, binding.Ordinals[slot], existing, storage, binding.Table);
            return _reader!.GetInt32(o);
        }
        catch (Exception ex) when (IsNullRead(ex, o))
        {
            throw NullIn(slot);
        }
    }

    public long GetInt64(int slot)
    {
        var o = binding.Ordinals[slot];
        try
        {
            if (binding.Columns[slot] is { ExistingStorage: { } storage } existing)
                return (long)ExistingColumnValues.Read(_reader!, binding.Ordinals[slot], existing, storage, binding.Table);
            return _reader!.GetInt64(o);
        }
        catch (Exception ex) when (IsNullRead(ex, o))
        {
            throw NullIn(slot);
        }
    }

    public double GetDouble(int slot)
    {
        var o = binding.Ordinals[slot];
        try
        {
            return _reader!.GetDouble(o);
        }
        catch (Exception ex) when (IsNullRead(ex, o))
        {
            throw NullIn(slot);
        }
    }

    public float GetSingle(int slot)
    {
        var o = binding.Ordinals[slot];
        try
        {
            return (float)_reader!.GetDouble(o);
        }
        catch (Exception ex) when (IsNullRead(ex, o))
        {
            throw NullIn(slot);
        }
    }

    public decimal GetDecimal(int slot)
    {
        var o = binding.Ordinals[slot];
        try
        {
            if (binding.Columns[slot] is { ExistingStorage: { } storage } existing)
                return (decimal)ExistingColumnValues.Read(_reader!, binding.Ordinals[slot], existing, storage, binding.Table);
            return _reader!.GetDecimal(o);
        }
        catch (Exception ex) when (IsNullRead(ex, o))
        {
            throw NullIn(slot);
        }
    }

    public bool GetBoolean(int slot)
    {
        var o = binding.Ordinals[slot];
        try
        {
            if (binding.Columns[slot] is { ExistingStorage: { } storage } existing)
                return (bool)ExistingColumnValues.Read(_reader!, binding.Ordinals[slot], existing, storage, binding.Table);
            return _reader!.GetBoolean(o);
        }
        catch (Exception ex) when (IsNullRead(ex, o))
        {
            throw NullIn(slot);
        }
    }

    public byte GetByte(int slot)
    {
        var o = binding.Ordinals[slot];
        try
        {
            return checked((byte)_reader!.GetInt32(o));
        }
        catch (Exception ex) when (IsNullRead(ex, o))
        {
            throw NullIn(slot);
        }
    }

    public DateTime GetDateTime(int slot)
    {
        var o = binding.Ordinals[slot];
        try
        {
            if (binding.Columns[slot] is { ExistingStorage: { } storage } existing)
                return (DateTime)ExistingColumnValues.Read(_reader!, binding.Ordinals[slot], existing, storage, binding.Table);
            return DateTime.SpecifyKind(_reader!.GetDateTime(o), DateTimeKind.Utc);
        }
        catch (Exception ex) when (IsNullRead(ex, o))
        {
            throw NullIn(slot);
        }
    }

    public DateTimeOffset GetDateTimeOffset(int slot)
    {
        var o = binding.Ordinals[slot];
        try
        {
            return new(DateTime.SpecifyKind(_reader!.GetDateTime(o), DateTimeKind.Utc));
        }
        catch (Exception ex) when (IsNullRead(ex, o))
        {
            throw NullIn(slot);
        }
    }

    public DateOnly GetDateOnly(int slot)
    {
        var o = binding.Ordinals[slot];
        try
        {
            return _reader!.GetFieldValue<DateOnly>(o);
        }
        catch (Exception ex) when (IsNullRead(ex, o))
        {
            throw NullIn(slot);
        }
    }

    public TimeOnly GetTimeOnly(int slot)
    {
        var o = binding.Ordinals[slot];
        try
        {
            return _reader!.GetFieldValue<TimeOnly>(o);
        }
        catch (Exception ex) when (IsNullRead(ex, o))
        {
            throw NullIn(slot);
        }
    }

    public string GetString(int slot)
    {
        var o = binding.Ordinals[slot];
        try
        {
            if (binding.Columns[slot] is { ExistingStorage: { } storage } existing)
                return (string)ExistingColumnValues.Read(_reader!, binding.Ordinals[slot], existing, storage, binding.Table);
            return _reader!.GetString(o);
        }
        catch (Exception ex) when (IsNullRead(ex, o))
        {
            throw NullIn(slot);
        }
    }

    public byte[] GetBytes(int slot)
    {
        var o = binding.Ordinals[slot];
        try
        {
            return _reader!.GetFieldValue<byte[]>(o);
        }
        catch (Exception ex) when (IsNullRead(ex, o))
        {
            throw NullIn(slot);
        }
    }

    public TEnum GetEnum<TEnum>(int slot)
        where TEnum : struct, Enum
    {
        var ordinal = binding.Ordinals[slot];
        var column = binding.Columns[slot]!;
        try
        {
            return ReadEnum<TEnum>(column, ordinal);
        }
        catch (Exception ex) when (IsNullRead(ex, ordinal))
        {
            throw NullIn(slot);
        }
    }

    private TEnum ReadEnum<TEnum>(SchemaColumn column, int ordinal)
        where TEnum : struct, Enum
    {
        if (!column.EnumFormat.IsText())
            return SqlServerEnumBits<TEnum>.FromInt64(column.StorageType == SpoStorageType.Int64 ? _reader!.GetInt64(ordinal) : _reader!.GetInt32(ordinal));
        var stored = _reader!.GetString(ordinal);
        foreach (var member in column.EnumMembers ?? [])
        {
            if (string.Equals(member.Name, stored, StringComparison.Ordinal))
                return SqlServerEnumBits<TEnum>.FromInt64(member.Value);
        }
        throw SpoValueException.EnumValueUnknown(binding.Table, column.Name);
    }

    // SqlClient throws SqlNullValueException (a SqlTypeException, not an InvalidOperationException) on NULL. Typed getters of the driver throw on NULL, so the common path pays no IsDBNull call. Only a driver cast or null-value exception
    // for a column that really is NULL becomes SPO1075; any other failure stays what it is (fail closed, no misreported type error).
    private bool IsNullRead(Exception ex, int ordinal) => ex is InvalidCastException or InvalidOperationException or System.Data.SqlTypes.SqlTypeException && _reader!.IsDBNull(ordinal);

    private SpoValueException NullIn(int slot) => SpoValueException.NullInNotNull(binding.Table, binding.Columns[slot]!.Name);
}
