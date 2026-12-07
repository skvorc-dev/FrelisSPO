using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

/// <summary>Card P1.F12.8: every conformance suite has a wrapper on this provider, or an exemption below that says why not.</summary>
public sealed class PostgreSqlWrapperCoverageTests
{
    private static readonly Dictionary<string, string> Exemptions = new(StringComparer.Ordinal)
    {
    };

    [Fact]
    public void EveryConformanceSuiteHasAWrapperOrAReasonNot()
    {
        var problems = WrapperCoverage.Problems(typeof(PostgreSqlWrapperCoverageTests).Assembly, Exemptions);
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }
}
