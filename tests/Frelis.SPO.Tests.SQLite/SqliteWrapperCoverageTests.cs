using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

/// <summary>Card P1.F12.8: every conformance suite has a wrapper on this provider, or an exemption below that says why not.</summary>
public sealed class SqliteWrapperCoverageTests
{
    private static readonly Dictionary<string, string> Exemptions = new(StringComparer.Ordinal)
    {
        ["LegacyGeneratedKeyIsolationTests"] = "SQLite cannot generate the Id part of a tenant-scoped key (SPO1492). LegacyWiringTests covers generated keys with company mode.",
        ["ProviderRangeErrorTests"] = "SPO1262 covers PostgreSQL and SQL Server write errors. SQLite INTEGER stores the full signed 64-bit range.",
        ["SchemaNameTests"] = "SQLite has no schemas and refuses such a model (SPO1001); SchemaNameSqliteTests shows it.",
        ["RowLockTests"] = "SQLite has no row locks (a block holds the database write lock); the suite's own remarks say so.",
        ["SequentialLockTests"] = "SQLite has no row locks (a block holds the database write lock); the suite's own remarks say so.",
    };

    [Fact]
    public void EveryConformanceSuiteHasAWrapperOrAReasonNot()
    {
        var problems = WrapperCoverage.Problems(typeof(SqliteWrapperCoverageTests).Assembly, Exemptions);
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    // The packaged conformance suite asks for the same, but only a run against the packages would show a suite that was forgotten.
    [Fact]
    public void EveryConformanceSuiteDeclaresItsProviderCapabilities()
    {
        var problems = typeof(ConformanceTests).Assembly.GetTypes()
            .Where(type => type.IsAbstract && type.IsSubclassOf(typeof(ConformanceTests)))
            .Where(type => Record.Exception(() => ConformanceRequirements.ForSuite(type)) is not null)
            .Select(type => $"{type.Name} has no entry in ConformanceRequirements.")
            .ToList();
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }
}
