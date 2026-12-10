using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

/// <summary>Card P1.F12.8: every conformance suite has a wrapper on this provider, or an exemption below that says why not.</summary>
public sealed class SqlServerWrapperCoverageTests
{
    private static readonly Dictionary<string, string> Exemptions = new(StringComparer.Ordinal)
    {
        ["DatabaseKeySchemaTests"] = "SQL Server cannot activate a model with [SpoDatabaseKey] yet (SPO1491, card P1.F20.1); there is nothing to run.",
        ["DatabaseKeyReferenceTests"] = "SQL Server cannot activate a model with [SpoDatabaseKey] yet (SPO1491, card P1.F20.1); there is nothing to run.",
        ["DatabaseKeyTests"] = "SQL Server cannot activate a model with [SpoDatabaseKey] yet (SPO1491, card P1.F20.1); there is nothing to run.",
        ["LegacyGeneratedKeyIsolationTests"] = "SQL Server refuses database-generated key and legacy marker models (SPO1491, SPO1502).",
        ["LegacyWiringTests"] = "The legacy link class requires database-generated keys and both legacy system columns (SPO1491, SPO1502, SPO1504). LegacyLinkShapeTests covers the CheckOnly refusal separately.",
        ["LegacyDeleteMarkerTests"] = "SQL Server cannot activate a model with a legacy delete marker yet (SPO1502, card P1.F20.3a); there is nothing to run.",
        ["LegacyTypeColumnTests"] = "SQL Server reads no generated key back yet, so it cannot add a type row (card P1.F20.7, SPO1491); not proven there.",
        ["LegacyLockCounterTests"] = "SQL Server cannot activate a model with a legacy lock counter yet (SPO1504, card P1.F20.3b); there is nothing to run.",
        ["SideBySideTests"] = "The hand-written legacy schema uses database-generated keys and both legacy system columns, which SQL Server refuses (SPO1491, SPO1502, SPO1504).",
        ["LegacyAuditColumnTests"] = "SQL Server cannot activate a legacy-mapped model yet (SPO1502, SPO1504, card P1.F20.4); there is nothing to run.",
        ["SchemaNameTests"] = "SQL Server does not declare named schemas yet and refuses such a model (SPO1001, card P1.F20.5); there is nothing to run.",
        ["DatabaseValueTests"] = "SQL Server cannot activate a model with [SpoDatabaseValue] yet (SPO1507, card P1.F20.6); there is nothing to run.",
        ["ConstraintViolationTests"] = "SqlServerConstraintViolationTests covers the same errors (its remarks say why); decided in the card for P1.F12.7.",
    };

    [Fact]
    public void EveryConformanceSuiteHasAWrapperOrAReasonNot()
    {
        var problems = WrapperCoverage.Problems(typeof(SqlServerWrapperCoverageTests).Assembly, Exemptions);
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }
}
