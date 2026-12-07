using System.Globalization;
using System.Text.RegularExpressions;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// Pure selection and naming helpers for dropping leftover test run databases older than the retention window.
/// </summary>
public static partial class LeftoverDatabaseCleanup
{
    /// <summary>Minimum age before a leftover test database may be dropped so concurrent test runs are never touched.</summary>
    public static readonly TimeSpan RetentionAge = TimeSpan.FromHours(6);

    [GeneratedRegex("^spo_(?:run|scratch)_[A-Za-z0-9_]+$", RegexOptions.CultureInvariant)]
    private static partial Regex SqlServerDatabaseNamePattern();

    [GeneratedRegex("^spo_(?:run|scratch|counter)_(?<stamp>\\d{8}[Tt]\\d{6}[Zz])_[0-9a-fA-F]+$", RegexOptions.CultureInvariant)]
    private static partial Regex TimestampedDatabaseNamePattern();

    /// <summary>Creates a test database name carrying a UTC timestamp for providers whose catalog does not record creation time.</summary>
    public static string NewTimestampedDatabaseName(string kind, DateTimeOffset utcNow)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        var stamp = utcNow.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        return "spo_" + kind + "_" + stamp + "_" + Guid.NewGuid().ToString("N")[..12];
    }

    /// <summary>Selects <c>spo_run_*</c> and <c>spo_scratch_*</c> databases strictly older than <paramref name="retention"/>.</summary>
    public static IReadOnlyList<string> SelectByCreatedAt(
        IEnumerable<(string Name, DateTime CreatedAt)> databases,
        DateTime now,
        TimeSpan? retention = null)
    {
        ArgumentNullException.ThrowIfNull(databases);
        var threshold = retention ?? RetentionAge;
        var selected = new List<string>();
        foreach (var (name, createdAt) in databases)
        {
            if (string.IsNullOrEmpty(name) || !SqlServerDatabaseNamePattern().IsMatch(name))
                continue;
            if (now - createdAt > threshold)
                selected.Add(name);
        }
        return selected;
    }

    /// <summary>
    /// Selects <c>spo_run_*</c>, <c>spo_scratch_*</c>, and <c>spo_counter_*</c> databases whose embedded UTC timestamp is
    /// strictly older than <paramref name="retention"/>. Databases without a valid timestamp are kept.
    /// </summary>
    public static IReadOnlyList<string> SelectByEmbeddedUtcTimestamp(
        IEnumerable<string> names,
        DateTimeOffset utcNow,
        TimeSpan? retention = null)
    {
        ArgumentNullException.ThrowIfNull(names);
        var threshold = retention ?? RetentionAge;
        var selected = new List<string>();
        foreach (var name in names)
        {
            if (string.IsNullOrEmpty(name))
                continue;
            var match = TimestampedDatabaseNamePattern().Match(name);
            if (!match.Success)
                continue;
            var stamp = match.Groups["stamp"].Value.ToUpperInvariant();
            if (!DateTimeOffset.TryParseExact(
                    stamp,
                    "yyyyMMdd'T'HHmmss'Z'",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                    out var createdUtc))
                continue;
            if (utcNow - createdUtc > threshold)
                selected.Add(name);
        }
        return selected;
    }
}
