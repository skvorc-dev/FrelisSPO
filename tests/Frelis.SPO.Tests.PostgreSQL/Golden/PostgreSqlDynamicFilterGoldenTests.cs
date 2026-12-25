using Frelis.SPO.Core.Sql;
using Frelis.SPO.Provider.PostgreSQL.Sql;
using Xunit;

namespace Frelis.SPO.Tests.Golden;

/// <summary>Card P1.F18.5 on PostgreSQL: text, JSON and lambda filters and text and LINQ sorts render the same SQL, recorded in the golden files.</summary>
public sealed class PostgreSqlDynamicFilterGoldenTests
{
    private static readonly SqlRenderer Renderer = new(PostgreSqlDialect.Instance, (_, value, _) => value ?? DBNull.Value);
    private static readonly Frelis.SPO.Provider.PostgreSQL.PostgreSqlProvider Provider = new(Npgsql.NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Timeout=1"));

    [Fact]
    public void ScaledDecimalsChangeNoStatement() =>
        Frelis.SPO.Tests.Conformance.ScaledDecimalSql.IsTheSameWithAndWithoutTheSetting(Provider);

    [Fact]
    public void RegisteredFunctionsMatchTheGoldenFile() =>
        GoldenSql.VerifyText("query-registered-function", DynamicFilterGolden.RenderRegisteredFunction(Renderer, PostgreSqlDialect.Instance, Provider));

    [Fact]
    public void ArithmeticAndComputedGroupKeysMatchTheGoldenFile() =>
        GoldenSql.VerifyText("query-arithmetic", DynamicFilterGolden.RenderArithmetic(Renderer, PostgreSqlDialect.Instance, Provider));

    [Fact]
    public void ScalarFunctionsMatchTheGoldenFile() =>
        GoldenSql.VerifyText("query-functions", DynamicFilterGolden.RenderScalarFunctions(Renderer, PostgreSqlDialect.Instance, Provider));

    [Fact]
    public void FiltersInEveryFormMatchTheGoldenFile() =>
        GoldenSql.VerifyText("dynamic-filters", DynamicFilterGolden.RenderFilters(Renderer, PostgreSqlDialect.Instance, Provider));

    [Fact]
    public void SortsInBothFormsMatchTheGoldenFile() => GoldenSql.VerifyText("dynamic-sorts", DynamicFilterGolden.RenderSorts(Renderer, Provider));

    [Fact]
    public void ArgumentsMatchTheLiteralFormAndTheGoldenFile() =>
        GoldenSql.VerifyText("dynamic-arguments", DynamicFilterGolden.RenderArguments(Renderer, PostgreSqlDialect.Instance, Provider));

    [Fact]
    public void WhereWithASpoFilterMatchesTheLambdaAndTheGoldenFile() =>
        GoldenSql.VerifyText("dynamic-where", DynamicFilterGolden.RenderWhere(Renderer, PostgreSqlDialect.Instance, Provider));

    [Fact]
    public void EveryNullRuleLeafAndItsNegationMatchTheGoldenFile() =>
        GoldenSql.VerifyText("null-rule", NullRuleGolden.Render(Renderer, PostgreSqlDialect.Instance, Provider));

    [Fact]
    public void QueriesThroughReferencePathsMatchTheGoldenFile() =>
        GoldenSql.VerifyText("reference-paths", ReferencePathGolden.Render(Renderer, new SqlRenderer(PostgreSqlDialect.Instance, Frelis.SPO.Provider.PostgreSQL.Data.PostgreSqlValueConverter.ToStored), PostgreSqlDialect.Instance, Provider));

    [Fact]
    public void ConditionsOverChildrenMatchTheGoldenFile() =>
        GoldenSql.VerifyText("collection-conditions", CollectionConditionGolden.Render(Renderer, PostgreSqlDialect.Instance, Provider));

    [Fact]
    public void RegisteredChildAggregatesMatchTheGoldenFile() =>
        GoldenSql.VerifyText("registered-child-aggregates", CollectionConditionGolden.RenderRegistered(Renderer, PostgreSqlDialect.Instance, Provider));

    [Fact]
    public void SubtypeConditionsMatchTheGoldenFile() =>
        GoldenSql.VerifyText("subtype-conditions", SubtypeConditionGolden.Render(new SqlRenderer(PostgreSqlDialect.Instance, Frelis.SPO.Provider.PostgreSQL.Data.PostgreSqlValueConverter.ToStored), PostgreSqlDialect.Instance, Provider));

    [Fact]
    public void ReferencePathsInTenantAndCompanyModeCarryTheJoinedClassFiltersInTheJoinMatchTheGoldenFile() =>
        GoldenSql.VerifyText("reference-paths-scoped", ReferencePathScopedGolden.Render(Renderer, PostgreSqlDialect.Instance, Provider));

    [Fact]
    public void ExplicitJoinsInTenantAndCompanyModeScopeEverySideAndALeftJoinInItsOnMatchTheGoldenFile() =>
        GoldenSql.VerifyText("joins-scoped", JoinScopedGolden.Render(Renderer, PostgreSqlDialect.Instance, Provider));

    [Fact]
    public void AReferenceJoinThatDidNotPassTheRowScopeIsRefusedNeverRenderedUnfiltered() =>
        Assert.Equal(Frelis.SPO.Core.ObjectSpace.SpoObjectSpaceException.UnscopedStatement,
            Assert.Throws<Frelis.SPO.Core.ObjectSpace.SpoObjectSpaceException>(() => ReferencePathScopedGolden.RenderDeep(Renderer, PostgreSqlDialect.Instance, Provider, 2, scoped: false)).Code);

    [Fact]
    public void ThePagesStatementsMatchTheGoldenFile() =>
        GoldenSql.VerifyText("paging", PagingGolden.Render(Renderer, PostgreSqlDialect.Instance, Provider));

    [Fact]
    public void TheLookupListStatementsMatchTheGoldenFile() =>
        GoldenSql.VerifyText("lookup-list", LookupGolden.Render(Renderer, PostgreSqlDialect.Instance, Provider));

    [Fact]
    public void TheKeysetPagesStatementsMatchTheGoldenFile() =>
        GoldenSql.VerifyText("keyset-paging", KeysetGolden.Render(Renderer, PostgreSqlDialect.Instance, Provider));

    [Fact]
    public void TheServerCollectionNeighborAndJumpStatementsMatchTheGoldenFile() =>
        GoldenSql.VerifyText("server-collection-paging", KeysetGolden.RenderServerCollection(Renderer, PostgreSqlDialect.Instance, Provider));

    [Fact]
    public void ValueTypeUpdateAndQueriesMatchTheGoldenFile() =>
        GoldenSql.VerifyText("value-types", ValueTypeGolden.Render(Renderer, PostgreSqlDialect.Instance, Provider));
}
