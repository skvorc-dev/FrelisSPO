using System.Globalization;
using Microsoft.Data.SqlClient;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Data;

namespace Frelis.SPO.Provider.SqlServer.Data;

/// <summary>Converts between CLR values and the SQL Server types of card P1.F12.3.</summary>
/// <remarks>
/// Guid = <c>uniqueidentifier</c> in the stored form of <see cref="SqlServerGuids"/>, whatever Guid format the model names; decimal =
/// <c>decimal(precision, scale)</c> from <c>[SpoPrecision]</c>, a value that does not fit is rejected, never rounded (D-67);
/// DateTime and DateTimeOffset = <c>datetime2(6)</c> in UTC: a <c>DateTime</c> must be UTC, a <c>DateTimeOffset</c> must have offset
/// zero, and ticks below a microsecond are rejected, never rounded; enum = integer, or the member name with a text enum format;
/// DateOnly = <c>date</c>, TimeOnly = <c>time(6)</c>, ticks below a microsecond rejected (D-65). The rules and the error codes are
/// those of the PostgreSQL provider. A value of the wrong CLR type throws <see cref="InvalidCastException"/>.
/// </remarks>
internal static class SqlServerValueConverter
{
    /// <summary>The value to give the driver. <paramref name="textLength"/> is the column's declared text length, or 0.</summary>
    public static object ToStored(SchemaColumn column, object? value, string table, int textLength = 0)
    {
        UnicodeText.Refuse(value, table, column.Name);
        if (column.ExistingStorage is { } storage)
            return value is null ? DBNull.Value : SqlServerParameters.CheckedExisting(ExistingColumnValues.Write(value, column, storage, table), table, column, textLength);
        if (value is null)
            return DBNull.Value;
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
            SpoStorageType.Double => (double)value is var number && !double.IsFinite(number)
                ? throw SpoValueException.NumberNotStorable(table, column.Name)
                : number,
            SpoStorageType.String => SqlServerParameters.Checked((string)value, table, column, textLength),
            SpoStorageType.Guid => SqlServerGuids.ToStored((Guid)value),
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

    public static object? FromStored(SchemaColumn column, string table, SqlDataReader reader, int ordinal)
    {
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
            SpoStorageType.Guid => SqlServerGuids.FromStored(reader.GetGuid(ordinal)),
            SpoStorageType.DateTime => DateTime.SpecifyKind(reader.GetDateTime(ordinal), DateTimeKind.Utc),
            SpoStorageType.DateTimeOffset => new DateTimeOffset(DateTime.SpecifyKind(reader.GetDateTime(ordinal), DateTimeKind.Utc)),
            SpoStorageType.Binary => reader.GetFieldValue<byte[]>(ordinal),
            SpoStorageType.DateOnly => reader.GetFieldValue<DateOnly>(ordinal),
            SpoStorageType.TimeOnly => reader.GetFieldValue<TimeOnly>(ordinal),
            _ => throw new ArgumentOutOfRangeException(nameof(column)),
        };
    }

    // D-67: decimal(p, s) would round a value with too many fraction digits, so the declared size is checked here and a value that does not fit is rejected.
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

    // datetime2(6) keeps microseconds: finer ticks cannot be stored exactly, so the value is rejected rather than rounded (D-52).
    private static DateTime Exact(DateTime value, string table, string column) =>
        value.Ticks % TimeSpan.TicksPerMicrosecond == 0 ? value : throw SpoValueException.DateTimeNotRepresentable(table, column);

    // time(6) keeps microseconds (ten 100-nanosecond ticks): finer ticks cannot be stored exactly, so the value is rejected rather than rounded (D-65).
    private static TimeOnly ExactTime(TimeOnly value, string table, string column) =>
        value.Ticks % 10 == 0 ? value : throw SpoValueException.TimeOnlyNotRepresentable(table, column);

    // Exact or rejected: an offset would be lost, and sub-microsecond ticks cannot be stored (D-50).
    private static DateTime OffsetToStored(DateTimeOffset value, string table, string column) =>
        value.Offset == TimeSpan.Zero && value.Ticks % TimeSpan.TicksPerMicrosecond == 0
            ? value.UtcDateTime
            : throw SpoValueException.DateTimeOffsetNotRepresentable(table, column);
}
