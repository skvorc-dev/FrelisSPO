using System.Data.SqlTypes;
using Microsoft.Data.SqlClient;
using Frelis.SPO.Provider.SqlServer;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

/// <summary>
/// The stored form of a Guid on SQL Server (card P1.F12.3): reversible, and ordered by the server as the Guid's text is ordered, so
/// version-7 values are stored in time order.
/// </summary>
public sealed class SqlServerGuidOrderTests(SqlServerFixture fixture) : IClassFixture<SqlServerFixture>
{
    private static IEnumerable<Guid> Samples(int count, int seed)
    {
        var random = new Random(seed);
        var bytes = new byte[16];
        yield return Guid.Empty;
        yield return new Guid("ffffffff-ffff-ffff-ffff-ffffffffffff");
        for (var i = 0; i < count; i++)
        {
            random.NextBytes(bytes);
            yield return new Guid(bytes);
        }
    }

    // The order of the Guid's text, which is the order of its big-endian bytes: what PostgreSQL's uuid and a big-endian blob give.
    private static int TextOrder(Guid left, Guid right)
    {
        Span<byte> a = stackalloc byte[16];
        Span<byte> b = stackalloc byte[16];
        left.TryWriteBytes(a, bigEndian: true, out _);
        right.TryWriteBytes(b, bigEndian: true, out _);
        return Math.Sign(a.SequenceCompareTo(b));
    }

    [Fact]
    public void TheStoredFormIsReversibleForEveryGuid()
    {
        foreach (var guid in Samples(5000, seed: 12))
        {
            var stored = SqlServerGuids.ToStored(guid);

            Assert.Equal(guid, SqlServerGuids.FromStored(stored));
            Assert.Equal(guid, SqlServerGuids.ToStored(SqlServerGuids.FromStored(guid)));
        }
        Assert.Equal(Guid.Empty, SqlServerGuids.ToStored(Guid.Empty));
    }

    [Fact]
    public void TheArrangementIsFixed()
    {
        // Pinned: stored data depends on it, so it can never change.
        var stored = SqlServerGuids.ToStored(new Guid("00112233-4455-6677-8899-aabbccddeeff"));

        Assert.Equal(new Guid("ffeeddcc-bbaa-9988-6677-001122334455"), stored);
        Assert.Equal(new Guid("00112233-4455-6677-8899-aabbccddeeff"), SqlServerGuids.FromStored(stored));
    }

    [Fact]
    public void TwoGuidsNeverShareAStoredForm()
    {
        var samples = Samples(5000, seed: 3).Distinct().ToList();

        Assert.Equal(samples.Count, samples.Select(SqlServerGuids.ToStored).Distinct().Count());
    }

    [Fact]
    public void SqlServersComparisonOfTheStoredFormsIsTheOrderOfTheText()
    {
        // SqlGuid compares as the server's uniqueidentifier does, so this runs without a server; the server test below asks the server.
        var samples = Samples(1500, seed: 7).ToList();
        for (var i = 1; i < samples.Count; i++)
        {
            var (left, right) = (samples[i - 1], samples[i]);
            var server = Math.Sign(new SqlGuid(SqlServerGuids.ToStored(left)).CompareTo(new SqlGuid(SqlServerGuids.ToStored(right))));

            Assert.Equal(TextOrder(left, right), server);
        }
    }

    [Fact]
    public void Version7GuidsOfLaterMillisecondsAreStoredInLaterOrder()
    {
        var start = new DateTimeOffset(2026, 11, 14, 8, 0, 0, TimeSpan.Zero);
        var guids = Enumerable.Range(0, 2000).Select(i => Guid.CreateVersion7(start.AddMilliseconds(i * 37))).ToList();

        for (var i = 1; i < guids.Count; i++)
        {
            var earlier = new SqlGuid(SqlServerGuids.ToStored(guids[i - 1]));
            var later = new SqlGuid(SqlServerGuids.ToStored(guids[i]));

            Assert.True(earlier.CompareTo(later) < 0, $"position {i}");
        }
    }

    [ConformanceFact]
    public void TheServersOrderByIsTheOrderOfTheTextAndVersion7GuidsComeInTimeOrder()
    {
        using var db = fixture.CreateDatabase();
        var table = $"[{db.Schema}].[guid_order]";
        db.Execute($"CREATE TABLE {table} ([id] uniqueidentifier NOT NULL PRIMARY KEY, [seq] int NOT NULL)");
        var start = new DateTimeOffset(2026, 11, 14, 8, 0, 0, TimeSpan.Zero);
        var guids = Samples(300, seed: 21).Distinct()
            .Concat(Enumerable.Range(0, 300).Select(i => Guid.CreateVersion7(start.AddMilliseconds(i * 11)))).ToList();

        using var connection = new SqlConnection(db.ConnectionString);
        connection.Open();
        for (var i = 0; i < guids.Count; i++)
        {
            using var insert = connection.CreateCommand();
            insert.CommandText = $"INSERT INTO {table} ([id], [seq]) VALUES (@id, @seq)";
            insert.Parameters.Add(new SqlParameter("@id", System.Data.SqlDbType.UniqueIdentifier) { Value = SqlServerGuids.ToStored(guids[i]) });
            insert.Parameters.Add(new SqlParameter("@seq", System.Data.SqlDbType.Int) { Value = i });
            insert.ExecuteNonQuery();
        }

        var byServer = new List<Guid>();
        using (var select = connection.CreateCommand())
        {
            select.CommandText = $"SELECT [id] FROM {table} ORDER BY [id]";
            using var reader = select.ExecuteReader();
            while (reader.Read())
                byServer.Add(SqlServerGuids.FromStored(reader.GetGuid(0)));
        }

        var byText = guids.ToList();
        byText.Sort(TextOrder);
        Assert.Equal(byText, byServer);
        // The version-7 values keep their time order among themselves.
        Assert.Equal(guids.Skip(guids.Count - 300), byServer.Where(g => g.Version == 7 && guids.IndexOf(g) >= guids.Count - 300));
    }

    [ConformanceFact]
    public void AStoredParameterFindsTheRowAndTheServersTextOfItIsTheStoredForm()
    {
        using var db = fixture.CreateDatabase();
        var table = $"[{db.Schema}].[guid_find]";
        db.Execute($"CREATE TABLE {table} ([id] uniqueidentifier NOT NULL PRIMARY KEY)");
        var guid = new Guid("0198a7c2-5b1e-7c3d-9a4f-0123456789ab");
        var stored = SqlServerGuids.ToStored(guid);
        db.Execute($"INSERT INTO {table} ([id]) VALUES ('{stored:D}')");

        using var connection = new SqlConnection(db.ConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT LOWER(CONVERT(nvarchar(36), [id])) FROM {table} WHERE [id] = @id";
        command.Parameters.Add(new SqlParameter("@id", System.Data.SqlDbType.UniqueIdentifier) { Value = stored });

        // A literal and a parameter of the same stored value are the same value on the server; its own text shows the stored form.
        Assert.Equal(stored.ToString("D"), command.ExecuteScalar());
    }
}
