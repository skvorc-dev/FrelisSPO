using System.Reflection;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// Meta-check for card P1.F12.8: every conformance suite (an abstract class derived from <see cref="ConformanceTests"/>) must have a
/// wrapper in each provider's test assembly, or an entry in that provider's exemption list that says why it has none.
/// </summary>
public static class WrapperCoverage
{
    /// <summary>The conformance suites of this assembly: abstract classes derived from <see cref="ConformanceTests"/>.</summary>
    public static IReadOnlyList<Type> Suites() =>
        typeof(ConformanceTests).Assembly.GetTypes()
            .Where(t => t is { IsAbstract: true, IsGenericTypeDefinition: false } && t != typeof(ConformanceTests) && typeof(ConformanceTests).IsAssignableFrom(t))
            .OrderBy(t => t.Name, StringComparer.Ordinal)
            .ToArray();

    /// <summary>Names of the suites that no non-abstract class of <paramref name="providerAssembly"/> derives from.</summary>
    public static IReadOnlyList<string> Missing(Assembly providerAssembly)
    {
        ArgumentNullException.ThrowIfNull(providerAssembly);
        var wrappers = providerAssembly.GetTypes().Where(t => !t.IsAbstract).ToArray();
        return Suites().Where(s => !wrappers.Any(w => s.IsAssignableFrom(w))).Select(s => s.Name).ToArray();
    }

    /// <summary>
    /// Problems to report: suites with no wrapper and no exemption, and exemptions that are no longer needed (so a list cannot go stale).
    /// </summary>
    public static IReadOnlyList<string> Problems(Assembly providerAssembly, IReadOnlyDictionary<string, string> exemptions)
    {
        ArgumentNullException.ThrowIfNull(exemptions);
        var missing = Missing(providerAssembly);
        var problems = new List<string>();
        problems.AddRange(missing.Where(m => !exemptions.ContainsKey(m)).Select(m => $"no wrapper and no exemption: {m}"));
        problems.AddRange(exemptions.Keys.Where(k => !missing.Contains(k)).Select(k => $"exemption not needed (wrapper exists or suite is gone): {k}"));
        return problems;
    }
}
