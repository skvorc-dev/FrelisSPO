using Microsoft.Data.Sqlite;
using Frelis.SPO.Provider.SQLite;
using Frelis.SPO.Provider.SQLite.Data;
using Frelis.SPO.Provider.SQLite.Sql;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// Audit finding 6: a pooled connection keeps its prepared commands by SQL text; the user's Dispose gives one back.
public sealed class CommandReuseTests
{
    private static SqlitePooledConnection NewConnection()
    {
        var connection = new SqliteProvider().Open("Data Source=:memory:");
        return new SqlitePooledConnection(new SqliteConnectionPool(new SqliteProvider(), "Data Source=:memory:"), connection);
    }

    private static SqliteCommand Lease(SqlitePooledConnection c, string text, params object?[] values) =>
        c.Lease(text, null, values, SqliteDialect.Instance.ParameterMarker);

    [Fact]
    public void ACommandIsReusedWithNewValuesOfAnotherType()
    {
        var c = NewConnection();
        var m = SqliteDialect.Instance.ParameterMarker(0);
        var sql = $"SELECT {m}";
        var first = Lease(c, sql, 5L);
        Assert.Equal(5L, first.ExecuteScalar());
        first.Dispose();
        var second = Lease(c, sql, "text");
        Assert.Same(first, second);
        Assert.Equal("text", second.ExecuteScalar());
        second.Dispose();
        var third = Lease(c, sql, new byte[] { 1, 2 });
        Assert.Same(first, third);
        Assert.Equal(new byte[] { 1, 2 }, (byte[])third.ExecuteScalar()!);
        third.Dispose();
        c.Close();
    }

    [Fact]
    public void ANestedUseOfTheSameTextGetsAFreshCommand()
    {
        var c = NewConnection();
        var sql = $"SELECT {SqliteDialect.Instance.ParameterMarker(0)}";
        var outer = Lease(c, sql, 1L);
        var inner = Lease(c, sql, 2L);
        Assert.NotSame(outer, inner);
        Assert.Equal(2L, inner.ExecuteScalar());
        Assert.Equal(1L, outer.ExecuteScalar());
        inner.Dispose();
        outer.Dispose();
        c.Close();
    }

    [Fact]
    public void TheCacheStaysAtItsBoundAndLongTextsAndBigValuesAreNotKept()
    {
        var c = NewConnection();
        for (var i = 0; i < SqlitePooledConnection.MaxCommands + 6; i++)
        {
            using var command = Lease(c, $"SELECT {i}");
            Assert.Equal((long)i, command.ExecuteScalar());
        }
        Assert.Equal(SqlitePooledConnection.MaxCommands, c.CachedCount);

        var before = c.CachedCount;
        using (var longText = Lease(c, "SELECT 1 /*" + new string('x', SqlitePooledConnection.MaxCommandTextLength) + "*/"))
            Assert.Equal(1L, longText.ExecuteScalar());
        Assert.Equal(before, c.CachedCount);

        var sql = $"SELECT length({SqliteDialect.Instance.ParameterMarker(0)})";
        using (var big = Lease(c, sql, new string('y', SqlitePooledConnection.MaxCachedValueLength + 1)))
            Assert.Equal((long)SqlitePooledConnection.MaxCachedValueLength + 1, big.ExecuteScalar());
        using var again = Lease(c, sql, "abc");
        Assert.Equal(3L, again.ExecuteScalar());
        c.Close();
    }
}

// The row commands of inserts and updates stay prepared on the pooled connection across transactions.
public sealed class RowCommandReuseTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"spo-rowcmd-{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        foreach (var file in new[] { _path, _path + "-wal", _path + "-shm" })
            File.Delete(file);
    }

    [Fact]
    public void InsertAndUpdateCommandsAreKeptAcrossTransactionsAndWriteTheNewValues()
    {
        var definition = new Frelis.SPO.Core.Model.SpoModelBuilder().AddModule<Frelis.SPO.Tests.Conformance.IncludeModule>().Define();
        using var factory = Frelis.SPO.Core.Model.SpoDataLayers.Create(d => d.Default(definition, o => o.UseSqlite($"Data Source={_path}")));
        var ids = new List<Guid>();
        for (var i = 0; i < 3; i++)
        {
            using var space = factory.CreateObjectSpace();
            var region = space.CreateObject<Frelis.SPO.Tests.Conformance.IncRegion>();
            region.Name = "name " + i;
            ids.Add(region.Id);
            space.CommitChanges();
        }
        for (var i = 0; i < 3; i++)
        {
            using var space = factory.CreateObjectSpace();
            var region = space.GetObjectByKey<Frelis.SPO.Tests.Conformance.IncRegion>(ids[i])!;
            region.Name = "renamed " + i;
            space.CommitChanges();
        }
        using (var reader = factory.CreateObjectSpace())
        {
        var names = reader.Query<Frelis.SPO.Tests.Conformance.IncRegion>().Select(r => r.Name).ToList();
        names.Sort(StringComparer.Ordinal);
        Assert.Equal(["renamed 0", "renamed 1", "renamed 2"], names);
        }

        var provider = (SqliteProvider)((Frelis.SPO.Core.Model.SpoObjectSpaceFactory)factory).Layer(null).Provider;
        var pool = provider.LayerPool(((Frelis.SPO.Core.Model.SpoObjectSpaceFactory)factory).Layer(null).ConnectionString!)!;
        Assert.Equal(1, pool.IdleCount);
    }
}
