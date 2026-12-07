using Npgsql;
using Frelis.SPO.Abstractions.Data;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Provider.PostgreSQL.Data;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// The typed row reader and writer (D-107) against a real PostgreSQL database: every storage type and format round-trips, and
// the stored value is the one the converter of today produces.
public sealed class PostgreSqlRowReaderWriterTests(PostgreSqlFixture fixture) : ConformanceTests(fixture), IClassFixture<PostgreSqlFixture>
{
    private const string Table = "Sample";

    private enum Level { Low = 1, High = 2 }

    private enum Small : sbyte { Down = -1, Up = 2 }

    private enum Big : long { Max = long.MaxValue }
    private enum Wide : uint { Top = uint.MaxValue }

    private static readonly SpoEnumMember[] LevelMembers = [new("Low", 1), new("High", 2)];

    private NpgsqlDataSource DataSource => ((PostgreSqlDatabase)Db).DataSource;

    private static SchemaColumn Col(SpoStorageType type, bool nullable = false) => new("V", type, nullable);

    private static string SqlType(SchemaColumn column)
    {
        if (column.EnumFormat.IsText())
            return "text";
        return column.StorageType switch
        {
            SpoStorageType.Boolean => "boolean",
            SpoStorageType.Int32 => "integer",
            SpoStorageType.Int64 => "bigint",
            SpoStorageType.Decimal => column is { Precision: { } p, Scale: { } s } ? $"numeric({p},{s})" : "numeric",
            SpoStorageType.Double => "double precision",
            SpoStorageType.Guid => "uuid",
            SpoStorageType.DateTime or SpoStorageType.DateTimeOffset => "timestamptz",
            SpoStorageType.Binary => "bytea",
            SpoStorageType.DateOnly => "date",
            SpoStorageType.TimeOnly => "time",
            _ => "text",
        };
    }

    // Slot 0 = Id (never absent), slot 1 = V, slot 2 = a column a switch turned off.
    private static PostgreSqlRowBinding Binding(SchemaColumn value, bool selectOrdinals) => new(
        Table,
        [new("Id", SpoStorageType.Int64, false), value, null],
        selectOrdinals ? [0, 1, -1] : [-1, -1, -1],
        ["p0", "p1", null]);

    private void Create(SchemaColumn column) =>
        Db.Execute($"DROP TABLE IF EXISTS \"{Table}\"; CREATE TABLE \"{Table}\" (\"Id\" bigint PRIMARY KEY, \"V\" {SqlType(column)})");

    private void Insert(SchemaColumn column, Action<ISpoRowWriter> write)
    {
        using var connection = DataSource.OpenConnection();
        using var command = new NpgsqlCommand($"INSERT INTO \"{Table}\" (\"Id\", \"V\") VALUES (@p0, @p1)", connection);
        var writer = new PostgreSqlRowWriter(command, Binding(column, false));
        writer.WriteInt64(0, 1);
        write(writer);
        writer.WriteInt32(2, 99); // absent slot: ignored
        command.ExecuteNonQuery();
    }

    private T Read<T>(SchemaColumn column, Func<ISpoRowReader, T> read)
    {
        using var connection = DataSource.OpenConnection();
        using var command = new NpgsqlCommand($"SELECT \"Id\", \"V\" FROM \"{Table}\"", connection);
        using var data = command.ExecuteReader();
        Assert.True(data.Read());
        var reader = new PostgreSqlRowReader(Binding(column, true));
        reader.Attach(data);
        Assert.True(reader.IsPresent(1));
        Assert.False(reader.IsPresent(2));
        Assert.Equal(1L, reader.GetInt64(0));
        return read(reader);
    }

    private object? Raw(object? expected)
    {
        using var connection = DataSource.OpenConnection();
        using var command = new NpgsqlCommand($"SELECT \"V\" FROM \"{Table}\"", connection);
        using var data = command.ExecuteReader();
        Assert.True(data.Read());
        if (data.IsDBNull(0))
            return null;
        // GetValue returns the legacy CLR types for date and time; the converter's output is the modern one.
        return expected switch
        {
            DateOnly => data.GetFieldValue<DateOnly>(0),
            TimeOnly => data.GetFieldValue<TimeOnly>(0),
            _ => data.GetValue(0),
        };
    }

    private void RoundTrip<T>(SchemaColumn column, T value, Action<ISpoRowWriter, T> write, Func<ISpoRowReader, T> read, object? converterInput = null)
    {
        Create(column);
        Insert(column, w => write(w, value));
        var expected = PostgreSqlValueConverter.ToStored(column, converterInput ?? value, Table);
        Assert.Equal(expected, Raw(expected));
        Assert.Equal(value, Read(column, read));
    }

    [ConformanceFact]
    public void BooleanIsBoolean()
    {
        RoundTrip(Col(SpoStorageType.Boolean), true, (w, v) => w.WriteBoolean(1, v), r => r.GetBoolean(1));
        RoundTrip(Col(SpoStorageType.Boolean), false, (w, v) => w.WriteBoolean(1, v), r => r.GetBoolean(1));
    }

    [ConformanceFact]
    public void IntegersAreStoredAsIntegers()
    {
        RoundTrip(Col(SpoStorageType.Int32), -7, (w, v) => w.WriteInt32(1, v), r => r.GetInt32(1));
        RoundTrip(Col(SpoStorageType.Int32), (short)-300, (w, v) => w.WriteInt16(1, v), r => r.GetInt16(1), -300);
        RoundTrip(Col(SpoStorageType.Int32), (byte)200, (w, v) => w.WriteByte(1, v), r => r.GetByte(1), 200);
        RoundTrip(Col(SpoStorageType.Int64), long.MinValue, (w, v) => w.WriteInt64(1, v), r => r.GetInt64(1));
    }

    [ConformanceFact]
    public void FloatingPointIsDoublePrecision()
    {
        RoundTrip(Col(SpoStorageType.Double), 1.25d, (w, v) => w.WriteDouble(1, v), r => r.GetDouble(1));
        RoundTrip(Col(SpoStorageType.Double), 1.5f, (w, v) => w.WriteSingle(1, v), r => r.GetSingle(1), 1.5d);
    }

    [ConformanceFact]
    public void DecimalKeepsTheDeclaredScale()
    {
        var column = Col(SpoStorageType.Decimal) with { Precision = 10, Scale = 2 };
        RoundTrip(column, 12.50m, (w, v) => w.WriteDecimal(1, v), r => r.GetDecimal(1));
        RoundTrip(column, 1.5m, (w, v) => w.WriteDecimal(1, v), r => r.GetDecimal(1));
        Assert.Equal("1.50", Db.Scalar($"SELECT \"V\"::text FROM \"{Table}\"")!.ToString());
        RoundTrip(Col(SpoStorageType.Decimal), 0.0000001m, (w, v) => w.WriteDecimal(1, v), r => r.GetDecimal(1));
    }

    [ConformanceFact]
    public void ADecimalThatDoesNotFitTheDeclaredSizeIsRejected()
    {
        var column = Col(SpoStorageType.Decimal) with { Precision = 4, Scale = 2 };
        Create(column);
        Assert.Equal(SpoValueException.DecimalNotRepresentableCode, Assert.Throws<SpoValueException>(() => Insert(column, w => w.WriteDecimal(1, 123.456m))).Code);
    }

    [ConformanceFact]
    public void TextAndBinaryAreStoredAsTheyAre()
    {
        RoundTrip(Col(SpoStorageType.String), "quote ' and ; -- ✓", (w, v) => w.WriteString(1, v), r => r.GetString(1));
        var binary = Col(SpoStorageType.Binary);
        Create(binary);
        Insert(binary, w => w.WriteBytes(1, [1, 2, 3]));
        Assert.Equal(new byte[] { 1, 2, 3 }, Raw(null));
        Assert.Equal(new byte[] { 1, 2, 3 }, Read(binary, r => r.GetBytes(1)));
    }

    [ConformanceFact]
    public void ATextWithNulCharacterIsRejected()
    {
        var column = Col(SpoStorageType.String);
        Create(column);
        Assert.Equal(SpoValueException.TextContainsNulCode, Assert.Throws<SpoValueException>(() => Insert(column, w => w.WriteString(1, "a\0b"))).Code);
    }

    [ConformanceFact]
    public void GuidIsUuidWhateverTheStorageFormatSays()
    {
        // D-153: the format is for providers without a native type; here TextLower still writes and reads a uuid.
        var id = Guid.Parse("0197f2a0-1b2c-7d3e-8f40-5a6b7c8d9e0f");
        RoundTrip(Col(SpoStorageType.Guid), id, (w, v) => w.WriteGuid(1, v), r => r.GetGuid(1));
        RoundTrip(Col(SpoStorageType.Guid) with { GuidFormat = SpoGuidFormat.TextLower }, id, (w, v) => w.WriteGuid(1, v), r => r.GetGuid(1));
        Assert.Equal(id, Db.Scalar($"SELECT \"V\" FROM \"{Table}\""));
    }

    [ConformanceFact]
    public void DateTimeIsTimestamptzInUtcAndKeepsMicroseconds()
    {
        var value = new DateTime(2026, 11, 9, 16, 27, 5, 123, DateTimeKind.Utc).AddTicks(40);
        var column = Col(SpoStorageType.DateTime);
        RoundTrip(column, value, (w, v) => w.WriteDateTime(1, v), r => r.GetDateTime(1));
        Assert.Equal(DateTimeKind.Utc, Read(column, r => r.GetDateTime(1)).Kind);
        Assert.Equal(SpoValueException.DateTimeNotRepresentableCode, Assert.Throws<SpoValueException>(() => Insert(column, w => w.WriteDateTime(1, value.AddTicks(7)))).Code);
        Assert.Equal(SpoValueException.DateTimeNotUtcCode, Assert.Throws<SpoValueException>(() => Insert(column, w => w.WriteDateTime(1, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Local)))).Code);
    }

    [ConformanceFact]
    public void DateTimeOffsetIsTimestamptzAtOffsetZero()
    {
        var column = Col(SpoStorageType.DateTimeOffset);
        var utc = new DateTimeOffset(2026, 11, 9, 16, 27, 5, TimeSpan.Zero).AddTicks(30);
        RoundTrip(column, utc, (w, v) => w.WriteDateTimeOffset(1, v), r => r.GetDateTimeOffset(1));
        var offset = new DateTimeOffset(2026, 11, 9, 16, 27, 5, TimeSpan.FromHours(2));
        Assert.Equal(SpoValueException.DateTimeOffsetNotRepresentableCode, Assert.Throws<SpoValueException>(() => Insert(column, w => w.WriteDateTimeOffset(1, offset))).Code);
    }

    [ConformanceFact]
    public void DateOnlyIsDateAndTimeOnlyIsTimeWithMicroseconds()
    {
        RoundTrip(Col(SpoStorageType.DateOnly), new DateOnly(2026, 1, 5), (w, v) => w.WriteDateOnly(1, v), r => r.GetDateOnly(1));
        var time = Col(SpoStorageType.TimeOnly);
        RoundTrip(time, new TimeOnly(7, 30, 1, 5).Add(TimeSpan.FromTicks(30)), (w, v) => w.WriteTimeOnly(1, v), r => r.GetTimeOnly(1));
        Assert.Equal(SpoValueException.TimeOnlyNotRepresentableCode, Assert.Throws<SpoValueException>(() => Insert(time, w => w.WriteTimeOnly(1, new TimeOnly(1, 2, 3).Add(TimeSpan.FromTicks(7))))).Code);
    }

    [ConformanceFact]
    public void EnumsAreIntegersOrNamesInEveryWidth()
    {
        RoundTrip(Col(SpoStorageType.Int32), Level.High, (w, v) => w.WriteEnum(1, v), r => r.GetEnum<Level>(1), 2);
        RoundTrip(Col(SpoStorageType.Int32), Small.Down, (w, v) => w.WriteEnum(1, v), r => r.GetEnum<Small>(1), -1);
        RoundTrip(Col(SpoStorageType.Int64), Big.Max, (w, v) => w.WriteEnum(1, v), r => r.GetEnum<Big>(1), long.MaxValue);
        RoundTrip(Col(SpoStorageType.Int64), Wide.Top, (w, v) => w.WriteEnum(1, v), r => r.GetEnum<Wide>(1), (long)uint.MaxValue);
        foreach (var format in new[] { SpoEnumFormat.TextCamelCase, SpoEnumFormat.TextPascalCase })
        {
            var members = format == SpoEnumFormat.TextCamelCase ? new SpoEnumMember[] { new("low", 1), new("high", 2) } : LevelMembers;
            var column = Col(SpoStorageType.Int32) with { EnumFormat = format, EnumMembers = members };
            RoundTrip(column, Level.High, (w, v) => w.WriteEnum(1, v), r => r.GetEnum<Level>(1), 2);
            Db.Execute($"DELETE FROM \"{Table}\"");
            Insert(column, w => w.WriteEnum(1, Level.Low));
            Assert.Equal(format == SpoEnumFormat.TextCamelCase ? "low" : "Low", Db.Scalar($"SELECT \"V\" FROM \"{Table}\""));
        }
    }

    [ConformanceFact]
    public void AnEnumValueThatIsNoMemberIsRejectedAsText()
    {
        var column = Col(SpoStorageType.Int32) with { EnumFormat = SpoEnumFormat.TextPascalCase, EnumMembers = LevelMembers };
        Create(column);
        Assert.Equal(SpoValueException.EnumValueUnknownCode, Assert.Throws<SpoValueException>(() => Insert(column, w => w.WriteEnum(1, (Level)9))).Code);
    }

    [ConformanceFact]
    public void AStoredNameThatIsNoMemberStopsTheReadWithSpo1019()
    {
        var column = Col(SpoStorageType.Int32) with { EnumFormat = SpoEnumFormat.TextPascalCase, EnumMembers = LevelMembers };
        Create(column);
        Db.Execute($"INSERT INTO \"{Table}\" (\"Id\", \"V\") VALUES (1, 'low')");
        Assert.Equal(SpoValueException.EnumValueUnknownCode, Assert.Throws<SpoValueException>(() => Read(column, r => r.GetEnum<Level>(1))).Code);
    }

    [ConformanceFact]
    public void WriteNullStoresNullAndIsNullReportsIt()
    {
        foreach (var type in Enum.GetValues<SpoStorageType>())
        {
            var column = Col(type, nullable: true);
            Create(column);
            Insert(column, w => w.WriteNull(1));
            Assert.Null(Raw(null));
            Assert.True(Read(column, r => r.IsNull(1)));
        }
    }

    [ConformanceFact]
    public void NullInANotNullReadIsSpo1075ForEveryTypedGetter()
    {
        var column = Col(SpoStorageType.Int64, nullable: true);
        Create(column);
        Insert(column, w => w.WriteNull(1));
        var getters = new Func<ISpoRowReader, object>[]
        {
            r => r.GetInt64(1), r => r.GetInt32(1), r => r.GetInt16(1), r => r.GetByte(1), r => r.GetBoolean(1), r => r.GetDouble(1),
            r => r.GetSingle(1), r => r.GetDecimal(1), r => r.GetString(1), r => r.GetGuid(1), r => r.GetDateTime(1),
            r => r.GetDateTimeOffset(1), r => r.GetDateOnly(1), r => r.GetTimeOnly(1), r => r.GetBytes(1), r => r.GetEnum<Level>(1),
        };
        foreach (var getter in getters)
            Assert.Equal(SpoValueException.NullInNotNullCode, Assert.Throws<SpoValueException>(() => Read(column, r => getter(r))).Code);
    }

    [ConformanceFact]
    public void AValueOfTheWrongClrTypeThrowsInvalidCast()
    {
        var column = Col(SpoStorageType.String);
        Create(column);
        Assert.Throws<InvalidCastException>(() => Insert(column, w => w.WriteInt32(1, 5)));
    }

    [ConformanceFact]
    public void AnAbsentSlotIsSkippedByTheWriterAndTheCommandKeepsOnlyTheBoundParameters()
    {
        using var command = new NpgsqlCommand();
        var writer = new PostgreSqlRowWriter(command, Binding(Col(SpoStorageType.String), false));
        writer.WriteString(2, "ignored");
        writer.WriteString(99, "out of range");
        Assert.Equal(2, command.Parameters.Count);
    }

    [ConformanceFact]
    public void ARowThatLeavesABoundSlotUnwrittenIsRefusedSoItCannotTakeThePreviousRowsValue()
    {
        using var command = new NpgsqlCommand();
        var writer = new PostgreSqlRowWriter(command, Binding(Col(SpoStorageType.String), false));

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

    [ConformanceFact]
    public void TheUpdatePlanCacheOfATableIsBounded()
    {
        var columns = new List<SchemaColumn> { new("Id", SpoStorageType.Int64, false) };
        for (var i = 1; i <= 10; i++)
            columns.Add(new SchemaColumn("C" + i.ToString(System.Globalization.CultureInfo.InvariantCulture), SpoStorageType.Int64, false));
        var table = new PostgreSqlRowTable(new SchemaTable("Wide", columns, ["Id"]), [.. Enumerable.Range(0, columns.Count)],
            new Frelis.SPO.Core.Sql.SqlRenderer(Frelis.SPO.Provider.PostgreSQL.Sql.PostgreSqlDialect.Instance, PostgreSqlValueConverter.ToStored));

        // Every non-empty set of the ten value columns is its own UPDATE shape: 1023 of them.
        for (var mask = 1; mask < 1 << 10; mask++)
        {
            var set = Enumerable.Range(0, 10).Where(bit => (mask & (1 << bit)) != 0).Select(bit => bit + 1).ToArray();
            var plan = table.UpdatePlan(new SpoRowUpdateKey(new SpoColumnMask(set), null), set, null);
            Assert.Contains("UPDATE", plan.Text, StringComparison.Ordinal);
            Assert.True(table.UpdatePlanCount <= PostgreSqlRowTable.MaxUpdatePlans);
        }

        // A shape that is still cached comes back as the same plan.
        int[] last = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10];
        var key = new SpoRowUpdateKey(new SpoColumnMask(last), null);
        Assert.Same(table.UpdatePlan(key, last, null), table.UpdatePlan(key, last, null));
    }

    [ConformanceFact]
    public void ParametersAreCreatedOnceAndReusedForTheNextRow()
    {
        var column = Col(SpoStorageType.String);
        Create(column);
        using var connection = DataSource.OpenConnection();
        using var command = new NpgsqlCommand($"INSERT INTO \"{Table}\" (\"Id\", \"V\") VALUES (@p0, @p1)", connection);
        var writer = new PostgreSqlRowWriter(command, Binding(column, false));
        var first = command.Parameters[1];
        for (var i = 1; i <= 3; i++)
        {
            writer.WriteInt64(0, i);
            writer.WriteString(1, "row" + i);
            command.ExecuteNonQuery();
        }
        Assert.Same(first, command.Parameters[1]);
        Assert.Equal(2, command.Parameters.Count);
        Assert.Equal("row1,row2,row3", Db.Scalar($"SELECT string_agg(\"V\", ',' ORDER BY \"Id\") FROM \"{Table}\""));
    }

    [ConformanceFact]
    public void ANullRowAndAValueRowCanShareOneWriter()
    {
        var column = Col(SpoStorageType.Int64, nullable: true);
        Create(column);
        using var connection = DataSource.OpenConnection();
        using var command = new NpgsqlCommand($"INSERT INTO \"{Table}\" (\"Id\", \"V\") VALUES (@p0, @p1)", connection);
        var writer = new PostgreSqlRowWriter(command, Binding(column, false));
        foreach (var (id, value) in new (long, long?)[] { (1, null), (2, 20), (3, null), (4, 40) })
        {
            writer.WriteInt64(0, id);
            if (value is { } v)
                writer.WriteInt64(1, v);
            else
                writer.WriteNull(1);
            command.ExecuteNonQuery();
        }
        Assert.Equal(2, command.Parameters.Count);
        Assert.Equal("_,20,_,40", Db.Scalar($"SELECT string_agg(coalesce(\"V\"::text, '_'), ',' ORDER BY \"Id\") FROM \"{Table}\""));
    }
}
