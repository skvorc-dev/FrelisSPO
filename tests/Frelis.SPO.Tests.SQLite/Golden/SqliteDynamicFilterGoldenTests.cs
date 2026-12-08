using Frelis.SPO.Core.Sql;
using Frelis.SPO.Provider.SQLite.Sql;
using Xunit;

namespace Frelis.SPO.Tests.Golden;

/// <summary>Card P1.F18.5 on SQLite: text, JSON and lambda filters and text and LINQ sorts render the same SQL, recorded in the golden files.</summary>
public sealed class SqliteDynamicFilterGoldenTests
{
    private static readonly SqlRenderer Renderer = new(SqliteDialect.Instance, (_, value, _) => value ?? DBNull.Value);
    private static readonly Frelis.SPO.Provider.SQLite.SqliteProvider Provider = new();

    [Fact]
    public void RegisteredFunctionsMatchTheGoldenFile() =>
        GoldenSql.VerifyText("query-registered-function", DynamicFilterGolden.RenderRegisteredFunction(Renderer, SqliteDialect.Instance, Provider));

    [Fact]
    public void ArithmeticAndComputedGroupKeysMatchTheGoldenFile() =>
        GoldenSql.VerifyText("query-arithmetic", DynamicFilterGolden.RenderArithmetic(Renderer, SqliteDialect.Instance, Provider));

    [Fact]
    public void ScalarFunctionsMatchTheGoldenFile() =>
        GoldenSql.VerifyText("query-functions", DynamicFilterGolden.RenderScalarFunctions(Renderer, SqliteDialect.Instance, Provider));

    [Fact]
    public void FiltersInEveryFormMatchTheGoldenFile() =>
        GoldenSql.VerifyText("dynamic-filters", DynamicFilterGolden.RenderFilters(Renderer, SqliteDialect.Instance, Provider));

    [Fact]
    public void SortsInBothFormsMatchTheGoldenFile() => GoldenSql.VerifyText("dynamic-sorts", DynamicFilterGolden.RenderSorts(Renderer, Provider));

    [Fact]
    public void ArgumentsMatchTheLiteralFormAndTheGoldenFile() =>
        GoldenSql.VerifyText("dynamic-arguments", DynamicFilterGolden.RenderArguments(Renderer, SqliteDialect.Instance, Provider));

    [Fact]
    public void WhereWithASpoFilterMatchesTheLambdaAndTheGoldenFile() =>
        GoldenSql.VerifyText("dynamic-where", DynamicFilterGolden.RenderWhere(Renderer, SqliteDialect.Instance, Provider));

    [Fact]
    public void EveryNullRuleLeafAndItsNegationMatchTheGoldenFile() =>
        GoldenSql.VerifyText("null-rule", NullRuleGolden.Render(Renderer, SqliteDialect.Instance, Provider));

    [Fact]
    public void QueriesThroughReferencePathsMatchTheGoldenFile() =>
        GoldenSql.VerifyText("reference-paths", ReferencePathGolden.Render(Renderer, new SqlRenderer(SqliteDialect.Instance, Frelis.SPO.Provider.SQLite.Data.SqliteValueConverter.ToStored), SqliteDialect.Instance, Provider));

    [Fact]
    public void ConditionsOverChildrenMatchTheGoldenFile() =>
        GoldenSql.VerifyText("collection-conditions", CollectionConditionGolden.Render(Renderer, SqliteDialect.Instance, Provider));

    [Fact]
    public void RegisteredChildAggregatesMatchTheGoldenFile() =>
        GoldenSql.VerifyText("registered-child-aggregates", CollectionConditionGolden.RenderRegistered(Renderer, SqliteDialect.Instance, Provider));

    [Fact]
    public void SubtypeConditionsMatchTheGoldenFile() =>
        GoldenSql.VerifyText("subtype-conditions", SubtypeConditionGolden.Render(new SqlRenderer(SqliteDialect.Instance, Frelis.SPO.Provider.SQLite.Data.SqliteValueConverter.ToStored), SqliteDialect.Instance, Provider));

    [Fact]
    public void ReferencePathsInTenantAndCompanyModeCarryTheJoinedClassFiltersInTheJoinMatchTheGoldenFile() =>
        GoldenSql.VerifyText("reference-paths-scoped", ReferencePathScopedGolden.Render(Renderer, SqliteDialect.Instance, Provider));

    [Fact]
    public void ExplicitJoinsInTenantAndCompanyModeScopeEverySideAndALeftJoinInItsOnMatchTheGoldenFile() =>
        GoldenSql.VerifyText("joins-scoped", JoinScopedGolden.Render(Renderer, SqliteDialect.Instance, Provider));

    [Fact]
    public void AReferenceJoinThatDidNotPassTheRowScopeIsRefusedNeverRenderedUnfiltered() =>
        Assert.Equal(Frelis.SPO.Core.ObjectSpace.SpoObjectSpaceException.UnscopedStatement,
            Assert.Throws<Frelis.SPO.Core.ObjectSpace.SpoObjectSpaceException>(() => ReferencePathScopedGolden.RenderDeep(Renderer, SqliteDialect.Instance, Provider, 2, scoped: false)).Code);

    [Fact]
    public void ThePagesStatementsMatchTheGoldenFile() =>
        GoldenSql.VerifyText("paging", PagingGolden.Render(Renderer, SqliteDialect.Instance, Provider));

    [Fact]
    public void TheLookupListStatementsMatchTheGoldenFile() =>
        GoldenSql.VerifyText("lookup-list", LookupGolden.Render(Renderer, SqliteDialect.Instance, Provider));

    [Fact]
    public void TheKeysetPagesStatementsMatchTheGoldenFile() =>
        GoldenSql.VerifyText("keyset-paging", KeysetGolden.Render(Renderer, SqliteDialect.Instance, Provider));

    [Fact]
    public void TheServerCollectionNeighborAndJumpStatementsMatchTheGoldenFile() =>
        GoldenSql.VerifyText("server-collection-paging", KeysetGolden.RenderServerCollection(Renderer, SqliteDialect.Instance, Provider));

    [Fact]
    public void ValueTypeUpdateAndQueriesMatchTheGoldenFile() =>
        GoldenSql.VerifyText("value-types", ValueTypeGolden.Render(Renderer, SqliteDialect.Instance, Provider));
}
