using Npgsql;
using NpgsqlTypes;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Provider.PostgreSQL.Data;
using Xunit;
using Xunit.Abstractions;

namespace Frelis.SPO.Tests.PostgreSQL;

// Card P1.F6.A15b: the cached read by key binds typed parameters (NpgsqlParameter<T>) from the key itself. No server is needed: the
// command is only built here, never run.
public sealed class PostgreSqlTypedKeyParameterTests(ITestOutputHelper output)
{
    private static readonly SchemaColumn GuidKey = new("Id", SpoStorageType.Guid, false);
    private static readonly SchemaColumn IntKey = new("Number", SpoStorageType.Int32, false);
    private static readonly SchemaColumn LongKey = new("Serial", SpoStorageType.Int64, false);
    private static readonly SchemaColumn TextKey = new("Code", SpoStorageType.String, false);

    [Fact]
    public void EachKeyValueBecomesATypedParameterOfItsColumnType()
    {
        var id = Guid.NewGuid();
        var key = new SpoKeyValue(id, 7, 9_000_000_000L, "ab'c");
        SchemaColumn[] columns = [GuidKey, IntKey, LongKey, TextKey];
        Assert.True(PostgreSqlSpoConnection.CanBindTypedKey(columns, key));

        using var command = new NpgsqlCommand();
        PostgreSqlSpoConnection.AddTypedKey(command, columns, key);

        Assert.Equal(4, command.Parameters.Count);
        Assert.Equal(["@p0", "@p1", "@p2", "@p3"], command.Parameters.Select(p => p.ParameterName));
        Assert.Equal(id, Assert.IsType<NpgsqlParameter<Guid>>(command.Parameters[0]).TypedValue);
        Assert.Equal(7, Assert.IsType<NpgsqlParameter<int>>(command.Parameters[1]).TypedValue);
        Assert.Equal(9_000_000_000L, Assert.IsType<NpgsqlParameter<long>>(command.Parameters[2]).TypedValue);
        Assert.Equal("ab'c", Assert.IsType<NpgsqlParameter<string>>(command.Parameters[3]).TypedValue); // data, never part of the text
        Assert.Equal([NpgsqlDbType.Uuid, NpgsqlDbType.Integer, NpgsqlDbType.Bigint, NpgsqlDbType.Text], command.Parameters.Select(p => p.NpgsqlDbType));
    }

    [Fact]
    public void ADifferentValueTypeKeySizeOrTextWithNulIsLeftToTheConverter()
    {
        // The converter throws the errors (InvalidCastException, ArgumentException, SpoValueException), so the typed path must not take these.
        Assert.False(PostgreSqlSpoConnection.CanBindTypedKey([GuidKey], 5));
        Assert.False(PostgreSqlSpoConnection.CanBindTypedKey([IntKey], 5L));
        Assert.False(PostgreSqlSpoConnection.CanBindTypedKey([GuidKey], new SpoKeyValue(Guid.NewGuid(), 1)));
        Assert.False(PostgreSqlSpoConnection.CanBindTypedKey([GuidKey, IntKey], Guid.NewGuid()));
        Assert.False(PostgreSqlSpoConnection.CanBindTypedKey([TextKey], "a\0b"));
        Assert.False(PostgreSqlSpoConnection.CanBindTypedKey([], 5));
        Assert.False(PostgreSqlSpoConnection.CanBindTypedKey([new SchemaColumn("When", SpoStorageType.DateTime, false)], 5));
    }

    [Fact]
    public void ATypedKeyBindsWithoutBoxingTheValue()
    {
        var key = new SpoKeyValue(Guid.NewGuid());
        SchemaColumn[] columns = [GuidKey];
        using var warm = new NpgsqlCommand();
        PostgreSqlSpoConnection.AddTypedKey(warm, columns, key);

        using var command = new NpgsqlCommand();
        var before = GC.GetAllocatedBytesForCurrentThread();
        PostgreSqlSpoConnection.AddTypedKey(command, columns, key);
        var typed = GC.GetAllocatedBytesForCurrentThread() - before;

        // What the read did before: the converter's boxed value in an array of values, then an untyped parameter around it.
        using var untyped = new NpgsqlCommand();
        before = GC.GetAllocatedBytesForCurrentThread();
        var stored = new (SchemaColumn Column, object Value)[1];
        stored[0] = (GuidKey, PostgreSqlValueConverter.ToStored(GuidKey, key.ValueAt(0), "T"));
        var values = new object[1];
        values[0] = stored[0].Value;
        untyped.Parameters.Add(new NpgsqlParameter("@p0", values[0]));
        var boxed = GC.GetAllocatedBytesForCurrentThread() - before;

        output.WriteLine($"one GUID key parameter: {typed} bytes typed, {boxed} bytes boxed");
        Assert.Single(command.Parameters);
#if !DEBUG // the recorded numbers are those of an optimized build
        Assert.True(typed < boxed, $"typed {typed} bytes, boxed {boxed} bytes");
#endif
    }
}
