using Frelis.SPO.Core.Sql;
using Frelis.SPO.Provider.SqlServer.Sql;
using Xunit;

namespace Frelis.SPO.Tests.Golden;

/// <summary>Card P1.F18.5 on SQL Server: text, JSON and lambda filters and text and LINQ sorts render the same SQL, recorded in the golden files.</summary>
public sealed class SqlServerDynamicFilterGoldenTests
{
    private static readonly SqlServerDialect Dialect = new("dbo");
    private static readonly SqlRenderer Renderer = new(Dialect, (_, value, _) => value ?? DBNull.Value);
    private static readonly Frelis.SPO.Provider.SqlServer.SqlServerProvider Provider = new("Server=127.0.0.1,1;Connect Timeout=1");

    [Fact]
    public void ScaledDecimalsChangeNoStatement() =>
        Frelis.SPO.Tests.Conformance.ScaledDecimalSql.IsTheSameWithAndWithoutTheSetting(Provider);

    [Fact]
    public void RegisteredFunctionsMatchTheGoldenFile() =>
        GoldenSql.VerifyText("query-registered-function", DynamicFilterGolden.RenderRegisteredFunction(Renderer, Dialect, Provider));

    [Fact]
    public void ArithmeticAndComputedGroupKeysMatchTheGoldenFile() =>
        GoldenSql.VerifyText("query-arithmetic", DynamicFilterGolden.RenderArithmetic(Renderer, Dialect, Provider));

    [Fact]
    public void ScalarFunctionsMatchTheGoldenFile() =>
        GoldenSql.VerifyText("query-functions", DynamicFilterGolden.RenderScalarFunctions(Renderer, Dialect, Provider));

    [Fact]
    public void FiltersInEveryFormMatchTheGoldenFile() => GoldenSql.VerifyText("dynamic-filters", DynamicFilterGolden.RenderFilters(Renderer, Dialect, Provider));

    [Fact]
    public void SortsInBothFormsMatchTheGoldenFile() => GoldenSql.VerifyText("dynamic-sorts", DynamicFilterGolden.RenderSorts(Renderer, Provider));

    [Fact]
    public void ArgumentsMatchTheLiteralFormAndTheGoldenFile() => GoldenSql.VerifyText("dynamic-arguments", DynamicFilterGolden.RenderArguments(Renderer, Dialect, Provider));

    [Fact]
    public void WhereWithASpoFilterMatchesTheLambdaAndTheGoldenFile() =>
        GoldenSql.VerifyText("dynamic-where", DynamicFilterGolden.RenderWhere(Renderer, Dialect, Provider));

    [Fact]
    public void EveryNullRuleLeafAndItsNegationMatchTheGoldenFile() =>
        GoldenSql.VerifyText("null-rule", NullRuleGolden.Render(Renderer, Dialect, Provider));

    [Fact]
    public void QueriesThroughReferencePathsMatchTheGoldenFile() =>
        GoldenSql.VerifyText("reference-paths", ReferencePathGolden.Render(Renderer, Provider.Renderer, Dialect, Provider));

    [Fact]
    public void ConditionsOverChildrenMatchTheGoldenFile() =>
        GoldenSql.VerifyText("collection-conditions", CollectionConditionGolden.Render(Renderer, Dialect, Provider));

    [Fact]
    public void RegisteredChildAggregatesMatchTheGoldenFile() =>
        GoldenSql.VerifyText("registered-child-aggregates", CollectionConditionGolden.RenderRegistered(Renderer, Dialect, Provider));

    [Fact]
    public void SubtypeConditionsMatchTheGoldenFile() =>
        GoldenSql.VerifyText("subtype-conditions", SubtypeConditionGolden.Render(Provider.Renderer, Dialect, Provider));

    [Fact]
    public void ReferencePathsInTenantAndCompanyModeCarryTheJoinedClassFiltersInTheJoinMatchTheGoldenFile() =>
        GoldenSql.VerifyText("reference-paths-scoped", ReferencePathScopedGolden.Render(Renderer, Dialect, Provider));

    [Fact]
    public void ExplicitJoinsInTenantAndCompanyModeScopeEverySideAndALeftJoinInItsOnMatchTheGoldenFile() =>
        GoldenSql.VerifyText("joins-scoped", JoinScopedGolden.Render(Renderer, Dialect, Provider));

    [Fact]
    public void AReferenceJoinThatDidNotPassTheRowScopeIsRefusedNeverRenderedUnfiltered() =>
        Assert.Equal(Frelis.SPO.Core.ObjectSpace.SpoObjectSpaceException.UnscopedStatement,
            Assert.Throws<Frelis.SPO.Core.ObjectSpace.SpoObjectSpaceException>(() => ReferencePathScopedGolden.RenderDeep(Renderer, Dialect, Provider, 2, scoped: false)).Code);

    [Fact]
    public void AStatementOverTheParameterLimitIsATypedErrorBeforeItIsSent()
    {
        // Three joins repeat the tenant and every active company: 3 x 800 companies cannot fit in one command.
        var error = Assert.Throws<Frelis.SPO.Core.Query.SpoQueryNotSupportedException>(() => ReferencePathScopedGolden.RenderDeep(Renderer, Dialect, Provider, 800));
        Assert.Equal("SPO1013", error.Code);
        Assert.Contains(Dialect.MaxParameters.ToString(System.Globalization.CultureInfo.InvariantCulture), error.Message, StringComparison.Ordinal);
        // The same query with few companies renders, and the limit is counted in parameters.
        Assert.True(ReferencePathScopedGolden.RenderDeep(Renderer, Dialect, Provider, 100).Parameters.Count <= Dialect.MaxParameters);
    }

    [Fact]
    public void ThePagesStatementsMatchTheGoldenFile() =>
        GoldenSql.VerifyText("paging", PagingGolden.Render(Renderer, Dialect, Provider));

    [Fact]
    public void TheLookupListStatementsMatchTheGoldenFile() =>
        GoldenSql.VerifyText("lookup-list", LookupGolden.Render(Renderer, Dialect, Provider));

    [Fact]
    public void TheKeysetPagesStatementsMatchTheGoldenFile() =>
        GoldenSql.VerifyText("keyset-paging", KeysetGolden.Render(Renderer, Dialect, Provider));

    [Fact]
    public void TheServerCollectionNeighborAndJumpStatementsMatchTheGoldenFile() =>
        GoldenSql.VerifyText("server-collection-paging", KeysetGolden.RenderServerCollection(Renderer, Dialect, Provider));

    [Fact]
    public void ValueTypeUpdateAndQueriesMatchTheGoldenFile() =>
        GoldenSql.VerifyText("value-types", ValueTypeGolden.Render(Renderer, Dialect, Provider));
}
