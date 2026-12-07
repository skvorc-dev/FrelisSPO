using Microsoft.Data.Sqlite;
using Frelis.SPO.Provider.SQLite;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

public sealed class SqliteOpenSettingsTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"spo-open-{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { "", "-wal", "-shm" })
            File.Delete(_path + suffix);
    }

    private static object? Scalar(SqliteConnection c, string pragma)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = pragma;
        return cmd.ExecuteScalar();
    }

    [Theory]
    [InlineData(":memory:")]
    [InlineData("FILE")]
    public void ForeignKeysAndBusyTimeoutAreOnAfterOpen(string source)
    {
        var cs = source == "FILE" ? $"Data Source={_path}" : $"Data Source={source}";
        using var connection = new SqliteProvider().Open(cs);
        Assert.Equal(1L, Scalar(connection, "PRAGMA foreign_keys"));
        Assert.Equal(5000L, Scalar(connection, "PRAGMA busy_timeout"));
    }

    [Fact]
    public void FileDatabaseIsInWalModeOnFirstAndLaterOpens()
    {
        var cs = $"Data Source={_path}";
        var provider = new SqliteProvider();
        using (var first = provider.Open(cs))
            Assert.Equal("wal", Scalar(first, "PRAGMA journal_mode"));
        using var second = provider.Open(cs);
        Assert.Equal("wal", Scalar(second, "PRAGMA journal_mode"));
    }

    [Fact]
    public void MemoryDatabaseKeepsItsOwnJournalMode()
    {
        using var connection = new SqliteProvider().Open("Data Source=:memory:");
        Assert.Equal("memory", Scalar(connection, "PRAGMA journal_mode"));
    }

    [Fact]
    public void RecreatedFileGetsWalAgain()
    {
        var cs = $"Data Source={_path}";
        var provider = new SqliteProvider();
        using (provider.Open(cs)) { }
        SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { "", "-wal", "-shm" })
            File.Delete(_path + suffix);
        using var again = provider.Open(cs);
        Assert.Equal("wal", Scalar(again, "PRAGMA journal_mode"));
    }

    [Fact]
    public void ForeignKeysAreEnforcedOnAPooledConnectionThatLeftThemOff()
    {
        var cs = $"Data Source={_path}";
        var provider = new SqliteProvider();
        using (var raw = provider.Open(cs))
        {
            Scalar(raw, "PRAGMA foreign_keys = OFF");
        }
        using var next = provider.Open(cs);
        Assert.Equal(1L, Scalar(next, "PRAGMA foreign_keys"));
    }
}
