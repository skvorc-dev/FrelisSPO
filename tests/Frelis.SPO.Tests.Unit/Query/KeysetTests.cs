using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Query;

/// <summary>The shape of the keyset condition (card P1.F18.4); the SQL of each provider is in the golden files.</summary>
public sealed class KeysetTests
{
    private static KeysetKey Key(string name, bool descending, bool nullable, SpoStorageType type = SpoStorageType.Int32, string? collation = null) =>
        new(name, new SchemaColumn(name, type, nullable), descending, collation, nullable, collation is null);

    private static readonly KeysetKey Id = Key("Id", false, false, SpoStorageType.Guid);

    private static SpoNullCheckPredicate Null(string column, bool isNull) => new(column, isNull);

    private static SpoKeysetComparisonPredicate Cmp(string column, SpoComparisonOperator op, object value, string? collation = null) => new(column, op, value, collation);

    [Fact]
    public void AscendingAfterANullIsTheRestOfTheNullBucketOrAnyValue()
    {
        var predicate = Keyset.After([Key("Due", false, true), Id], [null, 7], null);
        Assert.Equal(new SpoOrPredicate(
            new SpoAndPredicate(Null("Due", true), Cmp("Id", SpoComparisonOperator.GreaterThan, 7)),
            Null("Due", false)), predicate);
    }

    [Fact]
    public void AscendingAfterAValueIsGreaterOrEqualAndLater()
    {
        var predicate = Keyset.After([Key("Due", false, true), Id], [3, 7], null);
        Assert.Equal(new SpoOrPredicate(
            new SpoAndPredicate(Null("Due", false), Cmp("Due", SpoComparisonOperator.GreaterThan, 3)),
            new SpoAndPredicate(new SpoAndPredicate(Null("Due", false), Cmp("Due", SpoComparisonOperator.Equal, 3)), Cmp("Id", SpoComparisonOperator.GreaterThan, 7))), predicate);
    }

    [Fact]
    public void DescendingPutsTheNullBucketLastSoNothingFollowsANullButItsOwnRest()
    {
        var after = Keyset.After([Key("Due", true, true), Id], [null, 7], null);
        Assert.Equal(new SpoAndPredicate(Null("Due", true), Cmp("Id", SpoComparisonOperator.GreaterThan, 7)), after);

        var value = Keyset.After([Key("Due", true, true), Id], [3, 7], null);
        Assert.Equal(new SpoOrPredicate(
            new SpoOrPredicate(new SpoAndPredicate(Null("Due", false), Cmp("Due", SpoComparisonOperator.LessThan, 3)), Null("Due", true)),
            new SpoAndPredicate(new SpoAndPredicate(Null("Due", false), Cmp("Due", SpoComparisonOperator.Equal, 3)), Cmp("Id", SpoComparisonOperator.GreaterThan, 7))), value);
    }

    [Fact]
    public void AKeyThatIsNeverNullHasNoNullTests()
    {
        var predicate = Keyset.After([Key("Bucket", true, false), Id], [2, 7], null);
        Assert.Equal(new SpoOrPredicate(Cmp("Bucket", SpoComparisonOperator.LessThan, 2),
            new SpoAndPredicate(Cmp("Bucket", SpoComparisonOperator.Equal, 2), Cmp("Id", SpoComparisonOperator.GreaterThan, 7))), predicate);
    }

    [Fact]
    public void ACollationTravelsWithTheComparison()
    {
        var predicate = Keyset.After([Key("Name", false, false, SpoStorageType.String, "spo_hr_hr"), Id], ["a", 7], null);
        Assert.Equal(new SpoOrPredicate(Cmp("Name", SpoComparisonOperator.GreaterThan, "a", "spo_hr_hr"),
            new SpoAndPredicate(Cmp("Name", SpoComparisonOperator.Equal, "a", "spo_hr_hr"), Cmp("Id", SpoComparisonOperator.GreaterThan, 7))), predicate);
    }

    [Fact]
    public void ThePrimaryKeyAloneIsOneComparison() =>
        Assert.Equal(Cmp("Id", SpoComparisonOperator.GreaterThan, 7), Keyset.After([Id], [7], null));

    [Fact]
    public void ANullInAKeyThatCannotBeNullIsRefused() =>
        Assert.Throws<ArgumentException>(() => Keyset.After([Key("Bucket", false, false), Id], [null, 7], null));

    [Fact]
    public void ANullablePrimaryKeyShapeIsNotAssumed() =>
        Assert.Throws<ArgumentException>(() => Keyset.After([Id], [], null));
}
