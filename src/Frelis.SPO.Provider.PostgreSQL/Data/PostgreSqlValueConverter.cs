using System.Globalization;
using Npgsql;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Data;

namespace Frelis.SPO.Provider.PostgreSQL.Data;

/// <summary>Converts between CLR values and the PostgreSQL types of D-61.</summary>
/// <remarks>
/// Guid = <c>uuid</c>, whatever <see cref="SpoStorageFormats.Guid"/> says (D-153: a storage format applies only where a provider has no native type); decimal = unconstrained <c>numeric</c>, or <c>numeric(precision,scale)</c> with <c>[SpoPrecision]</c> (D-67);
/// DateTime and DateTimeOffset = <c>timestamptz</c>, which keeps microseconds in UTC: a <c>DateTime</c> must be UTC, a
/// <c>DateTimeOffset</c> must have offset zero, and ticks below a microsecond are rejected, never rounded; enum = integer, or the camelCase member
/// name with <see cref="SpoEnumFormat.TextCamelCase"/>; DateOnly = <c>date</c>, TimeOnly = <c>time</c>, which keeps microseconds, so ticks
/// below a microsecond are rejected, never rounded (D-65). A value of the wrong CLR type throws <see cref="InvalidCastException"/>.
/// </remarks>
internal static class PostgreSqlValueConverter
{
    public static object ToStored(SchemaColumn column, object? value, string table)
    {
        UnicodeText.Refuse(value, table, column.Name);
        if (column.ExistingStorage is { } storage)
            return new PostgreSqlExistingParameter(storage, value is null ? DBNull.Value : ExistingColumnValues.Write(value, column, storage, table));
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
            return column.StorageType == SpoStorageType.Int32 ? (object)checked((int)number) : number;
        }
        if (value is string s && s.Contains('\0'))
            throw SpoValueException.TextContainsNul(table, column.Name);
        if (column.EnumFormat.IsText())
        {
            var name = EnumToStored(column, value, table);
            return Frelis.SPO.Core.Diagnostics.ValueMarks.Typed(name, name); // card P1.F23.4: an enum stored as text is still an enum
        }
        return column.StorageType switch
        {
            SpoStorageType.Boolean => (bool)value,
            SpoStorageType.Int32 => (int)value,
            SpoStorageType.Int64 => (long)value,
            SpoStorageType.Decimal => DecimalToStored(column, (decimal)value, table),
            SpoStorageType.Double => (double)value,
            SpoStorageType.String => (string)value,
            SpoStorageType.Guid => (Guid)value,
            SpoStorageType.DateTime => (DateTime)value is { Kind: DateTimeKind.Utc } utc
                ? Exact(utc, table, column.Name)
                : throw SpoValueException.DateTimeNotUtc(table, column.Name),
            SpoStorageType.DateTimeOffset => OffsetToStored((DateTimeOffset)value, table, column.Name),
            SpoStorageType.Binary => (byte[])value,
            SpoStorageType.DateOnly => (DateOnly)value,
            SpoStorageType.TimeOnly => ExactTime((TimeOnly)value, table, column.Name),
            _ => throw new ArgumentOutOfRangeException(nameof(column)),
        };
    }

    public static object? FromStored(SchemaColumn column, string table, NpgsqlDataReader reader, int ordinal)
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
            SpoStorageType.Boolean => reader.GetBoolean(ordinal),
            SpoStorageType.Int32 => reader.GetInt32(ordinal),
            SpoStorageType.Int64 => reader.GetInt64(ordinal),
            SpoStorageType.Decimal => reader.GetDecimal(ordinal),
            SpoStorageType.Double => reader.GetDouble(ordinal),
            SpoStorageType.String => reader.GetString(ordinal),
            SpoStorageType.Guid => reader.GetGuid(ordinal),
            SpoStorageType.DateTime => DateTime.SpecifyKind(reader.GetDateTime(ordinal), DateTimeKind.Utc),
            SpoStorageType.DateTimeOffset => new DateTimeOffset(DateTime.SpecifyKind(reader.GetDateTime(ordinal), DateTimeKind.Utc)),
            SpoStorageType.Binary => (byte[])reader.GetValue(ordinal),
            SpoStorageType.DateOnly => reader.GetFieldValue<DateOnly>(ordinal),
            SpoStorageType.TimeOnly => reader.GetFieldValue<TimeOnly>(ordinal),
            _ => throw new ArgumentOutOfRangeException(nameof(column)),
        };
    }

    // D-67: numeric(p,s) would round a value with too many fraction digits, so the declared size is checked here and a value that does not fit is rejected.
    private static decimal DecimalToStored(SchemaColumn column, decimal value, string table)
    {
        DecimalStorage.Validate(column, value, table);
        return DecimalStorage.WithDeclaredScale(column, value);
    }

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

    // timestamptz keeps microseconds: finer ticks cannot be stored exactly, so the value is rejected rather than rounded (D-52).
    private static DateTime Exact(DateTime value, string table, string column) =>
        value.Ticks % TimeSpan.TicksPerMicrosecond == 0 ? value : throw SpoValueException.DateTimeNotRepresentable(table, column);

    // time keeps microseconds (ten 100-nanosecond ticks): finer ticks cannot be stored exactly, so the value is rejected rather than rounded (D-65).
    private static TimeOnly ExactTime(TimeOnly value, string table, string column) =>
        value.Ticks % 10 == 0 ? value : throw SpoValueException.TimeOnlyNotRepresentable(table, column);

    // Exact or rejected: an offset would be lost, and sub-microsecond ticks cannot be stored (D-50).
    private static DateTime OffsetToStored(DateTimeOffset value, string table, string column) =>
        value.Offset == TimeSpan.Zero && value.Ticks % TimeSpan.TicksPerMicrosecond == 0
            ? value.UtcDateTime
            : throw SpoValueException.DateTimeOffsetNotRepresentable(table, column);
}
