using Microsoft.Data.SqlClient;
using Frelis.SPO.Abstractions.Data;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Data;

using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Provider.SqlServer.Data;

/// <summary>Writes a row into the parameters of a <see cref="SqlCommand"/> by slot, in the stored types of <see cref="SqlServerValueConverter"/>.</summary>
/// <remarks>
/// The parameters are created once, when the writer is built, each with an explicit SQL type, the column's declared size and its
/// precision and scale (<see cref="SqlServerParameters"/>); a write only sets the value. The driver's parameter holds an
/// <see cref="object"/>, so a value type is boxed here, unlike on the other providers. A write to an absent slot is ignored. A value
/// of a CLR type the column does not store throws <see cref="InvalidCastException"/>.
/// </remarks>
internal sealed class SqlServerRowWriter : ISpoRowWriter
{
    private readonly SqlServerRowBinding _binding;
    private readonly SqlParameter?[] _parameters;

    // Fail closed: the command and its parameters are reused for the next row, so a bound slot the row code did not write would send
    // the previous row's value. Each write stamps its slot with the row's number; EndRow refuses a row with a slot left out.
    private readonly int[] _writtenInRow;
    private readonly int _bound;
    private int _row;
    private int _remaining;

    public SqlServerRowWriter(SqlCommand command, SqlServerRowBinding binding)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(binding);
        _binding = binding;
        _parameters = new SqlParameter?[binding.ParameterNames.Length];
        _writtenInRow = new int[_parameters.Length];
        for (var slot = 0; slot < _parameters.Length; slot++)
        {
            if (binding.ParameterNames[slot] is not { } name || binding.Columns[slot] is not { } column)
                continue;
            var parameter = SqlServerParameters.Create(name, column, binding.TextLength(slot));
            command.Parameters.Add(parameter);
            ParameterField.Bind(parameter, column);
            _parameters[slot] = parameter;
            _bound++;
        }
    }

    /// <summary>Starts a row: every bound slot must be written before <see cref="EndRow"/>.</summary>
    public void BeginRow()
    {
        _row++;
        _remaining = _bound;
    }

    /// <summary>Ends a row; throws when a bound slot was not written, so the statement never runs with a value of an earlier row.</summary>
    /// <exception cref="InvalidOperationException">A bound slot was not written. A framework or generator error, never an application error, so the message is not localised.</exception>
    public void EndRow()
    {
        if (_remaining != 0)
            throw new InvalidOperationException($"The row for table '{_binding.Table}' left {_remaining} bound column(s) unwritten; nothing was written.");
    }

    private void Mark(int slot)
    {
        if (_writtenInRow[slot] == _row)
            return;
        _writtenInRow[slot] = _row;
        _remaining--;
    }

    public void WriteNull(int slot)
    {
        if ((uint)slot >= (uint)_parameters.Length || _parameters[slot] is not { } typed)
            return;
        Mark(slot);
        typed.Value = DBNull.Value;
    }

    public void WriteGuid(int slot, Guid value)
    {
        if (Parameter(slot) is not { } parameter)
            return;
        if (_binding.Columns[slot] is { ExistingStorage: { } storage } existing)
        {
            parameter.Value = ExistingColumnValues.Write(value, existing, storage, _binding.Table);
            return;
        }
        Column(slot, SpoStorageType.Guid);
        parameter.Value = SqlServerGuids.ToStored(value);
    }

    public void WriteInt16(int slot, short value) => WriteInteger(slot, value);

    public void WriteInt32(int slot, int value) => WriteInteger(slot, value);

    public void WriteInt64(int slot, long value) => WriteInteger(slot, value);

    public void WriteByte(int slot, byte value) => WriteInteger(slot, value);

    public void WriteDouble(int slot, double value) => WriteReal(slot, value);

    public void WriteSingle(int slot, float value) => WriteReal(slot, value);

    public void WriteDecimal(int slot, decimal value)
    {
        if (Parameter(slot) is not { } parameter)
            return;
        if (_binding.Columns[slot] is { ExistingStorage: { } storage } existing)
        {
            parameter.Value = ExistingColumnValues.Write(value, existing, storage, _binding.Table);
            return;
        }
        var column = Column(slot, SpoStorageType.Decimal);
        // D-67: decimal(p, s) would round a value with too many fraction digits, so the declared size is checked and a value that does not fit is rejected.
        DecimalStorage.Validate(column, value, _binding.Table);
        parameter.Value = DecimalStorage.WithDeclaredScale(column, value);
    }

    public void WriteBoolean(int slot, bool value)
    {
        if (Parameter(slot) is not { } parameter)
            return;
        if (_binding.Columns[slot] is { ExistingStorage: { } storage } existing)
        {
            parameter.Value = ExistingColumnValues.Write(value, existing, storage, _binding.Table);
            return;
        }
        Column(slot, SpoStorageType.Boolean);
        parameter.Value = value;
    }

    public void WriteDateTime(int slot, DateTime value)
    {
        if (Parameter(slot) is not { } parameter)
            return;
        if (_binding.Columns[slot] is { ExistingStorage: { } storage } existing)
        {
            parameter.Value = ExistingColumnValues.Write(value, existing, storage, _binding.Table);
            return;
        }
        var column = Column(slot, SpoStorageType.DateTime);
        if (value.Kind != DateTimeKind.Utc)
            throw SpoValueException.DateTimeNotUtc(_binding.Table, column.Name);
        // datetime2(6) keeps microseconds: finer ticks cannot be stored exactly, so the value is rejected rather than rounded (D-52).
        if (value.Ticks % TimeSpan.TicksPerMicrosecond != 0)
            throw SpoValueException.DateTimeNotRepresentable(_binding.Table, column.Name);
        parameter.Value = value;
    }

    public void WriteDateTimeOffset(int slot, DateTimeOffset value)
    {
        if (Parameter(slot) is not { } parameter)
            return;
        var column = Column(slot, SpoStorageType.DateTimeOffset);
        // Exact or rejected: an offset would be lost, and sub-microsecond ticks cannot be stored (D-50).
        if (value.Offset != TimeSpan.Zero || value.Ticks % TimeSpan.TicksPerMicrosecond != 0)
            throw SpoValueException.DateTimeOffsetNotRepresentable(_binding.Table, column.Name);
        parameter.Value = value.UtcDateTime;
    }

    public void WriteDateOnly(int slot, DateOnly value)
    {
        if (Parameter(slot) is not { } parameter)
            return;
        Column(slot, SpoStorageType.DateOnly);
        parameter.Value = value;
    }

    public void WriteTimeOnly(int slot, TimeOnly value)
    {
        if (Parameter(slot) is not { } parameter)
            return;
        var column = Column(slot, SpoStorageType.TimeOnly);
        // time(6) keeps microseconds (ten 100-nanosecond ticks): finer ticks cannot be stored exactly, so the value is rejected rather than rounded (D-65).
        if (value.Ticks % 10 != 0)
            throw SpoValueException.TimeOnlyNotRepresentable(_binding.Table, column.Name);
        parameter.Value = value;
    }

    public void WriteString(int slot, string value)
    {
        if (Parameter(slot) is not { } parameter)
            return;
        if (_binding.Columns[slot] is { ExistingStorage: { } storage } existing)
        {
            RefuseLoneSurrogate(value, existing);
            parameter.Value = SqlServerParameters.CheckedExisting(ExistingColumnValues.Write(value, existing, storage, _binding.Table), _binding.Table, existing, _binding.TextLength(slot));
            return;
        }
        var column = Column(slot, SpoStorageType.String);
        RefuseLoneSurrogate(value, column);
        if (value.Contains('\0'))
            throw SpoValueException.TextContainsNul(_binding.Table, column.Name);
        // The driver would cut a longer text to the parameter's size without a word.
        parameter.Value = SqlServerParameters.Checked(value, _binding.Table, column, _binding.TextLength(slot));
    }

    // A database would store another character in place of a surrogate without its pair.
    private void RefuseLoneSurrogate(string value, SchemaColumn column)
    {
        if (UnicodeText.HasLoneSurrogate(value))
            throw SpoValueException.TextNotUnicode(_binding.Table, column.Name);
    }

    public void WriteBytes(int slot, byte[] value)
    {
        if (Parameter(slot) is not { } parameter)
            return;
        Column(slot, SpoStorageType.Binary);
        parameter.Value = value;
    }

    public void WriteEnum<TEnum>(int slot, TEnum value)
        where TEnum : struct, Enum
    {
        if (Parameter(slot) is not { } parameter)
            return;
        var column = _binding.Columns[slot]!;
        var number = SqlServerEnumBits<TEnum>.ToInt64(value);
        if (!column.EnumFormat.IsText())
        {
            // long- and uint-backed enums are stored as bigint (SchemaBuilder.StorageTypeOf), all others as int.
            if (column.StorageType == SpoStorageType.Int64)
                parameter.Value = number;
            else
                parameter.Value = checked((int)number);
            return;
        }
        // The value's number selects the member; a value that is no member is rejected, never stored as a guess (D-50).
        foreach (var member in column.EnumMembers ?? [])
        {
            if (member.Value == number)
            {
                parameter.Value = (string)Frelis.SPO.Core.Diagnostics.ValueMarks.Typed(member.Name, member.Name);
                return;
            }
        }
        throw SpoValueException.EnumValueUnknown(_binding.Table, column.Name);
    }

    private void WriteInteger(int slot, long value)
    {
        if (Parameter(slot) is not { } parameter)
            return;
        if (_binding.Columns[slot] is { ExistingStorage: { } storage } existing)
        {
            parameter.Value = ExistingColumnValues.Write(value, existing, storage, _binding.Table);
            return;
        }
        if (Column(slot, null).StorageType == SpoStorageType.Int64)
            parameter.Value = value;
        else
            parameter.Value = checked((int)value);
    }

    private void WriteReal(int slot, double value)
    {
        if (Parameter(slot) is not { } parameter)
            return;
        var column = Column(slot, SpoStorageType.Double);
        if (!double.IsFinite(value))
            throw SpoValueException.NumberNotStorable(_binding.Table, column.Name);
        parameter.Value = value;
    }

    private SqlParameter? Parameter(int slot)
    {
        if ((uint)slot >= (uint)_parameters.Length || _parameters[slot] is not { } typed)
            return null;
        Mark(slot);
        return typed;
    }

    // null = any integer storage type.
    private SchemaColumn Column(int slot, SpoStorageType? expected)
    {
        var column = _binding.Columns[slot]!;
        var ok = !column.EnumFormat.IsText()
            && (expected is null ? column.StorageType is SpoStorageType.Int32 or SpoStorageType.Int64 : column.StorageType == expected);
        return ok ? column : throw new InvalidCastException();
    }
}
