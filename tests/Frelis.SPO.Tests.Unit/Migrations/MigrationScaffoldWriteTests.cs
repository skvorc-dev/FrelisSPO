using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Migrations;

public sealed class MigrationScaffoldWriteTests : IDisposable
{
    private const string ClassName = "M0001_Initial";
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("spo-scaffold-");

    [Fact]
    public void WritesAllArtifactsIntoANewNestedDirectory()
    {
        var destination = Path.Combine(root.FullName, "generated", "migrations");
        var result = Result();

        var paths = result.WriteFiles(destination);

        Assert.Collection(paths,
            path => AssertArtifact(destination, path, ".cs", result.MigrationCode),
            path => AssertArtifact(destination, path, ".sql", result.Script),
            path => AssertArtifact(destination, path, ".snapshot.json", result.Snapshot));
        Assert.Equal(3, Directory.GetFileSystemEntries(destination).Length);
    }

    [Fact]
    public void ARefusedScaffoldCreatesNoDirectory()
    {
        var destination = Path.Combine(root.FullName, "generated", "migrations");
        var result = new SpoMigrationScaffoldResult(ClassName, [],
            [new(SpoScaffoldRefusalKind.TypeChange, "Note", "Body", "Note", "Body", "The type changed.")], "", "", "");

        var error = Assert.Throws<SpoModelException>(() => result.WriteFiles(destination));

        Assert.Equal(SpoModelException.ScaffoldRefused, error.Code);
        Assert.Empty(root.EnumerateFileSystemInfos());
    }

    [Fact]
    public void AnUnchangedModelCreatesNoDirectory()
    {
        var destination = Path.Combine(root.FullName, "generated", "migrations");
        var result = new SpoMigrationScaffoldResult(ClassName, [], [], "", "", "");

        Assert.Empty(result.WriteFiles(destination));
        Assert.Empty(root.EnumerateFileSystemInfos());
    }

    [Fact]
    public void AWriteFailureLeavesNoNewDirectoryOrTemporaryFiles()
    {
        var destination = Path.Combine(root.FullName, "generated", "migrations");
        // The class and SQL names fit a 255-character file name, while the snapshot name exceeds it.
        var result = Result(new string('M', 248));

        Assert.ThrowsAny<IOException>(() => result.WriteFiles(destination));

        Assert.Empty(root.EnumerateFileSystemInfos());
    }

    [Fact]
    public void AWriteFailurePreservesExistingFilesAndDirectories()
    {
        var destination = Path.Combine(root.FullName, "migrations");
        var blockedSql = Path.Combine(destination, ClassName + ".sql");
        Directory.CreateDirectory(blockedSql);
        var existing = Path.Combine(destination, "previous.snapshot.json");
        File.WriteAllText(existing, "previous migration");

        Assert.ThrowsAny<IOException>(() => Result().WriteFiles(destination));

        Assert.True(Directory.Exists(blockedSql));
        Assert.Equal("previous migration", File.ReadAllText(existing));
        Assert.Equal(2, Directory.GetFileSystemEntries(destination).Length);
    }

    [Fact]
    public async Task ConcurrentWritersPublishOnlyOneCompleteScaffold()
    {
        var destination = Path.Combine(root.FullName, "generated", "migrations");
        var result = Result();

        var writes = await Task.WhenAll(Task.Run(Write), Task.Run(Write));

        Assert.Single(writes, static written => written);
        Assert.Equal(3, Directory.GetFileSystemEntries(destination).Length);
        AssertArtifact(destination, Path.Combine(destination, ClassName + ".cs"), ".cs", result.MigrationCode);
        AssertArtifact(destination, Path.Combine(destination, ClassName + ".sql"), ".sql", result.Script);
        AssertArtifact(destination, Path.Combine(destination, ClassName + ".snapshot.json"), ".snapshot.json", result.Snapshot);

        bool Write()
        {
            try
            {
                result.WriteFiles(destination);
                return true;
            }
            catch (IOException)
            {
                return false;
            }
        }
    }

    [Fact]
    public void StagingCleanupFailureAfterPublishingKeepsTheSuccessfulResult()
    {
        var destination = root.CreateSubdirectory("migrations").FullName;
        var result = Result();

        var paths = result.WriteFiles(destination, _ => throw new UnauthorizedAccessException("staging locked"));

        Assert.Collection(paths,
            path => AssertArtifact(destination, path, ".cs", result.MigrationCode),
            path => AssertArtifact(destination, path, ".sql", result.Script),
            path => AssertArtifact(destination, path, ".snapshot.json", result.Snapshot));
        Assert.Single(Directory.EnumerateDirectories(destination, ".spo-scaffold-*"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StagingCleanupFailurePreservesTheOriginalWriteFailure(bool existing)
    {
        var destination = Path.Combine(root.FullName, "migrations");
        if (existing)
            Directory.CreateDirectory(destination);
        var result = Result(new string('M', 248));
        var cleanupFailure = new IOException("staging locked");

        var error = Assert.ThrowsAny<IOException>(() => result.WriteFiles(destination, _ => throw cleanupFailure));

        Assert.NotSame(cleanupFailure, error);
        Assert.Equal(existing, Directory.Exists(destination));
        Assert.Single(Directory.EnumerateDirectories(existing ? destination : root.FullName, ".spo-scaffold-*"));
    }

    private static SpoMigrationScaffoldResult Result(string className = ClassName) =>
        new(className, [new(SpoMigrationOperationKind.CreateTable, "Note")], [], "class Initial {}", "SELECT 1;", "{}");

    private static void AssertArtifact(string destination, string path, string extension, string expected)
    {
        Assert.Equal(Path.Combine(destination, ClassName + extension), path);
        Assert.Equal(expected, File.ReadAllText(path));
    }

    public void Dispose() => root.Delete(recursive: true);
}
