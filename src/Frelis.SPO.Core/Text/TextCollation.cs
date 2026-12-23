// SPDX-License-Identifier: MIT
// Copyright (c) 2026 FrankenSPO contributors. See LICENSE in the repository root.
// Contributed by the copyright holder under MIT, 2026-11-16, from a consumer project of the same owner.

using System.Collections.Concurrent;
using System.Globalization;

namespace Frelis.SPO.Core.Text;

/// <summary>One FrankenSPO collation (D-154): the general Unicode order or a culture's alphabet, optionally ignoring case.</summary>
/// <remarks>
/// <para>The same comparison runs in the database (a provider registers <see cref="Compare"/> under <see cref="SqlName"/>) and in memory (the
/// filter evaluator of write gates), so both give one answer. Texts the culture's order cannot tell apart are ordered by code point
/// (case-sensitive) or by their invariant lower case (ignoring case), so the order is total and stable for one ICU version.</para>
/// <para>The order comes from the process's ICU library. An index built under another version may be in the wrong order, so the provider
/// records <see cref="Version"/> in the database and rebuilds the indexes when it changes.</para>
/// </remarks>
internal sealed class TextCollation
{
    /// <summary>The prefix of every SQL collation name FrankenSPO registers.</summary>
    internal const string SqlPrefix = "spo_";

    /// <summary>The longest culture name taken; real names are far shorter.</summary>
    private const int MaxNameLength = 40;

    private static readonly ConcurrentDictionary<(string Name, bool IgnoreCase), TextCollation> Cache = new();

    private readonly CompareInfo compareInfo;
    private readonly CompareOptions options;

    private TextCollation(string name, string sqlName, CompareInfo compareInfo, bool ignoreCase)
    {
        Name = name;
        SqlName = sqlName;
        this.compareInfo = compareInfo;
        IgnoreCase = ignoreCase;
        options = ignoreCase ? CompareOptions.IgnoreCase : CompareOptions.None;
        Version = VersionOf(() => compareInfo.Version);
        Comparison = Compare;
    }

    /// <summary>The declared name: <c>unicode</c> or a culture name, as first resolved (a provider maps it to a native collation).</summary>
    public string Name { get; }

    /// <summary>The SQL name, for example <c>spo_hr_hr_ci</c>; a safe identifier built from a validated name.</summary>
    public string SqlName { get; }

    /// <summary>Whether two texts that differ only in case are equal.</summary>
    public bool IgnoreCase { get; }

    /// <summary>The version of the collation data (ICU version and sort id, or the operating system's version) this process compares with.</summary>
    public string Version { get; }

    /// <summary><see cref="Compare"/> as a delegate, made once.</summary>
    public Comparison<string> Comparison { get; }

    /// <summary>Whether this process runs with invariant globalization, where every culture compares by code point.</summary>
    /// <remarks>Probed by behavior, so it holds however the mode was set (project property, runtime config or environment).</remarks>
    internal static bool InvariantGlobalization { get; } = CultureInfo.InvariantCulture.CompareInfo.Compare("a", "B", CompareOptions.None) > 0;

    /// <summary>The recorded version of a culture's order.</summary>
    /// <param name="sortVersion">Reads the culture's sort version.</param>
    /// <returns>ICU version and sort id; where .NET compares with the operating system's own functions (iOS), that system's version.</returns>
    internal static string VersionOf(Func<SortVersion> sortVersion)
    {
        try
        {
            var version = sortVersion();
            return string.Create(CultureInfo.InvariantCulture, $"{version.FullVersion}/{version.SortId}");
        }
        catch (PlatformNotSupportedException)
        {
            // Hybrid globalization, the default on iOS, has no sort version. The order belongs to the system and can change only with it, so
            // indexes are rebuilt after a system update.
            return string.Create(CultureInfo.InvariantCulture, $"os/{Environment.OSVersion.Version}");
        }
    }

    /// <summary>The SQL name of a collation, without resolving the culture: <c>spo_</c>, the name in lower case with <c>-</c> as <c>_</c>, and <c>_ci</c> when it ignores case.</summary>
    /// <param name="name">A name that passed <see cref="IsValidName"/>.</param>
    /// <param name="ignoreCase">Whether it ignores case.</param>
    internal static string SqlNameOf(string name, bool ignoreCase)
    {
        if (!IsValidName(name))
            throw new ArgumentException("The collation name is not valid.", nameof(name));
        return SqlPrefix + name.ToLowerInvariant().Replace('-', '_') + (ignoreCase ? "_ci" : string.Empty);
    }

    /// <summary>Whether a declared name has the form of <c>unicode</c> or a culture name: ASCII letters, digits and <c>-</c>, at most 40 characters.</summary>
    internal static bool IsValidName(string? name) =>
        !string.IsNullOrEmpty(name) && name.Length <= MaxNameLength && name[0] != '-' && name[^1] != '-'
        && name.All(static c => c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '-');

    /// <summary>Resolves a declared collation, or returns null when this process cannot provide it.</summary>
    /// <param name="name"><c>unicode</c> or a culture name.</param>
    /// <param name="ignoreCase">Whether it ignores case.</param>
    /// <param name="invariantGlobalization">Whether the process runs with invariant globalization (a test passes true).</param>
    /// <returns>The collation; null for a malformed or unknown name, or for any name under invariant globalization (fail closed).</returns>
    internal static TextCollation? TryResolve(string name, bool ignoreCase, bool invariantGlobalization)
    {
        if (invariantGlobalization || !IsValidName(name))
            return null;
        var sqlName = SqlNameOf(name, ignoreCase);
        if (Cache.TryGetValue((sqlName, ignoreCase), out var known))
            return known;
        CompareInfo compareInfo;
        if (string.Equals(name, "unicode", StringComparison.OrdinalIgnoreCase))
            compareInfo = CultureInfo.InvariantCulture.CompareInfo;
        else
        {
            try
            {
                var culture = CultureInfo.GetCultureInfo(name, predefinedOnly: true);
                // The invariant culture's name is empty, so it cannot be named here; "unicode" is its name.
                if (culture.Name.Length == 0)
                    return null;
                compareInfo = culture.CompareInfo;
            }
            catch (CultureNotFoundException)
            {
                return null;
            }
        }
        return Cache.GetOrAdd((sqlName, ignoreCase), new TextCollation(name, sqlName, compareInfo, ignoreCase));
    }

    /// <summary>Resolves a collation from its SQL name as <see cref="SqlNameOf"/> makes it (for a name read back from a database), or returns null.</summary>
    /// <param name="sqlName">A name such as <c>spo_hr_hr_ci</c>.</param>
    /// <param name="invariantGlobalization">Whether the process runs with invariant globalization.</param>
    internal static TextCollation? TryResolveSqlName(string sqlName, bool invariantGlobalization)
    {
        if (!sqlName.StartsWith(SqlPrefix, StringComparison.OrdinalIgnoreCase))
            return null;
        var name = sqlName[SqlPrefix.Length..];
        var ignoreCase = name.EndsWith("_ci", StringComparison.OrdinalIgnoreCase);
        if (ignoreCase)
            name = name[..^3];
        var collation = TryResolve(name.Replace('_', '-'), ignoreCase, invariantGlobalization);
        return collation is not null && string.Equals(collation.SqlName, sqlName, StringComparison.OrdinalIgnoreCase) ? collation : null;
    }

    /// <summary>Compares two texts in this collation's order; texts the order cannot tell apart are told apart as the remarks of the class say.</summary>
    /// <param name="left">The first text.</param>
    /// <param name="right">The second text.</param>
    /// <returns>Less than zero, zero, or greater than zero, as <paramref name="left"/> sorts before, with, or after <paramref name="right"/>.</returns>
    public int Compare(string? left, string? right)
    {
        if (ReferenceEquals(left, right))
            return 0;
        if (left is null)
            return -1;
        if (right is null)
            return 1;
        var order = compareInfo.Compare(left, right, options);
        if (order != 0)
            return order;
        return IgnoreCase
            ? string.CompareOrdinal(left.ToLowerInvariant(), right.ToLowerInvariant())
            : string.CompareOrdinal(left, right);
    }

    /// <summary>Lower-cases a text the same way on every machine: the SQL case function FrankenSPO registers.</summary>
    /// <param name="text">The text, or null.</param>
    /// <returns>The text in invariant lower case, or null.</returns>
    public static string? ToLower(string? text) => text?.ToLowerInvariant();
}
