using Frelis.SPO.Core.Diagnostics;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Diagnostics;

/// <summary>The reference tables of <c>site/diagnostics.md</c> list exactly what the code has (card P1.F23.7).</summary>
public sealed class DiagnosticsReferenceTests
{
    // The data rows of the table between the two markers of a name, as their cells without the backquotes.
    private static List<string[]> Rows(string name)
    {
        var page = File.ReadAllText(PagePath());
        var start = page.IndexOf($"<!-- {name}:start -->", StringComparison.Ordinal);
        var end = page.IndexOf($"<!-- {name}:end -->", StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start, $"site/diagnostics.md has no '{name}' markers.");
        return [.. page[start..end].Split('\n').Where(static line => line.StartsWith('|')).Skip(2)
            .Select(static line => line.Trim().Trim('|').Split('|', StringSplitOptions.TrimEntries).Select(static cell => cell.Trim('`')).ToArray())];
    }

    private static string PagePath()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "FrankenSPO.slnx")))
                return Path.Combine(directory.FullName, "site", "diagnostics.md");
        throw new InvalidOperationException("The repository root was not found.");
    }

    [Fact]
    public void TheEventTableListsEveryEventWithItsNumber() => Assert.Equal(
        Enum.GetValues<SpoTraceEvent>().Select(static e => ((int)e + " " + e)).Order(StringComparer.Ordinal),
        Rows("events").Select(static row => row[0] + " " + row[1]).Order(StringComparer.Ordinal));

    [Fact]
    public void TheSpanAndTagTablesListWhatTheCodeEmits()
    {
        Assert.Equal(SpoActivities.SpanNames, Rows("spans").Select(static row => row[0]));
        Assert.Equal(SpoActivities.TagNames, Rows("tags").Select(static row => row[0]));
    }

    [Fact]
    public void TheInstrumentTableListsEveryInstrumentWithItsUnit() =>
        Assert.Equal(SpoMetrics.Instruments, Rows("instruments").Select(static row => (row[0], row[1])));
}
