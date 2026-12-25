using System.Globalization;
using Microsoft.Data.Sqlite;
using Frelis.SPO.Abstractions.Data;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Diagnostics;

using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Provider.SQLite.Data;

/// <summary>Writes a row into the parameters of a <see cref="SqliteCommand"/> by slot, in the stored formats of <see cref="SqliteValueConverter"/>.</summary>
/// <remarks>
/// The typed parameters are created once, when the writer is built; a write only sets a value. A write to an absent slot is ignored.
/// A value of a CLR type the column does not store throws <see cref="InvalidCastException"/>. SQLite's driver takes a parameter value as
/// <see cref="object"/>, so the driver call still boxes a number; the conversion in this class does not.
/// </remarks>
internal sealed class SqliteRowWriter : ISpoRowWriter
{
    private const string UtcTextFormat = "yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'";
    private const string DateOnlyFormat = "yyyy-MM-dd";
    private const string TimeOnlyFormat = "HH:mm:ss.fffffff";

    private static readonly object True = 1L;
    private static readonly object False = 0L;

    private readonly SqliteRowBinding _binding;
    private readonly SqliteParameter?[] _parameters;

    // Fail closed: the command and its parameters are reused for the next row, so a bound slot the row code did not write would send
    // the previous row's value. Each write stamps its slot with the row's number; EndRow refuses a row with a slot left out.
    private readonly int[] _writtenInRow;
    private readonly int _bound;
    private int _row;
    private int _remaining;

    public SqliteRowWriter(SqliteCommand command, SqliteRowBinding binding)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(binding);
        _binding = binding;
        _parameters = new SqliteParameter?[binding.ParameterNames.Length];
        _writtenInRow = new int[_parameters.Length];
        for (var slot = 0; slot < _parameters.Length; slot++)
        {
            if (binding.ParameterNames[slot] is not { } name || binding.Columns[slot] is not { } column)
                continue;
            var parameter = command.CreateParameter();
            parameter.ParameterName = name;
            parameter.SqliteType = TypeOf(column);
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

    public void WriteNull(int slot)
    {
        if (Parameter(slot) is { } parameter)
            parameter.Value = DBNull.Value;
    }

    public void WriteGuid(int slot, Guid value)
    {
        if (Parameter(slot) is not { } parameter)
            return;
        var column = Column(slot, SpoStorageType.Guid);
        object stored = column.GuidFormat == SpoGuidFormat.TextLower
            ? value.ToString("D", CultureInfo.InvariantCulture)
            : value.ToByteArray(bigEndian: true);
        parameter.Value = ValueMarks.Enabled ? ValueMarks.Typed(stored, value) : stored;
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
        if (column.DecimalFormat == SpoDecimalFormat.ScaledInteger)
        {
            parameter.Value = DecimalStorage.ToScaledInteger(column, value, _binding.Table);
            return;
        }
        DecimalStorage.Validate(column, value, _binding.Table);
        SetTyped(parameter, DecimalStorage.WithDeclaredScale(column, value).ToString(CultureInfo.InvariantCulture), value);
    }

    public void WriteBoolean(int slot, bool value)
    {
        if (Parameter(slot) is not { } parameter)
            return;
        Column(slot, SpoStorageType.Boolean);
        parameter.Value = value ? True : False;
    }

    public void WriteDateTime(int slot, DateTime value)
    {
        if (Parameter(slot) is not { } parameter)
            return;
        // A configured TextUtc column keeps its six-digit write format and microsecond check; another model reads it with that format.
        if (_binding.Columns[slot] is { ExistingStorage: { } storage, DateTimeFormat: not SpoDateTimeFormat.TextUtc } existing)
        {
            parameter.Value = ExistingColumnValues.Write(value, existing, storage, _binding.Table);
            return;
        }
        var column = Column(slot, SpoStorageType.DateTime);
        if (value.Kind != DateTimeKind.Utc)
            throw SpoValueException.DateTimeNotUtc(_binding.Table, column.Name);
        if (column.DateTimeFormat != SpoDateTimeFormat.TextUtc)
        {
            parameter.Value = value.Ticks;
            return;
        }
        // Sub-microsecond ticks cannot be stored exactly, so the value is rejected rather than rounded (D-52).
        if (value.Ticks % TimeSpan.TicksPerMicrosecond != 0)
            throw SpoValueException.DateTimeNotRepresentable(_binding.Table, column.Name);
        SetTyped(parameter, value.ToString(UtcTextFormat, CultureInfo.InvariantCulture), value);
    }

    public void WriteDateTimeOffset(int slot, DateTimeOffset value)
    {
        if (Parameter(slot) is not { } parameter)
            return;
        var column = Column(slot, SpoStorageType.DateTimeOffset);
        if (column.DateTimeOffsetFormat != SpoDateTimeOffsetFormat.TextUtc)
        {
            SetTyped(parameter, value.ToString("o", CultureInfo.InvariantCulture), value);
            return;
        }
        // Exact or rejected: an offset would be lost, and sub-microsecond ticks cannot be stored (D-50).
        if (value.Offset != TimeSpan.Zero || value.Ticks % TimeSpan.TicksPerMicrosecond != 0)
            throw SpoValueException.DateTimeOffsetNotRepresentable(_binding.Table, column.Name);
        SetTyped(parameter, value.ToString(UtcTextFormat, CultureInfo.InvariantCulture), value);
    }

    public void WriteDateOnly(int slot, DateOnly value)
    {
        if (Parameter(slot) is not { } parameter)
            return;
        Column(slot, SpoStorageType.DateOnly);
        SetTyped(parameter, value.ToString(DateOnlyFormat, CultureInfo.InvariantCulture), value);
    }

    public void WriteTimeOnly(int slot, TimeOnly value)
    {
        if (Parameter(slot) is not { } parameter)
            return;
        Column(slot, SpoStorageType.TimeOnly);
        SetTyped(parameter, value.ToString(TimeOnlyFormat, CultureInfo.InvariantCulture), value);
    }

    public void WriteString(int slot, string value)
    {
        if (Parameter(slot) is not { } parameter)
            return;
        var column = Column(slot, SpoStorageType.String);
        // A database would store another character in place of a surrogate without its pair.
        if (UnicodeText.HasLoneSurrogate(value))
            throw SpoValueException.TextNotUnicode(_binding.Table, column.Name);
        parameter.Value = value;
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
        var number = SqliteEnumBits<TEnum>.ToInt64(value);
        if (!column.EnumFormat.IsText())
        {
            parameter.Value = number;
            return;
        }
        // The value's number selects the member; a value that is no member is rejected, never stored as a guess (D-50).
        foreach (var member in column.EnumMembers ?? [])
        {
            if (member.Value == number)
            {
                parameter.Value = ValueMarks.Typed(member.Name, member.Name);
                return;
            }
        }
        throw SpoValueException.EnumValueUnknown(_binding.Table, column.Name);
    }

    // Card P1.F23.4: a number or date stored as text keeps what it stands for, for a layer that shows values.
    private static void SetTyped<TValue>(SqliteParameter parameter, string stored, TValue value)
        where TValue : struct => parameter.Value = ValueMarks.Enabled ? ValueMarks.Typed(stored, value) : stored;

    private void WriteInteger(int slot, long value)
    {
        if (Parameter(slot) is not { } parameter)
            return;
        var column = _binding.Columns[slot]!;
        if (column.StorageType is not (SpoStorageType.Int32 or SpoStorageType.Int64))
            throw new InvalidCastException();
        parameter.Value = value;
    }

    private void WriteReal(int slot, double value)
    {
        if (Parameter(slot) is not { } parameter)
            return;
        var column = Column(slot, SpoStorageType.Double);
        // SQLite stores NaN as NULL, so the driver refuses it with an untyped error.
        if (double.IsNaN(value))
            throw SpoValueException.NumberNotStorable(_binding.Table, column.Name);
        parameter.Value = value;
    }

    private SqliteParameter? Parameter(int slot)
    {
        if ((uint)slot >= (uint)_parameters.Length || _parameters[slot] is not { } parameter)
            return null;
        if (_writtenInRow[slot] != _row)
        {
            _writtenInRow[slot] = _row;
            _remaining--;
        }

        return parameter;
    }

    private SchemaColumn Column(int slot, SpoStorageType expected)
    {
        var column = _binding.Columns[slot]!;
        return column.StorageType == expected && !column.EnumFormat.IsText() ? column : throw new InvalidCastException();
    }

    internal static SqliteType TypeOf(SchemaColumn column)
    {
        if (column.ExistingStorage is { } storage)
            return storage.Kind is ExistingColumnKind.SqliteInteger or ExistingColumnKind.SqliteScaledDecimal ? SqliteType.Integer : SqliteType.Text;
        if (column.EnumFormat.IsText())
            return SqliteType.Text;
        return column.StorageType switch
        {
            SpoStorageType.Boolean or SpoStorageType.Int32 or SpoStorageType.Int64 => SqliteType.Integer,
            SpoStorageType.Decimal => column.DecimalFormat == SpoDecimalFormat.ScaledInteger ? SqliteType.Integer : SqliteType.Text,
            SpoStorageType.Double => SqliteType.Real,
            SpoStorageType.String or SpoStorageType.DateTimeOffset or SpoStorageType.DateOnly or SpoStorageType.TimeOnly => SqliteType.Text,
            SpoStorageType.Guid => column.GuidFormat == SpoGuidFormat.TextLower ? SqliteType.Text : SqliteType.Blob,
            SpoStorageType.DateTime => column.DateTimeFormat == SpoDateTimeFormat.TextUtc ? SqliteType.Text : SqliteType.Integer,
            SpoStorageType.Binary => SqliteType.Blob,
            _ => throw new ArgumentOutOfRangeException(nameof(column)),
        };
    }
}
