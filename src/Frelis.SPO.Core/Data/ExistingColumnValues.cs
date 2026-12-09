using System.Data.Common;
using System.Data.SqlTypes;
using System.Globalization;
using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Core.Data;

/// <summary>Conversions for the catalog form selected at schema check, shared by typed rows and boxed values.</summary>
internal static class ExistingColumnValues
{
    private const string IsoUtc = "yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'";
    private static readonly string[] IsoReadFormats =
    [
        "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'",
        "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF",
        "yyyy-MM-dd HH:mm:ss.FFFFFFF'Z'",
        "yyyy-MM-dd HH:mm:ss.FFFFFFF",
    ];

    public static object Read(DbDataReader reader, int ordinal, SchemaColumn column, ExistingColumnStorage storage, string table)
    {
        try
        {
            return storage.Kind switch
            {
                ExistingColumnKind.SqliteInteger => Integer(column.StorageType, ReadSqliteInteger(reader, ordinal, table, column.Name), table, column.Name),
                ExistingColumnKind.Int16 => Integer(column.StorageType, reader.GetInt16(ordinal), table, column.Name),
                ExistingColumnKind.Int32 => Integer(column.StorageType, reader.GetInt32(ordinal), table, column.Name),
                ExistingColumnKind.Int64 => Integer(column.StorageType, reader.GetInt64(ordinal), table, column.Name),
                ExistingColumnKind.Byte => Integer(column.StorageType, reader.GetByte(ordinal), table, column.Name),
                ExistingColumnKind.SqliteText => ReadSqliteText(reader, ordinal, table, column.Name),
                ExistingColumnKind.Text or ExistingColumnKind.BoundedText or ExistingColumnKind.FixedText =>
                    ReadText(reader.GetString(ordinal), column, storage, table),
                ExistingColumnKind.SqliteUtcText => ParseIsoUtc(ReadSqliteText(reader, ordinal, table, column.Name), table, column.Name),
                ExistingColumnKind.Timestamp or ExistingColumnKind.DateTime => DateTime.SpecifyKind(reader.GetDateTime(ordinal), DateTimeKind.Utc),
                ExistingColumnKind.DateTimeOffset => reader.GetFieldValue<DateTimeOffset>(ordinal).UtcDateTime,
                ExistingColumnKind.SqliteDecimalText => ReadDecimal(column, ParseDecimal(ReadSqliteText(reader, ordinal, table, column.Name), table, column.Name), table),
                ExistingColumnKind.SqliteScaledDecimal =>
                    ReadDecimal(column, DecimalStorage.FromScaledInteger(column, ReadSqliteInteger(reader, ordinal, table, column.Name)), table),
                ExistingColumnKind.Decimal => ReadDecimal(column, reader.GetDecimal(ordinal), table),
                _ => throw new InvalidOperationException("The existing column binding has no reader."),
            };
        }
        catch (Exception ex) when (ex is OverflowException or FormatException or InvalidCastException)
        {
            throw SpoValueException.StoredValueInvalid(table, column.Name);
        }
    }

    public static object Write(object value, SchemaColumn column, ExistingColumnStorage storage, string table)
    {
        try
        {
            switch (storage.Kind)
            {
                case ExistingColumnKind.SqliteInteger:
                case ExistingColumnKind.Int16:
                case ExistingColumnKind.Int32:
                case ExistingColumnKind.Int64:
                case ExistingColumnKind.Byte:
                    var number = column.StorageType == SpoStorageType.Boolean ? ((bool)value ? 1L : 0L)
                        : value is long longValue ? longValue : (int)value;
                    return storage.Kind switch
                    {
                        ExistingColumnKind.Int16 => (object)checked((short)number),
                        ExistingColumnKind.Int32 => (object)checked((int)number),
                        ExistingColumnKind.Byte => (object)checked((byte)number),
                        _ => number,
                    };
                case ExistingColumnKind.SqliteText:
                case ExistingColumnKind.Text:
                case ExistingColumnKind.BoundedText:
                case ExistingColumnKind.FixedText:
                    return WriteText(value, column, storage, table);
                case ExistingColumnKind.SqliteUtcText:
                case ExistingColumnKind.Timestamp:
                case ExistingColumnKind.DateTime:
                case ExistingColumnKind.DateTimeOffset:
                    return WriteUtc((DateTime)value, column, storage, table);
                case ExistingColumnKind.SqliteScaledDecimal:
                    return DecimalStorage.ToScaledInteger(column, (decimal)value, table);
                case ExistingColumnKind.SqliteDecimalText:
                case ExistingColumnKind.Decimal:
                    var dec = (decimal)value;
                    DecimalStorage.Validate(column, dec, table);
                    if (storage is { Size: { } precision, Scale: { } scale } && !DecimalStorage.Fits(dec, precision, scale))
                        throw SpoValueException.DecimalNotRepresentable(table, column.Name);
                    var scaled = DecimalStorage.WithDeclaredScale(column, dec);
                    return storage.Kind == ExistingColumnKind.SqliteDecimalText ? scaled.ToString(CultureInfo.InvariantCulture) : scaled;
                default:
                    throw new InvalidOperationException("The existing column binding has no writer.");
            }
        }
        catch (OverflowException)
        {
            throw SpoValueException.ValueOutsideColumnRange(table, column.Name);
        }
    }

    private static object Integer(SpoStorageType logical, long number, string table, string column) => logical switch
    {
        SpoStorageType.Boolean when number is 0 or 1 => (object)(number == 1),
        SpoStorageType.Boolean => throw SpoValueException.StoredValueInvalid(table, column),
        SpoStorageType.Int32 => (object)checked((int)number),
        _ => number,
    };

    // SQLite's typed getters alone would coerce a mismatched storage class. The driver reports the value's actual class here.
    private static long ReadSqliteInteger(DbDataReader reader, int ordinal, string table, string column) =>
        reader.GetFieldType(ordinal) == typeof(long) ? reader.GetInt64(ordinal) : throw SpoValueException.StoredValueInvalid(table, column);

    private static string ReadSqliteText(DbDataReader reader, int ordinal, string table, string column) =>
        reader.GetFieldType(ordinal) == typeof(string) ? reader.GetString(ordinal) : throw SpoValueException.StoredValueInvalid(table, column);

    private static object ReadText(string value, SchemaColumn column, ExistingColumnStorage storage, string table)
    {
        if (storage.Kind == ExistingColumnKind.FixedText)
            value = value.TrimEnd(' ');
        if (column.StorageType != SpoStorageType.Guid)
            return value;
        return Guid.TryParseExact(value, "D", out var guid) && value == guid.ToString("D", CultureInfo.InvariantCulture)
            ? guid : throw SpoValueException.StoredValueInvalid(table, column.Name);
    }

    private static string WriteText(object value, SchemaColumn column, ExistingColumnStorage storage, string table)
    {
        var text = column.StorageType == SpoStorageType.Guid ? ((Guid)value).ToString("D", CultureInfo.InvariantCulture) : (string)value;
        if (storage.Kind != ExistingColumnKind.SqliteText && text.Contains('\0'))
            throw SpoValueException.TextContainsNul(table, column.Name);
        if (storage.Size is > 0 and var size && text.Length > size)
            throw SpoValueException.TextTooLong(table, column.Name, size);
        if (storage.Kind == ExistingColumnKind.FixedText && text.EndsWith(' '))
            throw SpoValueException.TextTrailingSpace(table, column.Name);
        return text;
    }

    private static decimal ParseDecimal(string text, string table, string column)
    {
        if (!decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value))
            throw SpoValueException.StoredValueInvalid(table, column);

        // The CLR parser can round overprecision text. Compare its exact invariant digits with the source digits.
        var digits = text.AsSpan();
        if (digits[0] is '+' or '-')
            digits = digits[1..];
        var dot = digits.IndexOf('.');
        var whole = (dot < 0 ? digits : digits[..dot]).TrimStart('0');
        var fraction = dot < 0 ? ReadOnlySpan<char>.Empty : digits[(dot + 1)..].TrimEnd('0');
        var exact = Math.Abs(value).ToString("0.############################", CultureInfo.InvariantCulture).AsSpan();
        var exactDot = exact.IndexOf('.');
        var exactWhole = (exactDot < 0 ? exact : exact[..exactDot]).TrimStart('0');
        var exactFraction = exactDot < 0 ? ReadOnlySpan<char>.Empty : exact[(exactDot + 1)..];
        if (!whole.SequenceEqual(exactWhole) || !fraction.SequenceEqual(exactFraction))
            throw SpoValueException.StoredValueInvalid(table, column);
        return value;
    }

    private static DateTime ParseIsoUtc(string text, string table, string column)
    {
        var length = text.EndsWith('Z') ? text.Length - 1 : text.Length;
        if ((length == 19 || length is >= 21 and <= 27 && text[19] == '.')
            && char.IsAsciiDigit(text[length - 1])
            && DateTime.TryParseExact(text, IsoReadFormats, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var value))
            return value;
        throw SpoValueException.StoredValueInvalid(table, column);
    }

    private static object WriteUtc(DateTime value, SchemaColumn column, ExistingColumnStorage storage, string table)
    {
        if (value.Kind != DateTimeKind.Utc)
            throw SpoValueException.DateTimeNotUtc(table, column.Name);
        if (storage.Kind == ExistingColumnKind.SqliteUtcText)
            return value.ToString(IsoUtc, CultureInfo.InvariantCulture);
        if (storage.Kind == ExistingColumnKind.DateTime)
        {
            try
            {
                return new SqlDateTime(value).Value;
            }
            catch (SqlTypeException)
            {
                throw SpoValueException.DateTimeNotRepresentable(table, column.Name);
            }
        }

        // PostgreSQL reports precision in Size; SQL Server's catalog scale is normalized to the same slot.
        var precision = storage.Size ?? 6;
        var quantum = precision switch { 0 => 10_000_000, 1 => 1_000_000, 2 => 100_000, 3 => 10_000, 4 => 1_000, 5 => 100, 6 => 10, _ => 1 };
        if (value.Ticks % quantum != 0)
            throw SpoValueException.DateTimeNotRepresentable(table, column.Name);
        return storage.Kind == ExistingColumnKind.DateTimeOffset ? (object)new DateTimeOffset(value) : DateTime.SpecifyKind(value, DateTimeKind.Unspecified);
    }

    private static decimal ReadDecimal(SchemaColumn column, decimal value, string table)
    {
        if (column is { Precision: { } precision, Scale: { } scale } && !DecimalStorage.Fits(value, precision, scale))
            throw SpoValueException.StoredValueInvalid(table, column.Name);
        return DecimalStorage.WithDeclaredScale(column, value);
    }
}
