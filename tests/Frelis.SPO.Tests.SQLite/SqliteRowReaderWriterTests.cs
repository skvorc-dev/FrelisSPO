using Microsoft.Data.Sqlite;
using Frelis.SPO.Abstractions.Data;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Provider.SQLite.Data;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// The typed row reader and writer (D-107) against a real SQLite database: every storage type and format round-trips, and
// the stored value is the one the converter of today produces.
public sealed class SqliteRowReaderWriterTests
{
    private const string Table = "Sample";

    private enum Level { Low = 1, High = 2 }

    private enum Small : sbyte { Down = -1, Up = 2 }

    private enum Big : long { Max = long.MaxValue }

    private static readonly SpoEnumMember[] LevelMembers = [new("Low", 1), new("High", 2)];

    private static SchemaColumn Col(SpoStorageType type, bool nullable = false) => new("V", type, nullable);

    private static string SqlType(SchemaColumn column) => column.EnumFormat.IsText() ? "TEXT" : column.StorageType switch
    {
        SpoStorageType.Boolean or SpoStorageType.Int32 or SpoStorageType.Int64 => "INTEGER",
        SpoStorageType.Decimal => column.DecimalFormat == SpoDecimalFormat.ScaledInteger ? "INTEGER" : "TEXT",
        SpoStorageType.Double => "REAL",
        SpoStorageType.Guid => column.GuidFormat == SpoGuidFormat.TextLower ? "TEXT" : "BLOB",
        SpoStorageType.DateTime => column.DateTimeFormat == SpoDateTimeFormat.TextUtc ? "TEXT" : "INTEGER",
        SpoStorageType.Binary => "BLOB",
        _ => "TEXT",
    };

    // Slot 0 = Id (never absent), slot 1 = V, slot 2 = a column a switch turned off.
    private static SqliteRowBinding Binding(SchemaColumn value, bool selectOrdinals) => new(
        Table,
        [new("Id", SpoStorageType.Int64, false), value, null],
        selectOrdinals ? [0, 1, -1] : [-1, -1, -1],
        ["@p0", "@p1", null]);

    private static SqliteConnection Open(SchemaColumn column)
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        using var create = connection.CreateCommand();
        create.CommandText = $"CREATE TABLE \"{Table}\" (\"Id\" INTEGER PRIMARY KEY, \"V\" {SqlType(column)})";
        create.ExecuteNonQuery();
        return connection;
    }

    private static void Insert(SqliteConnection connection, SchemaColumn column, Action<ISpoRowWriter> write)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"INSERT INTO \"{Table}\" (\"Id\", \"V\") VALUES (@p0, @p1)";
        var writer = new SqliteRowWriter(command, Binding(column, false));
        writer.WriteInt64(0, 1);
        write(writer);
        writer.WriteInt32(2, 99); // absent slot: ignored
        command.ExecuteNonQuery();
    }

    private static T Read<T>(SqliteConnection connection, SchemaColumn column, Func<ISpoRowReader, T> read)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT \"Id\", \"V\" FROM \"{Table}\"";
        using var data = command.ExecuteReader();
        Assert.True(data.Read());
        var reader = new SqliteRowReader(Binding(column, true));
        reader.Attach(data);
        Assert.True(reader.IsPresent(1));
        Assert.False(reader.IsPresent(2));
        Assert.Equal(1L, reader.GetInt64(0));
        return read(reader);
    }

    private static object? Raw(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT \"V\" FROM \"{Table}\"";
        var value = command.ExecuteScalar();
        return value is DBNull ? null : value;
    }

    private static void RoundTrip<T>(SchemaColumn column, T value, Action<ISpoRowWriter, T> write, Func<ISpoRowReader, T> read, object? converterInput = null)
    {
        using var connection = Open(column);
        Insert(connection, column, w => write(w, value));
        Assert.Equal(SqliteValueConverter.ToStored(column, converterInput ?? value, Table), Raw(connection));
        Assert.Equal(value, Read(connection, column, read));
    }

    [Fact]
    public void BooleanIsStoredAsZeroOrOne()
    {
        RoundTrip(Col(SpoStorageType.Boolean), true, (w, v) => w.WriteBoolean(1, v), r => r.GetBoolean(1));
        RoundTrip(Col(SpoStorageType.Boolean), false, (w, v) => w.WriteBoolean(1, v), r => r.GetBoolean(1));
    }

    [Fact]
    public void IntegersAreStoredAsIntegers()
    {
        RoundTrip(Col(SpoStorageType.Int32), -7, (w, v) => w.WriteInt32(1, v), r => r.GetInt32(1));
        RoundTrip(Col(SpoStorageType.Int32), (short)-300, (w, v) => w.WriteInt16(1, v), r => r.GetInt16(1), -300);
        RoundTrip(Col(SpoStorageType.Int32), (byte)200, (w, v) => w.WriteByte(1, v), r => r.GetByte(1), 200);
        RoundTrip(Col(SpoStorageType.Int64), long.MinValue, (w, v) => w.WriteInt64(1, v), r => r.GetInt64(1));
    }

    [Fact]
    public void FloatingPointIsStoredAsReal()
    {
        RoundTrip(Col(SpoStorageType.Double), 1.25d, (w, v) => w.WriteDouble(1, v), r => r.GetDouble(1));
        RoundTrip(Col(SpoStorageType.Double), 1.5f, (w, v) => w.WriteSingle(1, v), r => r.GetSingle(1), 1.5d);
    }

    [Fact]
    public void DecimalKeepsTheDeclaredScaleAsTextOrIsStoredScaledAsInteger()
    {
        var text = Col(SpoStorageType.Decimal) with { Precision = 10, Scale = 2 };
        RoundTrip(text, 12.50m, (w, v) => w.WriteDecimal(1, v), r => r.GetDecimal(1));
        using (var connection = Open(text))
        {
            Insert(connection, text, w => w.WriteDecimal(1, 1.5m));
            Assert.Equal("1.50", Raw(connection));
        }

        var scaled = text with { DecimalFormat = SpoDecimalFormat.ScaledInteger };
        RoundTrip(scaled, -0.07m, (w, v) => w.WriteDecimal(1, v), r => r.GetDecimal(1));
        using (var connection = Open(scaled))
        {
            Insert(connection, scaled, w => w.WriteDecimal(1, 12.5m));
            Assert.Equal(1250L, Raw(connection));
        }
    }

    [Fact]
    public void ADecimalThatDoesNotFitTheDeclaredSizeIsRejected()
    {
        var column = Col(SpoStorageType.Decimal) with { Precision = 4, Scale = 2 };
        using var connection = Open(column);
        Assert.Equal(SpoValueException.DecimalNotRepresentableCode, Assert.Throws<SpoValueException>(() => Insert(connection, column, w => w.WriteDecimal(1, 123.456m))).Code);
    }

    [Fact]
    public void TextAndBinaryAreStoredAsTheyAre()
    {
        RoundTrip(Col(SpoStorageType.String), "quote ' and ; -- ✓", (w, v) => w.WriteString(1, v), r => r.GetString(1));
        using var connection = Open(Col(SpoStorageType.Binary));
        Insert(connection, Col(SpoStorageType.Binary), w => w.WriteBytes(1, [1, 2, 3]));
        Assert.Equal(new byte[] { 1, 2, 3 }, Raw(connection));
        Assert.Equal(new byte[] { 1, 2, 3 }, Read(connection, Col(SpoStorageType.Binary), r => r.GetBytes(1)));
    }

    [Fact]
    public void GuidIsABigEndianBlobOrLowerCaseText()
    {
        var id = Guid.Parse("0197f2a0-1b2c-7d3e-8f40-5a6b7c8d9e0f");
        RoundTrip(Col(SpoStorageType.Guid), id, (w, v) => w.WriteGuid(1, v), r => r.GetGuid(1));
        var text = Col(SpoStorageType.Guid) with { GuidFormat = SpoGuidFormat.TextLower };
        RoundTrip(text, id, (w, v) => w.WriteGuid(1, v), r => r.GetGuid(1));
        using var connection = Open(Col(SpoStorageType.Guid));
        Insert(connection, Col(SpoStorageType.Guid), w => w.WriteGuid(1, id));
        Assert.Equal(id.ToByteArray(bigEndian: true), Raw(connection));
    }

    [Fact]
    public void DateTimeIsUtcTicksOrUtcText()
    {
        var value = new DateTime(2026, 11, 9, 16, 27, 5, 123, DateTimeKind.Utc).AddTicks(40);
        RoundTrip(Col(SpoStorageType.DateTime), value, (w, v) => w.WriteDateTime(1, v), r => r.GetDateTime(1));
        var text = Col(SpoStorageType.DateTime) with { DateTimeFormat = SpoDateTimeFormat.TextUtc };
        var micro = new DateTime(2026, 11, 9, 16, 27, 5, 123, DateTimeKind.Utc).AddTicks(30);
        RoundTrip(text, micro, (w, v) => w.WriteDateTime(1, v), r => r.GetDateTime(1));
        using var connection = Open(text);
        Assert.Equal(SpoValueException.DateTimeNotRepresentableCode, Assert.Throws<SpoValueException>(() => Insert(connection, text, w => w.WriteDateTime(1, value.AddTicks(7)))).Code);
    }

    [Fact]
    public void ALocalDateTimeIsRejected()
    {
        var column = Col(SpoStorageType.DateTime);
        using var connection = Open(column);
        Assert.Equal(SpoValueException.DateTimeNotUtcCode, Assert.Throws<SpoValueException>(() => Insert(connection, column, w => w.WriteDateTime(1, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Local)))).Code);
    }

    [Fact]
    public void DateTimeOffsetIsRoundTripTextOrUtcText()
    {
        var value = new DateTimeOffset(2026, 11, 9, 16, 27, 5, TimeSpan.FromHours(2)).AddTicks(7);
        RoundTrip(Col(SpoStorageType.DateTimeOffset), value, (w, v) => w.WriteDateTimeOffset(1, v), r => r.GetDateTimeOffset(1));
        var text = Col(SpoStorageType.DateTimeOffset) with { DateTimeOffsetFormat = SpoDateTimeOffsetFormat.TextUtc };
        var utc = new DateTimeOffset(2026, 11, 9, 16, 27, 5, TimeSpan.Zero).AddTicks(30);
        RoundTrip(text, utc, (w, v) => w.WriteDateTimeOffset(1, v), r => r.GetDateTimeOffset(1));
        using var connection = Open(text);
        Assert.Equal(SpoValueException.DateTimeOffsetNotRepresentableCode, Assert.Throws<SpoValueException>(() => Insert(connection, text, w => w.WriteDateTimeOffset(1, value))).Code);
    }

    [Fact]
    public void DateOnlyAndTimeOnlyAreFixedWidthText()
    {
        RoundTrip(Col(SpoStorageType.DateOnly), new DateOnly(2026, 1, 5), (w, v) => w.WriteDateOnly(1, v), r => r.GetDateOnly(1));
        RoundTrip(Col(SpoStorageType.TimeOnly), new TimeOnly(7, 30, 1, 5).Add(TimeSpan.FromTicks(3)), (w, v) => w.WriteTimeOnly(1, v), r => r.GetTimeOnly(1));
        var column = Col(SpoStorageType.DateOnly);
        using var connection = Open(column);
        Insert(connection, column, w => w.WriteDateOnly(1, new DateOnly(2026, 1, 5)));
        Assert.Equal("2026-01-05", Raw(connection));
    }

    [Fact]
    public void AMalformedStoredDateStopsTheReadWithSpo1036()
    {
        var column = Col(SpoStorageType.DateOnly);
        using var connection = Open(column);
        using (var update = connection.CreateCommand())
        {
            update.CommandText = $"INSERT INTO \"{Table}\" (\"Id\", \"V\") VALUES (1, '2026-1-5')";
            update.ExecuteNonQuery();
        }
        Assert.Equal(SpoValueException.StoredValueInvalidCode, Assert.Throws<SpoValueException>(() => Read(connection, column, r => r.GetDateOnly(1))).Code);
    }

    [Fact]
    public void EnumsAreIntegersOrNamesInEveryWidth()
    {
        RoundTrip(Col(SpoStorageType.Int32), Level.High, (w, v) => w.WriteEnum(1, v), r => r.GetEnum<Level>(1), 2);
        RoundTrip(Col(SpoStorageType.Int32), Small.Down, (w, v) => w.WriteEnum(1, v), r => r.GetEnum<Small>(1), -1);
        RoundTrip(Col(SpoStorageType.Int64), Big.Max, (w, v) => w.WriteEnum(1, v), r => r.GetEnum<Big>(1), long.MaxValue);
        foreach (var format in new[] { SpoEnumFormat.TextCamelCase, SpoEnumFormat.TextPascalCase })
        {
            var members = format == SpoEnumFormat.TextCamelCase ? new SpoEnumMember[] { new("low", 1), new("high", 2) } : LevelMembers;
            var column = Col(SpoStorageType.Int32) with { EnumFormat = format, EnumMembers = members };
            RoundTrip(column, Level.High, (w, v) => w.WriteEnum(1, v), r => r.GetEnum<Level>(1), 2);
            using var connection = Open(column);
            Insert(connection, column, w => w.WriteEnum(1, Level.Low));
            Assert.Equal(format == SpoEnumFormat.TextCamelCase ? "low" : "Low", Raw(connection));
        }
    }

    [Fact]
    public void AnEnumValueThatIsNoMemberIsRejectedAsText()
    {
        var column = Col(SpoStorageType.Int32) with { EnumFormat = SpoEnumFormat.TextPascalCase, EnumMembers = LevelMembers };
        using var connection = Open(column);
        Assert.Equal(SpoValueException.EnumValueUnknownCode, Assert.Throws<SpoValueException>(() => Insert(connection, column, w => w.WriteEnum(1, (Level)9))).Code);
    }

    [Fact]
    public void AStoredNameThatIsNoMemberStopsTheReadWithSpo1019()
    {
        var column = Col(SpoStorageType.Int32) with { EnumFormat = SpoEnumFormat.TextPascalCase, EnumMembers = LevelMembers };
        using var connection = Open(column);
        using (var update = connection.CreateCommand())
        {
            update.CommandText = $"INSERT INTO \"{Table}\" (\"Id\", \"V\") VALUES (1, 'low')";
            update.ExecuteNonQuery();
        }
        Assert.Equal(SpoValueException.EnumValueUnknownCode, Assert.Throws<SpoValueException>(() => Read(connection, column, r => r.GetEnum<Level>(1))).Code);
    }

    [Fact]
    public void WriteNullStoresNullAndIsNullReportsIt()
    {
        var column = Col(SpoStorageType.String, nullable: true);
        using var connection = Open(column);
        Insert(connection, column, w => w.WriteNull(1));
        Assert.Null(Raw(connection));
        Assert.True(Read(connection, column, r => r.IsNull(1)));
    }

    [Fact]
    public void NullInANotNullReadIsSpo1075ForEveryTypedGetter()
    {
        var column = Col(SpoStorageType.Int64, nullable: true);
        using var connection = Open(column);
        Insert(connection, column, w => w.WriteNull(1));
        var getters = new Func<ISpoRowReader, object>[]
        {
            r => r.GetInt64(1), r => r.GetInt32(1), r => r.GetInt16(1), r => r.GetByte(1), r => r.GetBoolean(1), r => r.GetDouble(1),
            r => r.GetSingle(1), r => r.GetDecimal(1), r => r.GetString(1), r => r.GetGuid(1), r => r.GetDateTime(1),
            r => r.GetDateTimeOffset(1), r => r.GetDateOnly(1), r => r.GetTimeOnly(1), r => r.GetBytes(1), r => r.GetEnum<Level>(1),
        };
        foreach (var getter in getters)
            Assert.Equal(SpoValueException.NullInNotNullCode, Assert.Throws<SpoValueException>(() => Read(connection, column, r => getter(r))).Code);
    }

    // Every storage format with the getter that reads it: a NULL is SPO1075, a zero value (0, 0.0, empty text or bytes) is read as itself.
    public static TheoryData<string> Formats() =>
    [
        "Boolean", "Int16", "Int32", "Int64", "Byte", "Double", "Single", "DecimalText", "DecimalScaled", "String", "GuidText", "GuidBlob",
        "DateTimeTicks", "DateTimeText", "DateTimeOffsetText", "DateOnly", "TimeOnly", "Bytes", "EnumInt", "EnumText",
    ];

    private static (SchemaColumn Column, Func<ISpoRowReader, object> Get, Action<ISpoRowWriter> WriteZero, object Zero) Format(string name)
    {
        var dec = Col(SpoStorageType.Decimal) with { Precision = 10, Scale = 2 };
        return name switch
        {
            "Boolean" => (Col(SpoStorageType.Boolean), r => r.GetBoolean(1), w => w.WriteBoolean(1, false), false),
            "Int16" => (Col(SpoStorageType.Int32), r => r.GetInt16(1), w => w.WriteInt16(1, 0), (short)0),
            "Int32" => (Col(SpoStorageType.Int32), r => r.GetInt32(1), w => w.WriteInt32(1, 0), 0),
            "Int64" => (Col(SpoStorageType.Int64), r => r.GetInt64(1), w => w.WriteInt64(1, 0), 0L),
            "Byte" => (Col(SpoStorageType.Int32), r => r.GetByte(1), w => w.WriteByte(1, 0), (byte)0),
            "Double" => (Col(SpoStorageType.Double), r => r.GetDouble(1), w => w.WriteDouble(1, 0), 0d),
            "Single" => (Col(SpoStorageType.Double), r => r.GetSingle(1), w => w.WriteSingle(1, 0), 0f),
            "DecimalText" => (dec, r => r.GetDecimal(1), w => w.WriteDecimal(1, 0m), 0m),
            "DecimalScaled" => (dec with { DecimalFormat = SpoDecimalFormat.ScaledInteger }, r => r.GetDecimal(1), w => w.WriteDecimal(1, 0m), 0m),
            "String" => (Col(SpoStorageType.String), r => r.GetString(1), w => w.WriteString(1, ""), ""),
            "GuidText" => (Col(SpoStorageType.Guid) with { GuidFormat = SpoGuidFormat.TextLower }, r => r.GetGuid(1), w => w.WriteGuid(1, Guid.Empty), Guid.Empty),
            "GuidBlob" => (Col(SpoStorageType.Guid) with { GuidFormat = SpoGuidFormat.BlobBigEndian }, r => r.GetGuid(1), w => w.WriteGuid(1, Guid.Empty), Guid.Empty),
            "DateTimeTicks" => (Col(SpoStorageType.DateTime) with { DateTimeFormat = SpoDateTimeFormat.Ticks }, r => r.GetDateTime(1), w => w.WriteDateTime(1, new DateTime(0, DateTimeKind.Utc)), new DateTime(0, DateTimeKind.Utc)),
            "DateTimeText" => (Col(SpoStorageType.DateTime) with { DateTimeFormat = SpoDateTimeFormat.TextUtc }, r => r.GetDateTime(1), w => w.WriteDateTime(1, DateTime.UnixEpoch), DateTime.UnixEpoch),
            "DateTimeOffsetText" => (Col(SpoStorageType.DateTimeOffset) with { DateTimeOffsetFormat = SpoDateTimeOffsetFormat.TextUtc }, r => r.GetDateTimeOffset(1), w => w.WriteDateTimeOffset(1, DateTimeOffset.UnixEpoch), DateTimeOffset.UnixEpoch),
            "DateOnly" => (Col(SpoStorageType.DateOnly), r => r.GetDateOnly(1), w => w.WriteDateOnly(1, DateOnly.MinValue), DateOnly.MinValue),
            "TimeOnly" => (Col(SpoStorageType.TimeOnly), r => r.GetTimeOnly(1), w => w.WriteTimeOnly(1, TimeOnly.MinValue), TimeOnly.MinValue),
            "Bytes" => (Col(SpoStorageType.Binary), r => r.GetBytes(1), w => w.WriteBytes(1, []), Array.Empty<byte>()),
            "EnumInt" => (Col(SpoStorageType.Int32), r => r.GetEnum<ZeroEnum>(1), w => w.WriteEnum(1, ZeroEnum.Zero), ZeroEnum.Zero),
            "EnumText" => (Col(SpoStorageType.Int32) with { EnumFormat = SpoEnumFormat.TextPascalCase, EnumMembers = [new("Zero", 0)] }, r => r.GetEnum<ZeroEnum>(1), w => w.WriteEnum(1, ZeroEnum.Zero), ZeroEnum.Zero),
            _ => throw new ArgumentOutOfRangeException(nameof(name)),
        };
    }

    private enum ZeroEnum { Zero = 0 }

    [Theory]
    [MemberData(nameof(Formats))]
    public void NullInEveryStorageFormatIsSpo1075(string name)
    {
        var (column, get, _, _) = Format(name);
        using var connection = Open(column with { IsNullable = true });
        Insert(connection, column with { IsNullable = true }, w => w.WriteNull(1));
        Assert.Equal(SpoValueException.NullInNotNullCode, Assert.Throws<SpoValueException>(() => Read(connection, column, get)).Code);
    }

    [Theory]
    [MemberData(nameof(Formats))]
    public void ZeroValueInEveryStorageFormatIsReadAsItself(string name)
    {
        var (column, get, writeZero, zero) = Format(name);
        using var connection = Open(column);
        Insert(connection, column, writeZero);
        Assert.Equal(zero, Read(connection, column, get));
    }

    [Fact]
    public void AValueOfTheWrongClrTypeThrowsInvalidCast()
    {
        var column = Col(SpoStorageType.String);
        using var connection = Open(column);
        Assert.Throws<InvalidCastException>(() => Insert(connection, column, w => w.WriteInt32(1, 5)));
    }

    [Fact]
    public void AnAbsentSlotIsSkippedByTheWriterAndTheCommandKeepsOnlyTheBoundParameters()
    {
        using var command = new SqliteCommand();
        var writer = new SqliteRowWriter(command, Binding(Col(SpoStorageType.String), false));
        writer.WriteString(2, "ignored");
        writer.WriteString(99, "out of range");
        Assert.Equal(2, command.Parameters.Count);
    }

    [Fact]
    public void ARowThatLeavesABoundSlotUnwrittenIsRefusedSoItCannotTakeThePreviousRowsValue()
    {
        using var command = new SqliteCommand();
        var writer = new SqliteRowWriter(command, Binding(Col(SpoStorageType.String), false));

        writer.BeginRow();
        writer.WriteInt64(0, 1);
        writer.WriteString(1, "first");
        writer.WriteString(2, "absent slots do not count");
        writer.EndRow();

        // The second row writes only its Id: the text parameter still holds "first".
        writer.BeginRow();
        writer.WriteInt64(0, 2);
        var error = Assert.Throws<InvalidOperationException>(writer.EndRow);
        Assert.Contains(Table, error.Message, StringComparison.Ordinal);

        // A NULL is a write, also when the slot already was NULL in the row before.
        writer.BeginRow();
        writer.WriteInt64(0, 3);
        writer.WriteNull(1);
        writer.EndRow();
        writer.BeginRow();
        writer.WriteInt64(0, 4);
        writer.WriteNull(1);
        writer.EndRow();
    }

    [Fact]
    public void TheUpdatePlanCacheOfATableIsBounded()
    {
        var columns = new List<SchemaColumn> { new("Id", SpoStorageType.Int64, false) };
        for (var i = 1; i <= 10; i++)
            columns.Add(new SchemaColumn("C" + i.ToString(System.Globalization.CultureInfo.InvariantCulture), SpoStorageType.Int64, false));
        var table = new SqliteRowTable(new SchemaTable("Wide", columns, ["Id"]), [.. Enumerable.Range(0, columns.Count)],
            new Frelis.SPO.Core.Sql.SqlRenderer(Frelis.SPO.Provider.SQLite.Sql.SqliteDialect.Instance, SqliteValueConverter.ToStored));

        // Every non-empty set of the ten value columns is its own UPDATE shape: 1023 of them.
        for (var mask = 1; mask < 1 << 10; mask++)
        {
            var set = Enumerable.Range(0, 10).Where(bit => (mask & (1 << bit)) != 0).Select(bit => bit + 1).ToArray();
            var plan = table.UpdatePlan(new SpoRowUpdateKey(new SpoColumnMask(set), null), set, null);
            Assert.Contains("UPDATE", plan.Text, StringComparison.Ordinal);
            Assert.True(table.UpdatePlanCount <= SqliteRowTable.MaxUpdatePlans);
        }

        // A shape that is still cached comes back as the same plan.
        int[] last = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10];
        var key = new SpoRowUpdateKey(new SpoColumnMask(last), null);
        Assert.Same(table.UpdatePlan(key, last, null), table.UpdatePlan(key, last, null));
    }

    [Fact]
    public void ParametersAreCreatedOnceAndReusedForTheNextRow()
    {
        var column = Col(SpoStorageType.String);
        using var connection = Open(column);
        using var command = connection.CreateCommand();
        command.CommandText = $"INSERT INTO \"{Table}\" (\"Id\", \"V\") VALUES (@p0, @p1)";
        var writer = new SqliteRowWriter(command, Binding(column, false));
        var first = command.Parameters[1];
        for (var i = 1; i <= 3; i++)
        {
            writer.WriteInt64(0, i);
            writer.WriteString(1, "row" + i);
            command.ExecuteNonQuery();
        }
        Assert.Same(first, command.Parameters[1]);
        Assert.Equal(2, command.Parameters.Count);
        using var count = connection.CreateCommand();
        count.CommandText = $"SELECT group_concat(\"V\") FROM \"{Table}\"";
        Assert.Equal("row1,row2,row3", count.ExecuteScalar());
    }
}
