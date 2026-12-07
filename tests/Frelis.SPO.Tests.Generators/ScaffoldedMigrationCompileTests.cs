using System.Runtime.CompilerServices;
using Xunit;

namespace Frelis.SPO.Tests.Generators;

/// <summary>
/// The scaffolded class that turns tenant mode on (card P1.F10.3b-1, D-88) does not compile until the developer names the tenant of the
/// existing rows. The source is the golden file the SQLite tests compare the scaffolder's output with, so this is the emitted text.
/// </summary>
public sealed class ScaffoldedMigrationCompileTests
{
    private static string Golden([CallerFilePath] string testFile = "") =>
        File.ReadAllText(Path.Combine(Path.GetDirectoryName(testFile)!, "..", "Frelis.SPO.Tests.SQLite", "Golden", "scaffold-enable-tenant-mode.cs.txt"));

    [Fact]
    public void TheScaffoldThatTurnsTenantModeOnDoesNotCompileWithoutATenant()
    {
        var run = GeneratorHarness.Run(Golden());

        var error = Assert.Single(run.CompilationErrors);
        Assert.Equal("CS1029", error.Id);
        Assert.Contains("Fill in the tenant", error.GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public void TheScaffoldCompilesOnceTheTenantIsFilledIn()
    {
        var filled = string.Join('\n', Golden().Split('\n').Where(static line => !line.StartsWith("#error", StringComparison.Ordinal)))
            .Replace("existingRows: Guid.Empty", "existingRows: new Guid(\"0195f3a0-0000-7000-8000-00000000000a\")", StringComparison.Ordinal);

        var run = GeneratorHarness.Run(filled);

        Assert.Empty(run.CompilationErrors);
    }
}
