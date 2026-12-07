using System.Globalization;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Schema;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

public abstract class RowAccessTests(ProviderFixture fixture) : ConformanceTests(fixture)
{

    private static readonly SchemaTable All = new("AllTypes",
    [
        new("Id", SpoStorageType.Guid, false),
        new("Flag", SpoStorageType.Boolean, true),
        new("Small", SpoStorageType.Int32, true),
        new("Big", SpoStorageType.Int64, true),
        new("Price", SpoStorageType.Decimal, true) { Precision = 18, Scale = 2 }, // SQL Server needs a declared size
        new("Ratio", SpoStorageType.Double, true),
        new("Title", SpoStorageType.String, true),
        new("Key", SpoStorageType.Guid, true),
        new("Moment", SpoStorageType.DateTime, true),
        new("Offset", SpoStorageType.DateTimeOffset, true),
        new("Blob", SpoStorageType.Binary, true),
        new("Version", SpoStorageType.Int64, false),
    ], ["Id"]);

    private ISpoConnection Open(params SchemaTable[] tables)
    {
        var connection = Db.OpenConnection(NewProvider());
        connection.EnsureSchema(new SchemaModel(tables.Length == 0 ? [All] : tables), SpoSchemaMode.CreateOrCheck);
        return connection;
    }

    private object?[] Row(Guid id) =>
    [
        id, true, 7, 1L << 40, 1.50m, 0.25, "text", Guid.NewGuid(),
        Db.Fit(new DateTime(2026, 3, 4, 5, 6, 7, DateTimeKind.Utc).AddTicks(1234)),
        Db.Fit(new DateTimeOffset(2026, 3, 4, 5, 6, 7, Db.Offset(TimeSpan.FromHours(-3))).AddTicks(99)), new byte[] { 0, 1, 255 }, 1L,
    ];

    private static void Save(ISpoConnection connection, SchemaTable table, IReadOnlyList<object?> values)
    {
        using var tx = connection.BeginTransaction();
        connection.Insert(tx, table, values);
        tx.Commit();
    }

    [ConformanceFact]
    public void EveryStorageTypeRoundTrips()
    {
        using var connection = Open();
        var row = Row(Guid.CreateVersion7());
        Save(connection, All, row);

        var read = connection.ReadRow(All, (Guid)row[0]!)!;
        for (var i = 0; i < row.Length; i++)
        {
            if (row[i] is byte[] bytes)
                Assert.Equal(bytes, (byte[])read[i]!);
            else
                Assert.Equal(row[i], read[i]);
        }
        Assert.Equal(DateTimeKind.Utc, ((DateTime)read[8]!).Kind);
        Assert.Equal(Db.Offset(TimeSpan.FromHours(-3)), ((DateTimeOffset)read[9]!).Offset);
        Assert.Equal("1.50", ((decimal)read[4]!).ToString(CultureInfo.InvariantCulture));
    }

    [ConformanceFact]
    public void NullsRoundTripAndMissingRowIsNull()
    {
        using var connection = Open();
        var id = Guid.CreateVersion7();
        Save(connection, All, [id, null, null, null, null, null, null, null, null, null, null, 1L]);
        var read = connection.ReadRow(All, id)!;
        Assert.Equal(id, read[0]);
        Assert.All(read.Skip(1).Take(10), Assert.Null); // the version column is not null
        Assert.Null(connection.ReadRow(All, Guid.NewGuid()));
    }

    [ConformanceFact]
    public void EnumValuesAreStoredAsTheirIntegers()
    {
        using var connection = Open();
        var id = Guid.CreateVersion7();
        Save(connection, All, [id, null, (int)DayOfWeek.Friday, (long)DayOfWeek.Friday, null, null, null, null, null, null, null, 1L]);
        var read = connection.ReadRow(All, id)!;
        Assert.Equal(DayOfWeek.Friday, (DayOfWeek)(int)read[2]!);
        Assert.Equal(5L, read[3]);
    }

    [ConformanceFact]
    public void LaterUuidV7SortsLaterInTheDatabase()
    {
        using var connection = Open();
        var start = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var ids = Enumerable.Range(0, 20).Select(i => Guid.CreateVersion7(start.AddMinutes(i * 1000 + 1))).ToArray();
        foreach (var id in ids.Reverse())
            Save(connection, All, [id, null, null, null, null, null, null, null, null, null, null, 1L]);

        var sorted = Db.Rows("SELECT \"Id\" FROM \"AllTypes\" ORDER BY \"Id\"").Select(r => Db.ToGuid(r[0]!)).ToList();
        Assert.Equal(ids, sorted);
    }

    [ConformanceFact]
    public void NonUtcDateTimeFailsWithCodeAndWritesNothing()
    {
        using var connection = Open();
        var row = Row(Guid.CreateVersion7());
        row[8] = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Local);
        using var tx = connection.BeginTransaction();
        var ex = ThrowsValueError(() => connection.Insert(tx, All, row));
        Assert.Equal(("SPO1007", "AllTypes", "Moment"), (ex.Code, ex.Table, ex.Column));
        tx.Commit();
        Assert.Null(connection.ReadRow(All, (Guid)row[0]!));

        row[8] = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Unspecified);
        using var tx2 = connection.BeginTransaction();
        ThrowsValueError(() => connection.Insert(tx2, All, row));
    }

    [ConformanceFact]
    public void UpdateChangesOnlyTheGivenColumns()
    {
        using var connection = Open();
        var row = Row(Guid.CreateVersion7());
        var id = (Guid)row[0]!;
        Save(connection, All, row);

        using (var tx = connection.BeginTransaction())
        {
            Assert.Equal(0, connection.Update(tx, All, id, [new("Title", "changed")], "Version", 2)); // the row is at version 1
            Assert.Equal(1, connection.Update(tx, All, id, [new("Title", "changed"), new("Small", null)], "Version", 1));
            Assert.Equal(0, connection.Update(tx, All, Guid.NewGuid(), [new("Title", "x")], "Version", 1));
            tx.Commit();
        }

        var read = connection.ReadRow(All, id)!;
        Assert.Equal("changed", read[6]);
        Assert.Null(read[2]);
        Assert.Equal(row[3], read[3]);
        Assert.Equal(row[4], read[4]);
        Assert.Equal(row[9], read[9]);
    }

    [ConformanceFact]
    public void RollbackLeavesTheTableUnchanged()
    {
        using var connection = Open();
        var row = Row(Guid.CreateVersion7());
        var id = (Guid)row[0]!;
        Save(connection, All, row);

        using (var tx = connection.BeginTransaction())
        {
            connection.Update(tx, All, id, [new("Title", "changed")], "Version", 1);
            connection.Insert(tx, All, Row(Guid.CreateVersion7()));
            Assert.Equal("changed", connection.ReadRow(All, id)![6]);
            tx.Rollback();
        }

        Assert.Equal("text", connection.ReadRow(All, id)![6]);
        Assert.Equal(1L, Db.Scalar("SELECT count(*) FROM \"AllTypes\""));
    }

    [ConformanceFact]
    public void DisposingATransactionWithoutCommitRollsBack()
    {
        using var connection = Open();
        var id = Guid.CreateVersion7();
        using (var tx = connection.BeginTransaction())
            connection.Insert(tx, All, [id, null, null, null, null, null, null, null, null, null, null, 1L]);
        Assert.Null(connection.ReadRow(All, id));
    }

    [ConformanceTheory]
    [InlineData("O'Brien")]
    [InlineData("' OR 1=1 --")]
    [InlineData("a; DROP TABLE AllTypes; --")]
    [InlineData("100% _sure_ \\ \"quoted\"")]
    [InlineData("Robert'); DROP TABLE AllTypes;--")]
    public void HostileTextIsStoredAndReadBackLiterally(string text)
    {
        using var connection = Open();
        var id = Guid.CreateVersion7();
        Save(connection, All, [id, null, null, null, null, null, text, null, null, null, null, 1L]);
        Assert.Equal(text, connection.ReadRow(All, id)![6]);

        using (var tx = connection.BeginTransaction())
        {
            Assert.Equal(1, connection.Update(tx, All, id, [new("Title", text + "!")], "Version", 1));
            tx.Commit();
        }
        Assert.Equal(text + "!", connection.ReadRow(All, id)![6]);
        Assert.NotNull(connection.ReadRow(All, id));
    }

    [ConformanceFact]
    public void UnsafeColumnNameIsRejectedBeforeAnySql()
    {
        using var connection = Open();
        using var tx = connection.BeginTransaction();
        Assert.Throws<ArgumentException>(() => connection.Update(tx, All, Guid.NewGuid(), [new("Title\" = 1; --", "x")], "Version", 1));
    }

    [ConformanceFact]
    public void TableWithoutSingleKeyColumnIsRejected()
    {
        var keyless = new SchemaTable("Keyless", [new("A", SpoStorageType.Int32, false)]);
        using var connection = Open(keyless);
        Assert.Throws<InvalidOperationException>(() => connection.ReadRow(keyless, Guid.NewGuid()));
    }

    [ConformanceFact]
    public void WrongValueCountIsRejected()
    {
        using var connection = Open();
        using var tx = connection.BeginTransaction();
        Assert.Throws<ArgumentException>(() => connection.Insert(tx, All, [Guid.NewGuid()]));
    }

    [ConformanceFact]
    public async Task AsyncTwinsWorkAndHonourCancellation()
    {
        await using var connection = Open();
        var row = Row(Guid.CreateVersion7());
        var id = (Guid)row[0]!;
        await using (var tx = await connection.BeginTransactionAsync(CancellationToken.None))
        {
            await connection.InsertAsync(tx, All, row, CancellationToken.None);
            Assert.Equal(1, await connection.UpdateAsync(tx, All, id, [new("Title", "async")], "Version", 1, CancellationToken.None));
            await tx.CommitAsync(CancellationToken.None);
        }
        Assert.Equal("async", (await connection.ReadRowAsync(All, id, CancellationToken.None))![6]);

        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => connection.ReadRowAsync(All, id, cancelled.Token));
        await Assert.ThrowsAsync<OperationCanceledException>(() => connection.BeginTransactionAsync(cancelled.Token));
    }
}
