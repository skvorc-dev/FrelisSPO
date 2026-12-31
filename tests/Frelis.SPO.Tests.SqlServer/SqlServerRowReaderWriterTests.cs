using System.Globalization;
using System.Data;
using Microsoft.Data.SqlClient;
using Frelis.SPO.Abstractions.Data;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Provider.SqlServer;
using Frelis.SPO.Provider.SqlServer.Data;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

public enum RwState
{
    Open = 0,
    InProgress = 1,
    Done = 2,
}

/// <summary>
/// The typed row writer and reader and the value rules of the SQL Server provider (card P1.F12.3). The writer tests need no server:
/// they look at the parameters of a command that is never run. The round trip runs against a server.
/// </summary>
public sealed class SqlServerRowReaderWriterTests(SqlServerFixture fixture) : IClassFixture<SqlServerFixture>
{
    private const int CodeLength = 450;

    // Slot = column index. Code is a unique key, so it is bounded; Note is not.
    private static readonly SchemaTable Table = new(
        "Sample",
        [
            new SchemaColumn("Id", SpoStorageType.Guid, IsNullable: false),
            new SchemaColumn("Flag", SpoStorageType.Boolean, IsNullable: false),
            new SchemaColumn("Small", SpoStorageType.Int32, IsNullable: false),
            new SchemaColumn("Big", SpoStorageType.Int64, IsNullable: false),
            new SchemaColumn("Amount", SpoStorageType.Decimal, IsNullable: false) { Precision = 18, Scale = 4 },
            new SchemaColumn("Ratio", SpoStorageType.Double, IsNullable: false),
            new SchemaColumn("Note", SpoStorageType.String, IsNullable: true),
            new SchemaColumn("Code", SpoStorageType.String, IsNullable: false),
            new SchemaColumn("At", SpoStorageType.DateTime, IsNullable: false),
            new SchemaColumn("Stamp", SpoStorageType.DateTimeOffset, IsNullable: false),
            new SchemaColumn("Data", SpoStorageType.Binary, IsNullable: true),
            new SchemaColumn("Day", SpoStorageType.DateOnly, IsNullable: false),
            new SchemaColumn("Clock", SpoStorageType.TimeOnly, IsNullable: false),
            new SchemaColumn("State", SpoStorageType.Int32, IsNullable: false, EnumFormat: SpoEnumFormat.TextPascalCase,
                EnumMembers: [new SpoEnumMember("Open", 0), new SpoEnumMember("InProgress", 1), new SpoEnumMember("Done", 2)]),
            new SchemaColumn("Level", SpoStorageType.Int32, IsNullable: false),
        ],
        ["Id"]) { UniqueKeys = [["Code"]] };

    private static SqlServerRowBinding Binding()
    {
        var columns = Table.Columns.Cast<SchemaColumn?>().ToArray();
        return new SqlServerRowBinding(
            Table.Name, columns, [.. Enumerable.Range(0, columns.Length)], [.. Enumerable.Range(0, columns.Length).Select(i => "@p" + i)],
            [.. Table.Columns.Select(c => SqlServerParameters.TextLength(Table, c))]);
    }

    private sealed record Row(
        Guid Id, bool Flag, int Small, long Big, decimal Amount, double Ratio, string? Note, string Code, DateTime At, DateTimeOffset Stamp,
        byte[]? Data, DateOnly Day, TimeOnly Clock, RwState State, RwState Level);

    private static readonly Row Sample = new(
        new Guid("0198a7c2-5b1e-7c3d-9a4f-0123456789ab"), true, 42, 1L << 40, 1234.5678m, 0.25, "note", "C-1",
        new DateTime(2026, 11, 14, 8, 30, 15, DateTimeKind.Utc).AddTicks(1234560), new DateTimeOffset(2026, 11, 14, 8, 30, 15, TimeSpan.Zero),
        [1, 2, 3], new DateOnly(2026, 11, 14), new TimeOnly(8, 30, 15), RwState.InProgress, RwState.Done);

    private static void Write(SqlServerRowWriter writer, Row row)
    {
        writer.BeginRow();
        writer.WriteGuid(0, row.Id);
        writer.WriteBoolean(1, row.Flag);
        writer.WriteInt32(2, row.Small);
        writer.WriteInt64(3, row.Big);
        writer.WriteDecimal(4, row.Amount);
        writer.WriteDouble(5, row.Ratio);
        if (row.Note is null)
            writer.WriteNull(6);
        else
            writer.WriteString(6, row.Note);
        writer.WriteString(7, row.Code);
        writer.WriteDateTime(8, row.At);
        writer.WriteDateTimeOffset(9, row.Stamp);
        if (row.Data is null)
            writer.WriteNull(10);
        else
            writer.WriteBytes(10, row.Data);
        writer.WriteDateOnly(11, row.Day);
        writer.WriteTimeOnly(12, row.Clock);
        writer.WriteEnum(13, row.State);
        writer.WriteEnum(14, row.Level);
        writer.EndRow();
    }

    private static Row Read(SqlServerRowReader reader) => new(
        reader.GetGuid(0), reader.GetBoolean(1), reader.GetInt32(2), reader.GetInt64(3), reader.GetDecimal(4), reader.GetDouble(5),
        reader.IsNull(6) ? null : reader.GetString(6), reader.GetString(7), reader.GetDateTime(8), reader.GetDateTimeOffset(9),
        reader.IsNull(10) ? null : reader.GetBytes(10), reader.GetDateOnly(11), reader.GetTimeOnly(12), reader.GetEnum<RwState>(13), reader.GetEnum<RwState>(14));

    private static (SqlCommand Command, SqlServerRowWriter Writer) NewWriter()
    {
        var command = new SqlCommand();
        return (command, new SqlServerRowWriter(command, Binding()));
    }

    [Fact]
    public void EveryParameterHasAnExplicitTypeAndTheColumnsSizeNotTheValues()
    {
        var (command, writer) = NewWriter();
        using var _ = command;

        Write(writer, Sample);

        var p = command.Parameters;
        Assert.Equal(15, p.Count);
        Assert.Equal((SqlDbType.UniqueIdentifier, (object)SqlServerGuids.ToStored(Sample.Id)), (p[0].SqlDbType, p[0].Value));
        Assert.Equal((SqlDbType.Bit, (object)true), (p[1].SqlDbType, p[1].Value));
        Assert.Equal((SqlDbType.Int, (object)42), (p[2].SqlDbType, p[2].Value));
        Assert.Equal((SqlDbType.BigInt, (object)(1L << 40)), (p[3].SqlDbType, p[3].Value));
        Assert.Equal((SqlDbType.Decimal, (byte)18, (byte)4), (p[4].SqlDbType, p[4].Precision, p[4].Scale));
        Assert.Equal(1234.5678m, p[4].Value);
        Assert.Equal(SqlDbType.Float, p[5].SqlDbType);
        // An unbounded text is nvarchar(max); the unique key column has its 450 characters, whatever the value's length.
        Assert.Equal((SqlDbType.NVarChar, -1), (p[6].SqlDbType, p[6].Size));
        Assert.Equal((SqlDbType.NVarChar, CodeLength), (p[7].SqlDbType, p[7].Size));
        Assert.Equal((SqlDbType.DateTime2, (byte)6), (p[8].SqlDbType, p[8].Scale));
        Assert.Equal((SqlDbType.DateTime2, (byte)6), (p[9].SqlDbType, p[9].Scale));
        Assert.Equal(Sample.Stamp.UtcDateTime, p[9].Value);
        Assert.Equal((SqlDbType.VarBinary, -1), (p[10].SqlDbType, p[10].Size));
        Assert.Equal(SqlDbType.Date, p[11].SqlDbType);
        Assert.Equal((SqlDbType.Time, (byte)6), (p[12].SqlDbType, p[12].Scale));
        // A text enum has its fixed length and holds the name; an integer enum holds its number.
        Assert.Equal((SqlDbType.NVarChar, 128, (object)"InProgress"), (p[13].SqlDbType, p[13].Size, p[13].Value));
        Assert.Equal((SqlDbType.Int, (object)2), (p[14].SqlDbType, p[14].Value));
    }

    [Fact]
    public void ANullKeepsTheParametersTypeAndSize()
    {
        var (command, writer) = NewWriter();
        using var _ = command;

        Write(writer, Sample with { Note = null, Data = null });

        Assert.Equal((SqlDbType.NVarChar, -1, (object)DBNull.Value), (command.Parameters[6].SqlDbType, command.Parameters[6].Size, command.Parameters[6].Value));
        Assert.Equal((SqlDbType.VarBinary, (object)DBNull.Value), (command.Parameters[10].SqlDbType, command.Parameters[10].Value));
        // The next row writes a value into the same parameter.
        Write(writer, Sample);
        Assert.Equal("note", command.Parameters[6].Value);
    }

    [Fact]
    public void ARowWithAColumnLeftOutIsRefused()
    {
        var (command, writer) = NewWriter();
        using var _ = command;

        writer.BeginRow();
        writer.WriteGuid(0, Sample.Id);

        Assert.Throws<InvalidOperationException>(writer.EndRow);
    }

    private static string CodeOf(Action<SqlServerRowWriter> write)
    {
        var (command, writer) = NewWriter();
        using var _ = command;
        writer.BeginRow();
        var ex = Assert.Throws<SpoValueException>(() => write(writer));
        Assert.Equal("Sample", ex.Table);
        return ex.Code;
    }

    [Fact]
    public void TheRefusedValuesAreRefusedWithTheCodesOfTheOtherProviders()
    {
        var local = new DateTime(2026, 11, 14, 8, 0, 0, DateTimeKind.Local);
        var utc = new DateTime(2026, 11, 14, 8, 0, 0, DateTimeKind.Utc);

        Assert.Equal(SpoValueException.DateTimeNotUtcCode, CodeOf(w => w.WriteDateTime(8, local)));
        Assert.Equal(SpoValueException.DateTimeNotRepresentableCode, CodeOf(w => w.WriteDateTime(8, utc.AddTicks(1))));
        Assert.Equal(SpoValueException.DateTimeOffsetNotRepresentableCode, CodeOf(w => w.WriteDateTimeOffset(9, new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.FromHours(1)))));
        Assert.Equal(SpoValueException.DateTimeOffsetNotRepresentableCode, CodeOf(w => w.WriteDateTimeOffset(9, new DateTimeOffset(utc.AddTicks(5)))));
        Assert.Equal(SpoValueException.TimeOnlyNotRepresentableCode, CodeOf(w => w.WriteTimeOnly(12, new TimeOnly(1))));
        Assert.Equal(SpoValueException.TextContainsNulCode, CodeOf(w => w.WriteString(6, "a\0b")));
        Assert.Equal(SpoValueException.EnumValueUnknownCode, CodeOf(w => w.WriteEnum(13, (RwState)77)));
        // decimal(18, 4): a fifth fraction digit, or more than fourteen integer digits, is refused, never rounded.
        Assert.Equal(SpoValueException.DecimalNotRepresentableCode, CodeOf(w => w.WriteDecimal(4, 1.00001m)));
        Assert.Equal(SpoValueException.DecimalNotRepresentableCode, CodeOf(w => w.WriteDecimal(4, 123456789012345m)));
    }

    [Fact]
    public void ATextLongerThanItsColumnIsRefusedNotCut()
    {
        Assert.Equal(SpoValueException.TextTooLongCode, CodeOf(w => w.WriteString(7, new string('x', CodeLength + 1))));

        var (command, writer) = NewWriter();
        using var _ = command;
        writer.BeginRow();
        writer.WriteString(7, new string('x', CodeLength));
        writer.WriteString(6, new string('y', 100_000)); // unbounded
        Assert.Equal(CodeLength, ((string)command.Parameters[7].Value).Length);
    }

    [Fact]
    public void ATextThatEndsInASpaceIsRefusedInAKeyOrUniqueColumnAndKeptElsewhere()
    {
        // Code is a unique key: 'A ' could not be told from 'A' by the server. Note is not indexed and keeps its spaces.
        Assert.Equal(SpoValueException.TextTrailingSpaceCode, CodeOf(w => w.WriteString(7, "A ")));
        Assert.Equal(SpoValueException.TextTrailingSpaceCode, CodeOf(w => w.WriteString(7, " ")));
        Assert.Equal(SpoValueException.TextTrailingSpaceCode,
            Assert.Throws<SpoValueException>(() => SqlServerValueConverter.ToStored(Table.Columns[7], "A ", "Sample", CodeLength)).Code);

        var (command, writer) = NewWriter();
        using var _ = command;
        writer.BeginRow();
        writer.WriteString(7, " lead");
        writer.WriteString(7, "");
        writer.WriteString(6, "trail ");
        Assert.Equal("trail ", command.Parameters[6].Value);
    }

    [Fact]
    public void AValueOfATypeTheColumnDoesNotStoreIsAnInvalidCast()
    {
        var (command, writer) = NewWriter();
        using var _ = command;
        writer.BeginRow();

        Assert.Throws<InvalidCastException>(() => writer.WriteString(2, "text"));
        Assert.Throws<InvalidCastException>(() => writer.WriteInt32(6, 1));
        Assert.Throws<InvalidCastException>(() => writer.WriteGuid(3, Guid.NewGuid()));
    }

    [Fact]
    public void TheBoxedConverterFollowsTheSameRules()
    {
        var id = Table.Columns[0];
        var code = Table.Columns[7];
        var state = Table.Columns[13];

        Assert.Equal(SqlServerGuids.ToStored(Sample.Id), SqlServerValueConverter.ToStored(id, Sample.Id, "Sample"));
        Assert.Equal(DBNull.Value, SqlServerValueConverter.ToStored(code, null, "Sample"));
        Assert.Equal("Done", SqlServerValueConverter.ToStored(state, 2, "Sample"));
        Assert.Equal("Done", SqlServerValueConverter.ToStored(state, 2L, "Sample"));
        Assert.Equal("ok", SqlServerValueConverter.ToStored(code, "ok", "Sample", CodeLength));
        Assert.Equal(SpoValueException.TextTooLongCode,
            Assert.Throws<SpoValueException>(() => SqlServerValueConverter.ToStored(code, new string('x', CodeLength + 1), "Sample", CodeLength)).Code);
        Assert.Equal(SpoValueException.EnumValueUnknownCode,
            Assert.Throws<SpoValueException>(() => SqlServerValueConverter.ToStored(state, 9, "Sample")).Code);
    }

    private const string Columns = "[Id], [Flag], [Small], [Big], [Amount], [Ratio], [Note], [Code], [At], [Stamp], [Data], [Day], [Clock], [State], [Level]";

    private static string CreateTable(SqlServerDatabase db, string name)
    {
        var table = $"[{db.Schema}].[{name}]";
        db.Execute($"CREATE TABLE {table} ([Id] uniqueidentifier NOT NULL PRIMARY KEY, [Flag] bit NOT NULL, [Small] int NOT NULL, [Big] bigint NOT NULL, " +
            "[Amount] decimal(18, 4) NOT NULL, [Ratio] float(53) NOT NULL, [Note] nvarchar(max) COLLATE Latin1_General_100_BIN2 NULL, " +
            "[Code] nvarchar(450) COLLATE Latin1_General_100_BIN2 NOT NULL UNIQUE, [At] datetime2(6) NOT NULL, [Stamp] datetime2(6) NOT NULL, " +
            "[Data] varbinary(max) NULL, [Day] date NOT NULL, [Clock] time(6) NOT NULL, [State] nvarchar(10) COLLATE Latin1_General_100_BIN2 NOT NULL, [Level] int NOT NULL)");
        return table;
    }

    public static TheoryData<string> Boundaries => ["sample", "smallest", "largest", "empty"];

    private static Row Boundary(string name) => name switch
    {
        "smallest" => new Row(Guid.Empty, false, int.MinValue, long.MinValue, -99999999999999.9999m, double.MinValue, null, "",
            new DateTime(1, 1, 1, 0, 0, 0, DateTimeKind.Utc), new DateTimeOffset(1, 1, 1, 0, 0, 0, TimeSpan.Zero), null,
            DateOnly.MinValue, TimeOnly.MinValue, RwState.Open, RwState.Open),
        "largest" => new Row(new Guid("ffffffff-ffff-ffff-ffff-ffffffffffff"), true, int.MaxValue, long.MaxValue, 99999999999999.9999m, double.MaxValue,
            new string('ž', 100_000), new string('k', CodeLength),
            new DateTime(9999, 12, 31, 23, 59, 59, DateTimeKind.Utc).AddTicks(9999990), new DateTimeOffset(9999, 12, 31, 23, 59, 59, TimeSpan.Zero).AddTicks(9999990),
            new byte[70_000], DateOnly.MaxValue, new TimeOnly(23, 59, 59).Add(TimeSpan.FromTicks(9999990)), RwState.Done, RwState.Done),
        "empty" => Sample with { Id = new Guid("0198a7c2-5b1e-7c3d-9a4f-000000000001"), Note = " lead and trail ", Code = " lead", Data = [], Amount = 0m, Ratio = 2.2250738585072014E-308 }, // the smallest double SQL Server's float stores
        _ => Sample,
    };

    [ConformanceTheory]
    [MemberData(nameof(Boundaries))]
    public void EverySupportedTypeRoundTripsWithItsBoundaryValues(string boundary)
    {
        using var db = fixture.CreateDatabase();
        var table = CreateTable(db, "rw_" + boundary);
        var row = Boundary(boundary);
        using var connection = new SqlConnection(db.ConnectionString);
        connection.Open();

        using (var insert = connection.CreateCommand())
        {
            insert.CommandText = $"INSERT INTO {table} ({Columns}) VALUES ({string.Join(", ", Enumerable.Range(0, 15).Select(i => "@p" + i))})";
            Write(new SqlServerRowWriter(insert, Binding()), row);
            Assert.Equal(1, insert.ExecuteNonQuery());
        }

        using var select = connection.CreateCommand();
        select.CommandText = $"SELECT {Columns} FROM {table}";
        using var data = select.ExecuteReader();
        Assert.True(data.Read());
        var reader = new SqlServerRowReader(Binding());
        reader.Attach(data);
        var read = Read(reader);

        Assert.Equal(row with { Data = null }, read with { Data = null });
        Assert.Equal(row.Data, read.Data);
        Assert.Equal(DateTimeKind.Utc, read.At.Kind);
        Assert.Equal(TimeSpan.Zero, read.Stamp.Offset);
        // The boxed converter reads the same values.
        Assert.Equal(row.Id, SqlServerValueConverter.FromStored(Table.Columns[0], "Sample", data, 0));
        Assert.Equal(row.Amount, SqlServerValueConverter.FromStored(Table.Columns[4], "Sample", data, 4));
        // An enum stored as text comes back from the boxed converter as its underlying type, as on SQLite and PostgreSQL.
        Assert.Equal((int)row.State, SqlServerValueConverter.FromStored(Table.Columns[13], "Sample", data, 13));
        Assert.Equal(row.Clock, SqlServerValueConverter.FromStored(Table.Columns[12], "Sample", data, 12));
    }

    [ConformanceFact]
    public void ANullReadByATypedGetterIsSpo1075AndAnUnknownEnumNameStopsTheRead()
    {
        using var db = fixture.CreateDatabase();
        var table = $"[{db.Schema}].[rw_null]";
        db.Execute($"CREATE TABLE {table} ([Note] nvarchar(max) NULL, [State] nvarchar(10) NOT NULL)");
        db.Execute($"INSERT INTO {table} ([Note], [State]) VALUES (NULL, N'Vanished')");
        using var connection = new SqlConnection(db.ConnectionString);
        connection.Open();
        using var select = connection.CreateCommand();
        select.CommandText = $"SELECT [Note], [State] FROM {table}";
        using var data = select.ExecuteReader();
        Assert.True(data.Read());
        var reader = new SqlServerRowReader(new SqlServerRowBinding("Sample", [Table.Columns[6], Table.Columns[13]], [0, 1], [null, null], []));
        reader.Attach(data);

        Assert.True(reader.IsNull(0));
        Assert.Equal(SpoValueException.NullInNotNullCode, Assert.Throws<SpoValueException>(() => reader.GetString(0)).Code);
        Assert.Equal(SpoValueException.EnumValueUnknownCode, Assert.Throws<SpoValueException>(() => reader.GetEnum<RwState>(1)).Code);
    }

    [ConformanceFact]
    public void ANullReadIsSpo1075ForEveryTypedGetterWithoutAnIsNullPreCheck()
    {
        using var db = fixture.CreateDatabase();
        var table = $"[{db.Schema}].[rw_null_all]";
        db.Execute($"CREATE TABLE {table} ([Note] nvarchar(max) NULL)");
        db.Execute($"INSERT INTO {table} ([Note]) VALUES (NULL)");
        using var connection = new SqlConnection(db.ConnectionString);
        connection.Open();
        using var select = connection.CreateCommand();
        select.CommandText = $"SELECT [Note] FROM {table}";
        using var data = select.ExecuteReader();
        Assert.True(data.Read());
        var reader = new SqlServerRowReader(new SqlServerRowBinding("Sample", [Table.Columns[6]], [0], [null], []));
        reader.Attach(data);
        var getters = new Func<ISpoRowReader, object>[]
        {
            r => r.GetInt64(0), r => r.GetInt32(0), r => r.GetInt16(0), r => r.GetByte(0), r => r.GetBoolean(0), r => r.GetDouble(0),
            r => r.GetSingle(0), r => r.GetDecimal(0), r => r.GetString(0), r => r.GetGuid(0), r => r.GetDateTime(0),
            r => r.GetDateTimeOffset(0), r => r.GetDateOnly(0), r => r.GetTimeOnly(0), r => r.GetBytes(0), r => r.GetEnum<RwState>(0),
        };
        foreach (var getter in getters)
            Assert.Equal(SpoValueException.NullInNotNullCode, Assert.Throws<SpoValueException>(() => getter(reader)).Code);
    }

    [ConformanceFact]
    public void TheServerKeepsOnePlanForAStatementRunWithAShortAndALongString()
    {
        using var db = fixture.CreateDatabase();
        var marker = "plan_" + Guid.NewGuid().ToString("N");
        var table = $"[{db.Schema}].[{marker}]";
        db.Execute($"CREATE TABLE {table} ([Code] nvarchar(450) COLLATE Latin1_General_100_BIN2 NOT NULL PRIMARY KEY)");
        using var connection = new SqlConnection(db.ConnectionString);
        connection.Open();

        using var plans = connection.CreateCommand();
        plans.CommandText =
            "SELECT COUNT(*) FROM sys.dm_exec_query_stats s CROSS APPLY sys.dm_exec_sql_text(s.sql_handle) t " +
            "WHERE t.text LIKE N'%' + @marker + N'%' AND t.text NOT LIKE N'%dm_exec_query_stats%'";
        plans.Parameters.Add(new SqlParameter("@marker", SqlDbType.NVarChar, 100) { Value = marker });

        // The plan cache belongs to the whole server: parallel tests or memory pressure can evict the plan before it is counted. So the declared
        // size is checked directly (it decides the plan: one per size would be one per length), and the count must be exactly one whenever
        // the plan is still there; an evicted plan is run again, and a count above one is never acceptable.
        var sizes = new HashSet<int>();
        var observed = false;
        for (var attempt = 0; attempt < 5 && !observed; attempt++)
        {
            foreach (var value in new[] { "a", new string('b', 400), "ccc" })
            {
                using var command = connection.CreateCommand();
                command.CommandText = $"SELECT COUNT(*) FROM {table} WHERE [Code] = @p0";
                var parameter = SqlServerParameters.Create("@p0", Table.Columns[7], CodeLength);
                parameter.Value = value;
                command.Parameters.Add(parameter);
                Assert.Equal(0, command.ExecuteScalar());
                sizes.Add(parameter.Size);
            }

            // One plan, not one per string length: the parameter's declared size is the column's, never the value's.
            var count = Convert.ToInt32(plans.ExecuteScalar(), CultureInfo.InvariantCulture);
            Assert.InRange(count, 0, 1);
            observed = count == 1;
        }

        Assert.Single(sizes);
        Assert.True(observed, "The server's plan cache never showed the statement's plan in five runs of three.");
    }
}
