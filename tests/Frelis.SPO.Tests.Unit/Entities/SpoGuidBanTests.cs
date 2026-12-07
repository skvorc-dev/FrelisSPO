using System.Text.RegularExpressions;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Entities;

/// <summary>Production code makes its Guids with SpoGuid, which keeps version-7 keys in the order they were made.</summary>
public sealed partial class SpoGuidBanTests
{
    // The justified exceptions: the file under src/ and how many uses it may have. A further use in the same file fails too.
    private static readonly Dictionary<string, int> Allowed = new(StringComparer.Ordinal)
    {
        // SpoGuid itself: it takes the time, version, variant and random bits from the runtime and sets the counter.
        ["Frelis.SPO.Abstractions/Entities/SpoGuid.cs"] = 1,

        // The generator suggests a new entity id in a diagnostic, at build time. It stores no row and cannot see the internal helper
        // (it does not reference Abstractions); a random id is the better suggestion there.
        ["Frelis.SPO.Generators/SpoMetadataGenerator.cs"] = 1,
    };

    [Fact]
    public void NoProductionCodeMakesAGuidOutsideSpoGuid()
    {
        var source = Path.Combine(RepositoryRoot(), "src");
        var found = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories))
        {
            var name = Path.GetRelativePath(source, file).Replace('\\', '/');
            if (name.Split('/').Any(static part => part is "bin" or "obj"))
                continue;

            var number = 0;
            foreach (var line in File.ReadLines(file))
            {
                number++;
                // A line that is only a comment may name the banned calls.
                if (line.TrimStart().StartsWith("//", StringComparison.Ordinal))
                    continue;

                for (var uses = Banned().Count(line); uses > 0; uses--)
                {
                    if (!found.TryGetValue(name, out var lines))
                        found.Add(name, lines = []);
                    lines.Add(number);
                }
            }
        }

        var wrong = found.Where(use => use.Value.Count > Allowed.GetValueOrDefault(use.Key))
            .Select(use => $"src/{use.Key}: line(s) {string.Join(", ", use.Value)}")
            .Order(StringComparer.Ordinal)
            .ToList();
        Assert.True(wrong.Count == 0, "Use SpoGuid.NewVersion7 instead of Guid.CreateVersion7 or Guid.NewGuid:\n" + string.Join('\n', wrong));

        // An exception that is gone leaves the list, so that it cannot cover a new use later.
        foreach (var (name, count) in Allowed)
            Assert.Equal(count, found.GetValueOrDefault(name)?.Count ?? 0);
    }

    [Theory]
    [InlineData("var id = Guid.CreateVersion7();", 1)]
    [InlineData("var id = System.Guid.NewGuid().ToString(\"N\");", 1)]
    [InlineData("Func<Guid> make = Guid.NewGuid;", 1)]
    [InlineData("using static System.Guid;", 1)]
    [InlineData("var id = SpoGuid.NewVersion7();", 0)]
    public void TheBanSeesEveryWayOfWritingTheCall(string line, int uses) => Assert.Equal(uses, Banned().Count(line));

    [GeneratedRegex(@"\bGuid\s*\.\s*(CreateVersion7|NewGuid)\b|\busing\s+static\s+(global::)?(System\.)?Guid\s*;")]
    private static partial Regex Banned();

    private static string RepositoryRoot()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
            if (File.Exists(Path.Combine(folder.FullName, "FrankenSPO.slnx")))
                return folder.FullName;
        throw new InvalidOperationException("The repository root was not found above the test's folder.");
    }
}
