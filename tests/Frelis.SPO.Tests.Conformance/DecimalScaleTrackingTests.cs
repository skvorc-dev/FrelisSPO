using System.Globalization;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoValueType]
public readonly record struct DsPrice(
    [property: SpoField(1), SpoPrecision(18, 2)] decimal Net,
    [property: SpoField(2), SpoPrecision(18, 4)] decimal Rate);

[SpoEntity("5b0e6c1a-7f0e-4a52-9d3b-2f4c8e1a6d70")]
public partial class DsAmount : SPOBaseObject
{
    private decimal byHand;

    [SpoField(1)][SpoPrecision(18, 2)] public decimal Total { get => field; set => SetPropertyValue(nameof(Total), ref field, value); }

    [SpoField(2)][SpoPrecision(18, 2)] public decimal? Maybe { get => field; set => SetPropertyValue(nameof(Maybe), ref field, value); }

    [SpoField(3)][SpoPrecision(18, 2)] public decimal ByHand { get => byHand; set => SetPropertyValue(ref byHand, value); }

    [SpoField(4)] public DsPrice Price { get => field; set => SetPropertyValue(nameof(Price), ref field, value); }

    [SpoField(5)] public bool Locked { get => field; set => SetPropertyValue(nameof(Locked), ref field, value); }

    [SpoField(6), SpoMaxLength(40)] public string Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); } = "";

    /// <summary>The rule of a locked document: a save that changes it is refused.</summary>
    protected override void OnSaving(SpoSavingContext save)
    {
        if (Locked && !save.IsNew && save.HasChanges)
            save.Reject("LOCKED", "A locked document cannot change.");
    }
}

public sealed class DecimalScaleTrackingModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [DsAmount.SpoMetadata];
}

/// <summary>Decimals compare by value, never by scale: assigning 0 to a stored 0.00 is not a change and writes no row.</summary>
public abstract class DecimalScaleTrackingTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private ISpoObjectSpace Open() => Open(new SpoModelBuilder().AddModule<DecimalScaleTrackingModule>().Build(NewProvider()));

    private Guid Seed()
    {
        using var space = Open();
        var item = space.CreateObject<DsAmount>();
        (item.Total, item.Maybe) = (0.00m, 0.00m);
        space.CommitChanges();
        return item.Id;
    }

    // A stored document with the scale a database gives back: two places, four for the rate.
    private Guid Document(bool locked = false)
    {
        using var space = Open();
        var item = space.CreateObject<DsAmount>();
        (item.Total, item.Maybe, item.ByHand, item.Price, item.Locked) = (1.10m, 0.00m, 0.00m, new DsPrice(1.10m, 0.2500m), locked);
        space.CommitChanges();
        return item.Id;
    }

    // The same values written with other scales.
    private static void AssignTheSameValues(DsAmount item)
    {
        item.Total = 1.1m;
        item.Maybe = 0m;
        item.ByHand = 0m;
        item.Price = new DsPrice(1.1m, 0.25m);
    }

    private static void AssertUnmodified(ISpoObjectSpace space, DsAmount item)
    {
        Assert.False(item.SpoHasChanges);
        Assert.False(space.IsModified);
        Assert.False(space.IsModifiedObject(item));
    }

    private long Version(Guid id) =>
        Convert.ToInt64(Db.Scalar($"SELECT \"Version\" FROM \"DsAmount\" WHERE \"Id\" = {Db.GuidLiteral(id)}"), CultureInfo.InvariantCulture);

    [ConformanceFact]
    public void AssigningZeroToAStoredZeroWithScaleIsNotAChangeAndWritesNoRow()
    {
        var id = Seed();
        var version = Version(id);
        using var space = Open();
        var item = space.GetObjectByKey<DsAmount>(id)!;
        Assert.Equal(0m, item.Total);

        item.Total = 0m;
        item.Maybe = 0m;

        Assert.False(item.SpoHasChanges);
        var result = space.CommitChanges();
        Assert.Empty(result.Updated);
        Assert.Equal(version, Version(id));
    }

    [ConformanceFact]
    public void ARealValueChangeOfADecimalStillSaves()
    {
        var id = Seed();
        var version = Version(id);
        using (var space = Open())
        {
            var item = space.GetObjectByKey<DsAmount>(id)!;
            (item.Total, item.Maybe) = (0.01m, 0.01m);
            Assert.True(item.SpoHasChanges);
            Assert.Single(space.CommitChanges().Updated);
        }

        Assert.NotEqual(version, Version(id));
        using var reload = Open();
        var loaded = reload.GetObjectByKey<DsAmount>(id)!;
        Assert.Equal(0.01m, loaded.Total);
        Assert.Equal(0.01m, loaded.Maybe);
    }

    [ConformanceFact]
    public void ANullableDecimalChangesToAndFromNullStillSave()
    {
        var id = Seed();
        using (var space = Open())
        {
            space.GetObjectByKey<DsAmount>(id)!.Maybe = null;
            Assert.Single(space.CommitChanges().Updated);
        }

        using var reload = Open();
        var loaded = reload.GetObjectByKey<DsAmount>(id)!;
        Assert.Null(loaded.Maybe);
        loaded.Maybe = 0m;
        Assert.True(loaded.SpoHasChanges);
        Assert.Single(reload.CommitChanges().Updated);
    }

    [ConformanceFact]
    public void TheSameValuesWithAnotherScaleOnEveryKindOfPropertyLeaveTheObjectUnmodifiedAndCommitNothing()
    {
        var id = Document();
        var version = Version(id);
        using var space = Open();
        var item = space.GetObjectByKey<DsAmount>(id)!;
        var raised = new List<string?>();
        item.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        AssignTheSameValues(item);

        AssertUnmodified(space, item);
        Assert.Empty(raised);
        Assert.Empty(space.CommitChanges().Updated);
        Assert.Equal(version, Version(id));
    }

    [ConformanceFact]
    public void ALockedDocumentTakesASaveThatChangesNothingButRefusesAnotherValue()
    {
        var id = Document(locked: true);
        var version = Version(id);
        using var space = Open();
        var item = space.GetObjectByKey<DsAmount>(id)!;

        AssignTheSameValues(item);
        space.CommitChanges();
        Assert.Equal(version, Version(id));

        item.Total = 1.11m;
        Assert.True(item.SpoHasChanges);
        Assert.Throws<SpoCommitRejectedException>(() => space.CommitChanges());
        Assert.Equal(version, Version(id));
    }

    [ConformanceTheory]
    [InlineData(nameof(DsAmount.Total))]
    [InlineData(nameof(DsAmount.ByHand))]
    [InlineData(nameof(DsAmount.Price))]
    public void ADifferenceInTheLastPlaceIsAChangeAndIsSaved(string property)
    {
        var id = Document();
        var version = Version(id);
        using (var space = Open())
        {
            var item = space.GetObjectByKey<DsAmount>(id)!;
            if (property == nameof(DsAmount.Total))
                item.Total = 1.11m;
            else if (property == nameof(DsAmount.ByHand))
                item.ByHand = 0.01m;
            else
                item.Price = new DsPrice(1.1m, 0.2501m);
            Assert.True(item.SpoHasChanges);
            Assert.Single(space.CommitChanges().Updated);
        }

        Assert.NotEqual(version, Version(id));
        using var reload = Open();
        var loaded = reload.GetObjectByKey<DsAmount>(id)!;
        Assert.Equal(
            (property == nameof(DsAmount.Total) ? 1.11m : 1.1m, property == nameof(DsAmount.ByHand) ? 0.01m : 0m, new DsPrice(1.1m, property == nameof(DsAmount.Price) ? 0.2501m : 0.25m)),
            (loaded.Total, loaded.ByHand, loaded.Price));
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void AChildSpaceThatAssignsAnotherScaleChangesNothingInItsParent(bool parentReadsFirst)
    {
        var id = Document(locked: true);
        var version = Version(id);
        using var space = Open();
        var held = parentReadsFirst ? space.GetObjectByKey<DsAmount>(id) : null;
        using (var child = space.CreateNestedObjectSpace())
        {
            var item = child.GetObjectByKey<DsAmount>(id)!;
            AssignTheSameValues(item);
            AssertUnmodified(child, item);
            child.CommitChanges();
        }

        held ??= space.GetObjectByKey<DsAmount>(id)!;
        AssertUnmodified(space, held);
        space.CommitChanges();
        Assert.Equal(version, Version(id));
    }

    [ConformanceFact]
    public void AChildSpaceDoesNotChangeAnUnsavedValueOfItsParentThatDiffersOnlyInScale()
    {
        var id = Document();
        using var space = Open();
        var held = space.GetObjectByKey<DsAmount>(id)!;
        held.Total = 2.50m;
        using (var child = space.CreateNestedObjectSpace())
        {
            var item = child.GetObjectByKey<DsAmount>(id)!;
            item.Total = 2.5m;
            Assert.False(item.SpoHasChanges);
            child.CommitChanges();
        }

        Assert.Equal(2.5m, held.Total);
        Assert.Equal(1.1m, space.GetOriginalValue(held, nameof(DsAmount.Total)));
        Assert.Single(space.CommitChanges().Updated);
    }

    [ConformanceFact]
    public void ASaveThatChangesNothingDoesNotMeetTheConflictOfAnotherWriter()
    {
        var id = Document();
        using var first = Open();
        var mine = first.GetObjectByKey<DsAmount>(id)!;
        using (var second = Open())
        {
            second.GetObjectByKey<DsAmount>(id)!.Total = 5.00m;
            second.CommitChanges();
        }

        var version = Version(id);
        AssignTheSameValues(mine);

        Assert.Empty(first.CommitChanges().Updated);
        Assert.Equal(version, Version(id));
        using var reload = Open();
        Assert.Equal(5m, reload.GetObjectByKey<DsAmount>(id)!.Total);
    }

    // The change bit stays when a value goes away and comes back (D-106); what the rule of a locked document can read is that the value is the same.
    [ConformanceFact]
    public void AValueSetAwayAndBackKeepsItsChangeBitAndItsOriginalIsEqualByValue()
    {
        var id = Document();
        using var space = Open();
        var item = space.GetObjectByKey<DsAmount>(id)!;

        item.Total = 7m;
        item.Total = 1.1m;

        Assert.True(item.SpoHasChanges);
        Assert.Equal(item.Total, space.GetOriginalValue(item, nameof(DsAmount.Total)));
    }
}
