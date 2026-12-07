using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Entities;

/// <summary>The value types of the sequential-number declaration (card P1.F8.1, D-87): a series and the metadata of a sequential property.</summary>
public sealed class SpoSeriesTests
{
    private static readonly EntityId Entity = new(Guid.Parse("3f2504e0-4f89-11d3-9a0c-0305e82c3301"));

    [Fact]
    public void ASeriesKeepsItsEntityItsFieldAndItsValuesInOrder()
    {
        object[] values = ["DEV1", 2026];
        var series = new SpoSeries(Entity, 4, values);
        values[0] = "changed"; // the list is copied

        Assert.Equal((Entity, 4), (series.EntityId, series.FieldNumber));
        Assert.Equal(["DEV1", 2026], series.Values);
        Assert.Empty(new SpoSeries(Entity, 4, []).Values);
    }

    [Fact]
    public void ASeriesRefusesANullValueMoreThanFourValuesAndAFieldNumberBelowOne()
    {
        Assert.Throws<ArgumentException>(() => new SpoSeries(Entity, 4, ["a", null!]));
        Assert.Throws<ArgumentException>(() => new SpoSeries(Entity, 4, [1, 2, 3, 4, 5]));
        Assert.Throws<ArgumentNullException>(() => new SpoSeries(Entity, 4, null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SpoSeries(Entity, 0, []));
        Assert.Equal(4, new SpoSeries(Entity, 4, [1, 2, 3, 4]).Values.Count);
    }

    [Fact]
    public void SequentialMetadataKeepsTheSeriesFieldsInOrderAndTheCondition()
    {
        int[] numbers = [3, 1, 5, 2];
        Func<object, bool> ready = static o => o is true;
        var metadata = new SequentialMetadata(numbers, ready);
        numbers[0] = 99; // the list is copied

        Assert.Equal([3, 1, 5, 2], metadata.SeriesFieldNumbers);
        Assert.Same(ready, metadata.AssignWhen);
        Assert.Empty(new SequentialMetadata([]).SeriesFieldNumbers);
        Assert.Null(new SequentialMetadata([]).AssignWhen);
    }

    [Fact]
    public void SequentialMetadataRefusesMoreThanFourFieldsAndAFieldTwice()
    {
        Assert.Throws<ArgumentException>(() => new SequentialMetadata([1, 2, 3, 4, 5]));
        Assert.Throws<ArgumentException>(() => new SequentialMetadata([1, 2, 1]));
        Assert.Throws<ArgumentNullException>(() => new SequentialMetadata(null!));
        Assert.Equal(SpoSequentialAttribute.MaxSeriesFields, new SequentialMetadata([1, 2, 3, 4]).SeriesFieldNumbers.Count);
    }

    [Fact]
    public void APropertyWithoutTheAttributeHasNoSequentialMetadata()
    {
        Assert.Null(new PropertyMetadata(1, "Number", typeof(long), false).Sequential);
        var sequential = new SequentialMetadata([2]);
        Assert.Same(sequential, new PropertyMetadata(1, "Number", typeof(long), false) { Sequential = sequential }.Sequential);
    }
}
