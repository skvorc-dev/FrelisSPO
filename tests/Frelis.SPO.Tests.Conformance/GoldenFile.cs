using System.Runtime.CompilerServices;
using System.Text;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>Compares rendered parameterized SQL with a provider's checked-in baseline.</summary>
public static class GoldenFile
{
    /// <summary>Compares <paramref name="actual"/> with the golden file <paramref name="name"/>, or rewrites the file when <c>SPO_UPDATE_GOLDEN=1</c>.</summary>
    /// <param name="name">The case name.</param>
    /// <param name="actual">The text the provider rendered; several statements are separated by a line break.</param>
    /// <param name="extension">The extension of the file: <c>.sql</c>, or <c>.cs.txt</c> for a scaffolded C# migration (P1.F9.4b), which must not compile into the tests.</param>
    /// <param name="testFile">The calling test file; its folder holds the committed files.</param>
    public static void Verify(string name, string actual, string extension = ".sql", [CallerFilePath] string testFile = "")
    {
        if (Environment.GetEnvironmentVariable("SPO_UPDATE_GOLDEN") == "1")
        {
            var sourceDirectory = Path.GetDirectoryName(testFile) ?? throw new ArgumentException("A caller source file is required.", nameof(testFile));
            File.WriteAllText(Path.Combine(sourceDirectory, name + extension), actual + "\n", new UTF8Encoding(false));
            return;
        }

        var path = Path.Combine(AppContext.BaseDirectory, "Golden", name + extension);
        Assert.True(File.Exists(path), $"Golden file {name}{extension} is missing; run the tests once with SPO_UPDATE_GOLDEN=1 to create it.");
        var expected = Normalize(File.ReadAllText(path));
        if (!string.Equals(expected, actual, StringComparison.Ordinal))
            Assert.Fail($"Golden SQL '{name}' changed (set SPO_UPDATE_GOLDEN=1 locally to accept):\n{Diff(expected, actual)}");
    }

    private static string Normalize(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n').TrimEnd('\n');

    /// <summary>A unified-style line diff (whole statement as context); lines are those of the SQL split at <c>, </c> and keywords' line breaks.</summary>
    private static string Diff(string expected, string actual)
    {
        var a = Wrap(expected);
        var b = Wrap(actual);
        var lcs = new int[a.Length + 1, b.Length + 1];
        for (var i = a.Length - 1; i >= 0; i--)
            for (var j = b.Length - 1; j >= 0; j--)
                lcs[i, j] = a[i] == b[j] ? lcs[i + 1, j + 1] + 1 : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);

        var text = new StringBuilder("--- golden\n+++ actual\n");
        int x = 0, y = 0;
        while (x < a.Length || y < b.Length)
        {
            if (x < a.Length && y < b.Length && a[x] == b[y]) { text.Append("  ").Append(a[x]).Append('\n'); x++; y++; }
            else if (y < b.Length && (x == a.Length || lcs[x, y + 1] >= lcs[x + 1, y])) text.Append("+ ").Append(b[y++]).Append('\n');
            else text.Append("- ").Append(a[x++]).Append('\n');
        }
        return text.ToString();
    }

    // The statements are one line; break them after each comma and before keywords so a diff points at the changed part.
    private static string[] Wrap(string sql) =>
        sql.Replace(", ", ",\n").Replace(" FROM ", "\nFROM ").Replace(" WHERE ", "\nWHERE ").Replace(" SET ", "\nSET ")
            .Replace(" VALUES ", "\nVALUES ").Replace(" AND ", "\nAND ").Split('\n');
}
