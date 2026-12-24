using System.Globalization;
using Microsoft.Data.Sqlite;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Diagnostics;

namespace Frelis.SPO.Provider.SQLite.Data;

/// <summary>Converts between CLR values and the stored SQLite formats of D-44 and D-50.</summary>
/// <remarks>
/// Guid = 16-byte big-endian BLOB, or lower-case text with <see cref="SpoGuidFormat.TextLower"/>; decimal = invariant TEXT with scale
/// kept, or the value times 10^scale as INTEGER with <see cref="SpoDecimalFormat.ScaledInteger"/> (D-67); DateTime = UTC ticks (a non-UTC value fails); DateTimeOffset = round-trip text, or UTC text with
/// <see cref="SpoDateTimeOffsetFormat.TextUtc"/> (D-50); enum = integer, or the camelCase member name with
/// <see cref="SpoEnumFormat.TextCamelCase"/>; bool = 0/1; DateOnly = TEXT <c>yyyy-MM-dd</c>, TimeOnly = TEXT <c>HH:mm:ss.fffffff</c> (D-65).
/// A stored date or time that is not exactly that text stops the read with <c>SPO1036</c>. A value of the wrong CLR type
/// throws <see cref="InvalidCastException"/>. The format comes from the column, so one code path serves every format.
/// </remarks>
internal static class SqliteValueConverter
{
    private const string UtcTextFormat = "yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'";

    // Fixed width, so text order is value order and both are queryable (D-65).
    private const string DateOnlyFormat = "yyyy-MM-dd";
    private const string TimeOnlyFormat = "HH:mm:ss.fffffff";

    public static object ToStored(SchemaColumn column, object? value, string table)
    {
        UnicodeText.Refuse(value, table, column.Name);
        if (column.ExistingStorage is { } storage)
            return value is null ? DBNull.Value : ExistingColumnValues.Write(value, column, storage, table);
        if (value is null)
            return DBNull.Value;
        // D-135: the unknown time of a legacy-mapped class goes back as the NULL it was read from.
        if (column.IsLegacyAuditTime && value is DateTime { Ticks: 0 })
            return DBNull.Value;
        // D-135: the long Version into the integer column of a legacy lock counter; past its range the save fails. As a compared value
        // (a column of type Int64) it stays a long.
        if (column.IsLockCounter)
        {
            var number = Convert.ToInt64(value, CultureInfo.InvariantCulture);
            return column.StorageType == SpoStorageType.Int32 ? (long)checked((int)number) : number;
        }
        if (column.EnumFormat.IsText())
        {
            var name = EnumToStored(column, value, table);
            return ValueMarks.Typed(name, name);
        }
        var stored = Converted(column, value, table);
        // Card P1.F23.4: a Guid, number or date whose stored form is a blob or text is told apart from other blobs and texts.
        return ValueMarks.Enabled && stored is string or byte[] && column.StorageType is not (SpoStorageType.String or SpoStorageType.Binary)
            ? ValueMarks.Typed(stored, value)
            : stored;
    }

    private static object Converted(SchemaColumn column, object value, string table)
    {
        return column.StorageType switch
        {
            SpoStorageType.Boolean => (bool)value ? 1L : 0L,
            SpoStorageType.Int32 => (long)(int)value,
            SpoStorageType.Int64 => (long)value,
            SpoStorageType.Decimal => DecimalToStored(column, (decimal)value, table),
            SpoStorageType.Double => (double)value is var number && double.IsNaN(number)
                ? throw SpoValueException.NumberNotStorable(table, column.Name)
                : number,
            SpoStorageType.String => (string)value,
            SpoStorageType.Guid => GuidToStored((Guid)value, column.GuidFormat),
            SpoStorageType.DateTime => ((DateTime)value) is { Kind: DateTimeKind.Utc } utc
                ? column.DateTimeFormat == SpoDateTimeFormat.TextUtc ? UtcText(utc, table, column.Name) : utc.Ticks
                : throw SpoValueException.DateTimeNotUtc(table, column.Name),
            SpoStorageType.DateTimeOffset => column.DateTimeOffsetFormat == SpoDateTimeOffsetFormat.TextUtc
                ? UtcText((DateTimeOffset)value, table, column.Name)
                : ((DateTimeOffset)value).ToString("o", CultureInfo.InvariantCulture),
            SpoStorageType.Binary => (byte[])value,
            SpoStorageType.DateOnly => ((DateOnly)value).ToString(DateOnlyFormat, CultureInfo.InvariantCulture),
            SpoStorageType.TimeOnly => ((TimeOnly)value).ToString(TimeOnlyFormat, CultureInfo.InvariantCulture),
            _ => throw new ArgumentOutOfRangeException(nameof(column)),
        };
    }

    // A grouped average that is not a number comes as the text 'NaN' (#557), which reads as 0 as a number.
    private static double Double(SqliteDataReader reader, int ordinal)
    {
        var value = reader.GetDouble(ordinal);
        return value == 0 && reader.GetFieldType(ordinal) == typeof(string) && reader.GetString(ordinal) == "NaN" ? double.NaN : value;
    }

    public static object? FromStored(SchemaColumn column, string table, SqliteDataReader reader, int ordinal)
    {
        // D-135: a legacy delete marker reads as the bool IsDeleted, "it has a value".
        if (column.IsDeleteMarker)
            return !reader.IsDBNull(ordinal);
        // D-135: the unknown audit time of a legacy-mapped class reads as default(DateTime).
        if (column.IsLegacyAuditTime && reader.IsDBNull(ordinal))
            return DateTime.SpecifyKind(default, DateTimeKind.Utc);
        // D-135: a legacy lock counter reads as the long Version, NULL as 0.
        if (column.IsLockCounter)
            return reader.IsDBNull(ordinal) ? 0L : (object)reader.GetInt64(ordinal);
        if (reader.IsDBNull(ordinal))
            return null;
        if (column.ExistingStorage is { } storage)
            return ExistingColumnValues.Read(reader, ordinal, column, storage, table);
        if (column.EnumFormat.IsText())
            return EnumFromStored(column, table, reader.GetString(ordinal));
        return column.StorageType switch
        {
            SpoStorageType.Boolean => reader.GetInt64(ordinal) != 0,
            SpoStorageType.Int32 => checked((int)reader.GetInt64(ordinal)),
            SpoStorageType.Int64 => reader.GetInt64(ordinal),
            SpoStorageType.Decimal => column.DecimalFormat == SpoDecimalFormat.ScaledInteger
                ? DecimalStorage.FromScaledInteger(column, reader.GetInt64(ordinal))
                : decimal.Parse(reader.GetString(ordinal), NumberStyles.Number, CultureInfo.InvariantCulture),
            SpoStorageType.Double => Double(reader, ordinal),
            SpoStorageType.String => reader.GetString(ordinal),
            SpoStorageType.Guid => column.GuidFormat == SpoGuidFormat.TextLower
                ? Guid.Parse(reader.GetString(ordinal))
                : new Guid((byte[])reader.GetValue(ordinal), bigEndian: true),
            SpoStorageType.DateTime => column.DateTimeFormat == SpoDateTimeFormat.TextUtc
                ? DateTime.ParseExact(reader.GetString(ordinal), UtcTextFormat, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal)
                : new DateTime(reader.GetInt64(ordinal), DateTimeKind.Utc),
            SpoStorageType.DateTimeOffset => column.DateTimeOffsetFormat == SpoDateTimeOffsetFormat.TextUtc
                ? DateTimeOffset.ParseExact(reader.GetString(ordinal), UtcTextFormat, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal)
                : DateTimeOffset.Parse(reader.GetString(ordinal), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
            SpoStorageType.Binary => (byte[])reader.GetValue(ordinal),
            SpoStorageType.DateOnly => ParseDateOnly(reader.GetString(ordinal), table, column.Name),
            SpoStorageType.TimeOnly => ParseTimeOnly(reader.GetString(ordinal), table, column.Name),
            _ => throw new ArgumentOutOfRangeException(nameof(column)),
        };
    }

    // D-67: the declared size is checked on every format; a scaled integer is the value times 10^scale, text keeps the declared scale.
    private static object DecimalToStored(SchemaColumn column, decimal value, string table)
    {
        if (column.DecimalFormat == SpoDecimalFormat.ScaledInteger)
            return DecimalStorage.ToScaledInteger(column, value, table);
        DecimalStorage.Validate(column, value, table);
        return DecimalStorage.WithDeclaredScale(column, value).ToString(CultureInfo.InvariantCulture);
    }

    // Exact or rejected: the text must be the canonical form, so a value that parses to a different text is malformed (D-65).
    private static DateOnly ParseDateOnly(string stored, string table, string column) =>
        DateOnly.TryParseExact(stored, DateOnlyFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            && date.ToString(DateOnlyFormat, CultureInfo.InvariantCulture) == stored
                ? date
                : throw SpoValueException.StoredValueInvalid(table, column);

    private static TimeOnly ParseTimeOnly(string stored, string table, string column) =>
        TimeOnly.TryParseExact(stored, TimeOnlyFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)
            && time.ToString(TimeOnlyFormat, CultureInfo.InvariantCulture) == stored
                ? time
                : throw SpoValueException.StoredValueInvalid(table, column);

    // The value's number selects the member; a value that is no member is rejected, never stored as a guess (D-50).
    private static string EnumToStored(SchemaColumn column, object value, string table)
    {
        var number = Convert.ToInt64(value, CultureInfo.InvariantCulture);
        foreach (var member in column.EnumMembers ?? [])
        {
            if (member.Value == number)
                return member.Name;
        }
        throw SpoValueException.EnumValueUnknown(table, column.Name);
    }

    // Read the name back through the generated members, never through reflection; a name that is no member stops the read.
    private static object EnumFromStored(SchemaColumn column, string table, string stored)
    {
        foreach (var member in column.EnumMembers ?? [])
        {
            if (string.Equals(member.Name, stored, StringComparison.Ordinal))
                return column.StorageType == SpoStorageType.Int32 ? (object)checked((int)member.Value) : member.Value; // cast: a bare ternary would widen to long
        }
        throw SpoValueException.EnumValueUnknown(table, column.Name);
    }

    // Exact or rejected: an offset would be lost, and sub-microsecond ticks cannot be stored (D-50).
    private static string UtcText(DateTimeOffset value, string table, string column)
    {
        if (value.Offset != TimeSpan.Zero || value.Ticks % TimeSpan.TicksPerMicrosecond != 0)
            throw SpoValueException.DateTimeOffsetNotRepresentable(table, column);
        return value.ToString(UtcTextFormat, CultureInfo.InvariantCulture);
    }

    // Sub-microsecond ticks cannot be stored exactly, so the value is rejected rather than rounded (D-52).
    private static string UtcText(DateTime value, string table, string column)
    {
        if (value.Ticks % TimeSpan.TicksPerMicrosecond != 0)
            throw SpoValueException.DateTimeNotRepresentable(table, column);
        return value.ToString(UtcTextFormat, CultureInfo.InvariantCulture);
    }

    private static object GuidToStored(Guid key, SpoGuidFormat format) =>
        format == SpoGuidFormat.TextLower
            ? key.ToString("D", CultureInfo.InvariantCulture)
            : key.ToByteArray(bigEndian: true);
}
