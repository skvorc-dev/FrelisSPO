using Xunit;

namespace Frelis.SPO.Benchmarks.Comparison.Tests;

// The regression sets TMPDIR for the test process and restores it before another test can use it.
[CollectionDefinition("SQLite comparison process environment", DisableParallelization = true)]
public sealed class SqliteProcessEnvironmentCollection;

[Collection("SQLite comparison process environment")]
public sealed class SqliteDurabilityPathTests
{
    [Fact]
    public void NormalDurabilityUsesTheRegisteredPathUnderASymlinkedTempDirectory()
    {
        if (!OperatingSystem.IsLinux())
            return;

        var originalTemp = Environment.GetEnvironmentVariable("TMPDIR");
        var root = Directory.CreateTempSubdirectory("spo-comparison-durability-");
        try
        {
            var physical = root.CreateSubdirectory("physical");
            var linked = Directory.CreateSymbolicLink(Path.Combine(root.FullName, "linked"), physical.FullName);
            Environment.SetEnvironmentVariable("TMPDIR", linked.FullName);

            using var target = DatabaseTarget.Create(SqliteStorageMode.TempFileNormal);
            Assert.Equal(linked.FullName, Path.GetDirectoryName(target.FilePath));
            using var connection = target.OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA synchronous";
            Assert.Equal(1L, Assert.IsType<long>(command.ExecuteScalar()));
        }
        finally
        {
            Environment.SetEnvironmentVariable("TMPDIR", originalTemp);
            root.Delete(recursive: true);
        }
    }
}
