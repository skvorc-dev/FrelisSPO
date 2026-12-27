using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Provider.SQLite;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

/// <summary>The files and options of the migration scaffolder (card P1.F9.4b); the changes themselves are in the conformance suite.</summary>
public sealed class MigrationScaffolderTests : IDisposable
{
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("spo-scaffold-");

    private static SpoMigrationScaffoldResult Scaffold(string? previous = null, SpoMigrationScaffoldOptions? options = null) =>
        SpoMigrationScaffolder.Scaffold(ScaffoldCases.Current().Define(), new SqliteProvider(), previous, options ?? new SpoMigrationScaffoldOptions { Name = "Initial" });

    [Fact]
    public void WriteFilesWritesTheClassTheScriptAndTheSnapshotNamedAfterTheClass()
    {
        var result = Scaffold(options: new SpoMigrationScaffoldOptions { Name = "Initial", ClassName = "M0001_Initial" });

        var paths = result.WriteFiles(directory.FullName);

        Assert.Equal(["M0001_Initial.cs", "M0001_Initial.sql", "M0001_Initial.snapshot.json"], paths.Select(Path.GetFileName));
        Assert.Equal(result.MigrationCode, File.ReadAllText(paths[0]));
        Assert.Equal(result.Script, File.ReadAllText(paths[1]));
        Assert.Equal(result.Snapshot, File.ReadAllText(paths[2]));
        Assert.Contains("public sealed class M0001_Initial : SpoMigration", result.MigrationCode, StringComparison.Ordinal);
        // The snapshot is what the next scaffold starts from: nothing changed, so there is nothing to write.
        var next = Scaffold(File.ReadAllText(paths[2]), new SpoMigrationScaffoldOptions { Version = 2, Name = "Next" });
        Assert.False(next.HasChanges);
        Assert.Empty(next.WriteFiles(directory.FullName));
        Assert.Equal(3, directory.GetFiles().Length);
    }

    [Fact]
    public void WriteFilesNeverOverwritesAndLeavesNothingBehindWhenAFileExists()
    {
        var result = Scaffold();
        File.WriteAllText(Path.Combine(directory.FullName, "Initial.sql"), "mine");

        Assert.Throws<IOException>(() => result.WriteFiles(directory.FullName));

        Assert.Equal(["Initial.sql"], directory.GetFiles().Select(static f => f.Name));
        Assert.Equal("mine", File.ReadAllText(Path.Combine(directory.FullName, "Initial.sql")));
    }

    [Fact]
    public void ThePlaceholderOfAMissingDefaultDoesNotCompileAndNoDatabaseAcceptsIt()
    {
        var before = SpoMigrationScaffolder.Scaffold(ScaffoldCases.Before("add-required-property")!.Define(), new SqliteProvider(), null, new SpoMigrationScaffoldOptions { Name = "M1" });
        var result = Scaffold(before.Snapshot, new SpoMigrationScaffoldOptions { Version = 2, Name = "M2" });

        Assert.Contains("DefaultValue = FILL_IN_DEFAULT_VALUE }", result.MigrationCode, StringComparison.Ordinal);
        Assert.Contains("DEFAULT (FILL_IN_DEFAULT_VALUE)", result.Script, StringComparison.Ordinal);
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "CREATE TABLE t (a INTEGER); ALTER TABLE t ADD COLUMN b TEXT NOT NULL DEFAULT (FILL_IN_DEFAULT_VALUE)";
        Assert.Throws<Microsoft.Data.Sqlite.SqliteException>(() => command.ExecuteNonQuery());
    }

    [Theory]
    [InlineData("1Initial", null, "Migrations", "app")]
    [InlineData("Init ial", null, "Migrations", "app")]
    [InlineData("Initial", "Bad\"Name", "Migrations", "app")]
    [InlineData("Initial", null, "Bad..Namespace", "app")]
    [InlineData("Initial", null, "Migrations", "a'pp")]
    [InlineData("Initial", null, "Migrations", "")]
    public void OptionsThatWouldNotGiveTheAuthoringFormAreRefused(string name, string? className, string space, string stream) =>
        Assert.Throws<ArgumentException>(() => Scaffold(options: new SpoMigrationScaffoldOptions { Name = name, ClassName = className, Namespace = space, Stream = stream }));

    public void Dispose() => directory.Delete(recursive: true);
}
