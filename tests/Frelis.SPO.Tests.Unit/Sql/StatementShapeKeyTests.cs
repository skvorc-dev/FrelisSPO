using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Sql;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Sql;

public sealed class StatementShapeKeyTests
{
    private static readonly Guid Entity = Guid.Parse("0198a7c2-5b1e-7c3d-9a4f-000000000001");

    private static StatementShapeKeyBuilder Shape(StatementOperation operation = StatementOperation.SelectByKey) =>
        new StatementShapeKeyBuilder().Operation(operation).LockClause(0).Context(true, false, 1).Entity(Entity).FieldMask(null).IncludeDeleted(false);

    private static StatementShapeKey Key(StatementShapeKeyBuilder builder) => builder.TryBuild(out var key) ? key : throw new InvalidOperationException("uncacheable");

    private static SpoPredicate Where(object value, SpoComparisonOperator op = SpoComparisonOperator.Equal) =>
        new SpoAndPredicate(new SpoComparisonPredicate("Amount", op, value), new SpoNullCheckPredicate("Note", true));

    private sealed record Unknown : SpoPredicate;

    [Fact]
    public void EqualShapesAreEqualAndTheValueIsNotPartOfTheKey()
    {
        var five = Key(Shape().Filters(Where(5)));
        var six = Key(Shape().Filters(Where(6)));

        Assert.Equal(five, six);
        Assert.Equal(five.GetHashCode(), six.GetHashCode());
    }

    [Fact]
    public void ADifferentOperationFilterOperatorOrValueTypeIsAnotherKey()
    {
        var baseline = Key(Shape().Filters(Where(5)));

        Assert.NotEqual(baseline, Key(Shape(StatementOperation.SelectWhere).Filters(Where(5))));
        Assert.NotEqual(baseline, Key(Shape().Filters(Where(5, SpoComparisonOperator.LessThan))));
        Assert.NotEqual(baseline, Key(Shape().Filters(Where(5L)))); // the parameter's type
        Assert.NotEqual(baseline, Key(Shape().Filters(new SpoAndPredicate(new SpoNullCheckPredicate("Amount", false), new SpoNullCheckPredicate("Note", true)))));
        Assert.NotEqual(baseline, Key(Shape().Filters(null)));
        Assert.NotEqual(Key(Shape().Filters(new SpoConstantPredicate(true))), Key(Shape().Filters(new SpoConstantPredicate(false)))); // a folded boolean decides the text
    }

    [Fact]
    public void ADifferentFieldMaskCompanyBucketIncludeDeletedStateOrLockGetsItsOwnKey()
    {
        StatementShapeKeyBuilder Full(bool[]? mask = null, int companies = 1, bool deleted = false, int lockClause = 0) =>
            new StatementShapeKeyBuilder().Operation(StatementOperation.SelectByKey).LockClause(lockClause).Context(true, true, companies)
                .Entity(Entity).Filters(null).FieldMask(mask).IncludeDeleted(deleted);

        var baseline = Key(Full());

        Assert.NotEqual(baseline, Key(Full(mask: [false, true, false])));
        Assert.NotEqual(Key(Full(mask: [false, true, false])), Key(Full(mask: [false, false, true])));
        Assert.NotEqual(baseline, Key(Full(companies: 2)));
        Assert.NotEqual(baseline, Key(Full(deleted: true)));
        Assert.NotEqual(baseline, Key(Full(lockClause: 1)));
        Assert.Equal(baseline, Key(Full(companies: 1)));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(3, 4)]
    [InlineData(4, 4)]
    [InlineData(5, 8)]
    [InlineData(17, 32)]
    [InlineData(64, 64)]
    [InlineData(65, 128)]
    [InlineData(129, 256)]
    public void TheCompanyListIsBucketed(int count, int bucket) => Assert.Equal(bucket, StatementShapeKeyBuilder.CompanyBucket(count));

    [Fact]
    public void ThreeAndFourCompaniesShareAKeyAndOneAndTwoDoNot()
    {
        StatementShapeKey Of(int n) => Key(new StatementShapeKeyBuilder().Context(false, true, n).Entity(Entity));

        Assert.Equal(Of(3), Of(4));
        Assert.NotEqual(Of(1), Of(2));
        Assert.NotEqual(Of(2), Of(3));
    }

    [Fact]
    public void ATenantValueIsNeverPartOfTheKey()
    {
        var one = Key(Shape().Filters(new SpoScopePredicate("TenantId", Guid.NewGuid())));
        var two = Key(Shape().Filters(new SpoScopePredicate("TenantId", Guid.NewGuid())));

        Assert.Equal(one, two);
    }

    [Fact]
    public void KeysetShapesSeparateColumnsOperatorsAndCollationsButShareValues()
    {
        var predicate = new SpoKeysetComparisonPredicate("Name", SpoComparisonOperator.GreaterThan, "a", "ordinal");
        StatementShapeKey Of(SpoPredicate value) => Key(Shape().Filters(value));

        Assert.Equal(Of(predicate), Of(predicate with { Value = "b" }));
        Assert.NotEqual(Of(predicate), Of(predicate with { Column = "Title" }));
        Assert.NotEqual(Of(predicate), Of(predicate with { Operator = SpoComparisonOperator.LessThan }));
        Assert.NotEqual(Of(predicate), Of(predicate with { Collation = null }));
        Assert.NotEqual(Of(new SpoRowComparisonPredicate(["Name", "Id"], SpoComparisonOperator.GreaterThan, ["a", 1])),
            Of(new SpoRowComparisonPredicate(["Id", "Name"], SpoComparisonOperator.GreaterThan, [1, "a"])));
    }

    [Fact]
    public void KeyedExistsSeparatesHierarchyLayoutsAndSharesFilterValues()
    {
        var id = new SchemaColumn("Id", SpoStorageType.Int32, false);
        var amount = new SchemaColumn("Amount", SpoStorageType.Int32, false);
        var root = new SchemaTable("Root", [id], ["Id"]);

        StatementShapeKey Of(string levelName, int threshold)
        {
            var level = new SchemaTable(levelName, [id, amount], ["Id"]);
            var read = new SchemaTable("Root", [id, amount], ["Id"])
            {
                Shape = new SchemaReadShape([new(root, true), new(level, true)], [0, 1]),
            };
            return Key(Shape().Filters(new SpoKeyedExistsPredicate(read,
                new SpoComparisonPredicate("Amount", SpoComparisonOperator.GreaterThan, threshold))));
        }

        Assert.Equal(Of("Invoice", 1), Of("Invoice", 2));
        Assert.NotEqual(Of("Invoice", 1), Of("Receipt", 1));
    }

    [Fact]
    public void AnUnknownFilterNodeMakesTheShapeUncacheable()
    {
        Assert.False(Shape().Filters(new SpoAndPredicate(new Unknown(), new SpoConstantPredicate(true))).TryBuild(out var key));
        Assert.Null(key);
        Assert.False(Shape().MarkUncacheable().TryBuild(out _));
    }
}
