using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

public enum TrLevel { Low = 1, High = 2 }

// Every mapped type the generated row code reads and writes (D-107).
[SpoEntity("7d2f3a4b-5c6e-4f70-8b9c-0d1e2f3a4b01")]
public partial class TrItem : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2)] public int Rank { get => field; set => SetPropertyValue(nameof(Rank), ref field, value); }
    [SpoField(3)] public long? Big { get => field; set => SetPropertyValue(nameof(Big), ref field, value); }
    [SpoField(4)][SpoPrecision(18, 4)] public decimal Price { get => field; set => SetPropertyValue(nameof(Price), ref field, value); }
    [SpoField(5)] public double Ratio { get => field; set => SetPropertyValue(nameof(Ratio), ref field, value); }
    [SpoField(6)] public bool Flag { get => field; set => SetPropertyValue(nameof(Flag), ref field, value); }
    [SpoField(7)] public Guid Ref { get => field; set => SetPropertyValue(nameof(Ref), ref field, value); }
    [SpoField(8)] public DateTime? When { get => field; set => SetPropertyValue(nameof(When), ref field, value); }
    [SpoField(9)] public DateOnly Day { get => field; set => SetPropertyValue(nameof(Day), ref field, value); }
    [SpoField(10)] public TimeOnly At { get => field; set => SetPropertyValue(nameof(At), ref field, value); }
    [SpoField(11)] public DateTimeOffset Stamp { get => field; set => SetPropertyValue(nameof(Stamp), ref field, value); }
    [SpoField(12)] public byte[]? Data { get => field; set => SetPropertyValue(nameof(Data), ref field, value); }
    [SpoField(13)] public TrLevel Level { get => field; set => SetPropertyValue(nameof(Level), ref field, value); }
}

// A sealed class: its generated ReadOwn, WriteOwn and ReadKey are private, reached only through the metadata's delegates.
[SpoEntity("7d2f3a4b-5c6e-4f70-8b9c-0d1e2f3a4b02")]
public sealed partial class TrNote : SPOLiteObject<string>
{
    [SpoField(1)] public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = "";
    [SpoField(2)] public int Score { get => field; set => SetPropertyValue(nameof(Score), ref field, value); }
}

// A hand-written setter that names its backing field: the generated row code assigns and reads the field directly (D-76), so the getter
// runs only on the boxed path; the count tells the two paths apart.
[SpoEntity("7d2f3a4b-5c6e-4f70-8b9c-0d1e2f3a4b03")]
public partial class TrCounted : SPOLiteObject<int>
{
    private string _value = "";

    [SpoField(1)]
    public string Value
    {
        get
        {
            Reads++;
            return _value;
        }
        set => SetPropertyValue(nameof(Value), ref _value, value);
    }

    public int Reads { get; set; }
}

public sealed class TypedRowModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [TrItem.SpoMetadata, TrNote.SpoMetadata, TrCounted.SpoMetadata];
}

// The same entities with metadata that binds no row code, as hand-written metadata has: Core then uses the boxed property delegates.
public sealed class BoxedRowModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [Boxed(TrItem.SpoMetadata), Boxed(TrNote.SpoMetadata), Boxed(TrCounted.SpoMetadata)];

    private static EntityMetadata Boxed(EntityMetadata m) =>
        new(m.Id, m.ClrName, m.Properties, m.CreateInstance, m.TableName, m.BaseObject, m.TablePrefix) { Associations = m.Associations };
}

/// <summary>
/// The typed connection path (D-107, P1.F2.9): entities with generated row code load through <c>ReadKey</c> → identity map →
/// <c>ReadBase</c>/<c>ReadOwn</c> and save through <c>WriteOwn</c> (all slots on insert, changed slots plus stamped system columns on update),
/// with the same rows and values as the boxed path.
/// </summary>
public abstract class TypedRowPathTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly DateTime When = new(2026, 11, 9, 17, 30, 15, 123, 456, DateTimeKind.Utc);

    private SpoModel Typed() => new SpoModelBuilder().AddModule<TypedRowModule>().Build(NewProvider());

    private SpoModel Boxed() => new SpoModelBuilder().AddModule<BoxedRowModule>().Build(NewProvider());

    private static TrItem Sample(ISpoObjectSpace space, string name = "first")
    {
        var created = space.CreateObject<TrItem>();
        created.Name = name;
        created.Rank = -7;
        created.Big = long.MaxValue;
        created.Price = 12.3400m;
        created.Ratio = 0.125;
        created.Flag = true;
        created.Ref = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");
        created.When = When;
        created.Day = new DateOnly(2026, 2, 28);
        created.At = new TimeOnly(23, 59, 58);
        created.Stamp = new DateTimeOffset(When);
        created.Data = [0, 1, 254, 255];
        created.Level = TrLevel.High;
        return created;
    }

    private static void AssertSameValues(TrItem expected, TrItem actual)
    {
        Assert.Equal(expected.Id, actual.Id);
        Assert.Equal(expected.Name, actual.Name);
        Assert.Equal(expected.Rank, actual.Rank);
        Assert.Equal(expected.Big, actual.Big);
        Assert.Equal(expected.Price, actual.Price);
        Assert.Equal(expected.Ratio, actual.Ratio);
        Assert.Equal(expected.Flag, actual.Flag);
        Assert.Equal(expected.Ref, actual.Ref);
        Assert.Equal(expected.When, actual.When);
        Assert.Equal(expected.Day, actual.Day);
        Assert.Equal(expected.At, actual.At);
        Assert.Equal(expected.Stamp, actual.Stamp);
        Assert.Equal(expected.Data, actual.Data);
        Assert.Equal(expected.Level, actual.Level);
        Assert.Equal(expected.Version, actual.Version);
        Assert.Equal(expected.CreatedAt, actual.CreatedAt);
        Assert.Equal(expected.ModifiedAt, actual.ModifiedAt);
    }

    [ConformanceFact]
    public void ProvidersOfferTypedRowAccessAndGeneratedEntitiesUseIt()
    {
        using var connection = OpenConnection();
        Assert.IsAssignableFrom<ISpoRowConnection>(connection);
        var typed = Typed();
        Assert.True(typed.FindEntity(typeof(TrItem))!.HasRowAccess);
        Assert.True(typed.FindEntity(typeof(TrNote))!.HasRowAccess);
        Assert.False(Boxed().FindEntity(typeof(TrItem))!.HasRowAccess);
    }

    [ConformanceFact]
    public void TheTypedPathReadsAndWritesFieldsWithoutTheGetter()
    {
        var model = Typed();
        TrCounted counted;
        using (var space = Open(model))
        {
            counted = space.CreateObject<TrCounted>(1);
            counted.Value = "a";
            space.CommitChanges();
            counted.Value = "b";
            space.CommitChanges();
        }
        Assert.Equal(0, counted.Reads);

        using var reader = Open(model);
        var loaded = reader.GetObjectByKey<TrCounted>(1)!;
        Assert.Equal(0, loaded.Reads);
        Assert.Equal("b", loaded.Value);
    }

    [ConformanceFact]
    public void TheBoxedPathStillServesMetadataWithoutRowCode()
    {
        var model = Boxed();
        TrCounted counted;
        using (var space = Open(model))
        {
            counted = space.CreateObject<TrCounted>(2);
            counted.Value = "a";
            space.CommitChanges();
        }
        Assert.True(counted.Reads > 0);

        using var reader = Open(model);
        Assert.Equal("a", reader.GetObjectByKey<TrCounted>(2)!.Value);
    }

    [ConformanceFact]
    public void EveryTypeRoundTripsTheSameOnTheTypedAndTheBoxedPath()
    {
        var typed = Typed();
        var boxed = Boxed();
        TrItem written;
        using (var space = Open(typed))
        {
            written = Sample(space);
            space.CommitChanges();
        }

        using (var space = Open(boxed))
            AssertSameValues(written, space.GetObjectByKey<TrItem>(written.Id)!);
        using (var space = Open(typed))
            AssertSameValues(written, space.GetObjectByKey<TrItem>(written.Id)!);

        // Written by the boxed path, read by the typed one.
        TrItem other;
        using (var space = Open(boxed))
        {
            other = Sample(space, "second");
            other.Big = null;
            other.When = null;
            other.Data = null;
            space.CommitChanges();
        }
        using (var space = Open(typed))
            AssertSameValues(other, Assert.Single(space.Query<TrItem>().Where(i => i.Name == "second").ToList()));
    }

    [ConformanceFact]
    public void AnUpdateWritesTheChangedSlotsAndTheStampedSystemColumns()
    {
        var model = Typed();
        TrItem item;
        using (var space = Open(model))
        {
            item = Sample(space);
            space.CommitChanges();
        }

        using (var space = Open(model))
        {
            var loaded = space.GetObjectByKey<TrItem>(item.Id)!;
            loaded.Rank = 42;
            loaded.Data = null;
            space.CommitChanges();
            Assert.Equal(2L, loaded.Version);
        }

        using var check = Open(Boxed());
        var stored = check.GetObjectByKey<TrItem>(item.Id)!;
        Assert.Equal(42, stored.Rank);
        Assert.Null(stored.Data);
        Assert.Equal("first", stored.Name);
        Assert.Equal(2L, stored.Version);
        Assert.True(stored.ModifiedAt >= stored.CreatedAt);
    }

    [ConformanceFact]
    public void AnUpdateLeavesColumnsItDidNotChangeAsTheDatabaseHasThem()
    {
        // A lite entity has no version, so two ObjectSpaces may update the same row; each writes only its own changed column.
        var model = Typed();
        using (var seed = Open(model))
        {
            var trNote = seed.CreateObject<TrNote>("n1");
            trNote.Label = "start";
            trNote.Score = 1;
            seed.CommitChanges();
        }

        using var first = Open(model);
        using var second = Open(model);
        first.GetObjectByKey<TrNote>("n1")!.Label = "changed";
        second.GetObjectByKey<TrNote>("n1")!.Score = 99;
        first.CommitChanges();
        second.CommitChanges();

        using var check = Open(model);
        var note = check.GetObjectByKey<TrNote>("n1")!;
        Assert.Equal("changed", note.Label);
        Assert.Equal(99, note.Score);
    }

    [ConformanceFact]
    public void AQueryKeepsTheTrackedInstanceAndLoadsOnlyNewRows()
    {
        var model = Typed();
        using (var seed = Open(model))
        {
            var trNote = seed.CreateObject<TrNote>("a");
            trNote.Label = "a";
            trNote.Score = 1;
            var trNote2 = seed.CreateObject<TrNote>("b");
            trNote2.Label = "b";
            trNote2.Score = 2;
            seed.CommitChanges();
        }

        using var space = Open(model);
        var tracked = space.GetObjectByKey<TrNote>("a")!;
        tracked.Label = "in memory";
        var all = space.Query<TrNote>().OrderBy(n => n.Score).ToList();

        Assert.Same(tracked, all[0]);
        Assert.Equal("in memory", all[0].Label);
        Assert.Equal("b", all[1].Label);
        Assert.Same(all[1], space.GetObjectByKey<TrNote>("b"));
    }

    [ConformanceFact]
    public void ASoftDeletedRowIsNotLoadedByKey()
    {
        var model = Typed();
        TrItem item;
        using (var space = Open(model))
        {
            item = Sample(space);
            space.CommitChanges();
            space.Delete(item);
            space.CommitChanges();
        }

        using var reader = Open(model);
        Assert.Null(reader.GetObjectByKey<TrItem>(item.Id));
    }

    [ConformanceFact]
    public async Task TheAsyncTwinsTakeTheSamePath()
    {
        var model = Typed();
        TrItem item;
        await using (var space = Open(model))
        {
            item = Sample(space);
            await space.CommitChangesAsync(CancellationToken.None);
        }

        await using var reader = Open(model);
        var loaded = (await reader.GetObjectByKeyAsync<TrItem>(item.Id, CancellationToken.None))!;
        AssertSameValues(item, loaded);
        loaded.Name = "async";
        await reader.CommitChangesAsync(CancellationToken.None);
        Assert.Equal(2L, loaded.Version);
    }

    [ConformanceFact]
    public void TheGeneratedSlotsMatchTheSetters()
    {
        foreach (var (metadata, instance) in new (EntityMetadata, SPOLiteObject)[]
#pragma warning disable SPO0047 // on purpose: the test needs an object that belongs to no ObjectSpace
                 { (TrItem.SpoMetadata, new TrItem()), (TrNote.SpoMetadata, new TrNote()), (TrCounted.SpoMetadata, new TrCounted()) })
#pragma warning restore SPO0047
        {
            var slots = metadata.Rows!.Slots;
            Assert.Equal(metadata.Properties.Count, slots.Count);
            for (var i = 0; i < slots.Count; i++)
                Assert.Equal(instance.SpoSlotOf(metadata.Properties[i].ClrName), slots[i]);
        }
    }

    [ConformanceFact]
    public void SaveReusesOneCommandPerTableAndColumnSet()
    {
        var model = Typed();
        TrItem item1;
        TrItem item2;
        using (var seed = Open(model))
        {
            var trNote = seed.CreateObject<TrNote>("n1");
            trNote.Label = "a";
            trNote.Score = 1;
            var trNote2 = seed.CreateObject<TrNote>("n2");
            trNote2.Label = "b";
            trNote2.Score = 2;
            var trNote3 = seed.CreateObject<TrNote>("n3");
            trNote3.Label = "c";
            trNote3.Score = 3;
            item1 = Sample(seed, "i1");
            item2 = Sample(seed, "i2");
            seed.CommitChanges();
            // SQLite writes row by row (card P1.F6.9): three TrNote inserts share one command, two TrItem inserts a second. On a server the three notes
            // go in a statement of two rows and one of one row and the two items in one of two rows.
            Assert.Equal(NewProvider().Name == "SQLite" ? 2 : 3, ((SpoObjectSpace)seed).RowConnection!.LastSaveCommandCount);
        }

        using (var space = Open(model))
        {
            var n1 = space.GetObjectByKey<TrNote>("n1")!;
            var n2 = space.GetObjectByKey<TrNote>("n2")!;
            var n3 = space.GetObjectByKey<TrNote>("n3")!;
            var l1 = space.GetObjectByKey<TrItem>(item1.Id)!;
            var l2 = space.GetObjectByKey<TrItem>(item2.Id)!;

            // n1 and n3 change Label (same column set); n2 changes Score (a second column set).
            n1.Label = "a-updated";
            n2.Score = 20;
            n3.Label = "c-updated";

            // l1 and l2 change the same columns (Rank and Data, with one null and one non-null value).
            l1.Rank = 100;
            l1.Data = null;
            l2.Rank = 200;
            l2.Data = [9, 8];

            space.CommitChanges();
            Assert.Equal(3, ((SpoObjectSpace)space).RowConnection!.LastSaveCommandCount);
        }

        using var check = Open(model);
        Assert.Equal("a-updated", check.GetObjectByKey<TrNote>("n1")!.Label);
        Assert.Equal(1, check.GetObjectByKey<TrNote>("n1")!.Score);
        Assert.Equal("b", check.GetObjectByKey<TrNote>("n2")!.Label);
        Assert.Equal(20, check.GetObjectByKey<TrNote>("n2")!.Score);
        Assert.Equal("c-updated", check.GetObjectByKey<TrNote>("n3")!.Label);
        Assert.Equal(3, check.GetObjectByKey<TrNote>("n3")!.Score);

        var stored1 = check.GetObjectByKey<TrItem>(item1.Id)!;
        var stored2 = check.GetObjectByKey<TrItem>(item2.Id)!;
        Assert.Equal(100, stored1.Rank);
        Assert.Null(stored1.Data);
        Assert.Equal(2L, stored1.Version);
        Assert.Equal(200, stored2.Rank);
        Assert.Equal(new byte[] { 9, 8 }, stored2.Data);
        Assert.Equal(2L, stored2.Version);
    }

    [ConformanceFact]
    public void FailedSaveRollsBackReusedCommandsAndKeepsTracking()
    {
        var model = Typed();
        TrItem item1;
        TrItem item2;
        using (var seed = Open(model))
        {
            item1 = Sample(seed, "first");
            item2 = Sample(seed, "second");
            seed.CommitChanges();
        }

        using var space = Open(model);
        var loaded1 = space.GetObjectByKey<TrItem>(item1.Id)!;
        var loaded2 = space.GetObjectByKey<TrItem>(item2.Id)!;

        // Advance item2's version in another ObjectSpace so the second row of the batch conflicts.
        using (var other = Open(model))
        {
            var concurrent = other.GetObjectByKey<TrItem>(item2.Id)!;
            concurrent.Name = "concurrent";
            other.CommitChanges();
        }

        loaded1.Name = "batch-1";
        loaded2.Name = "batch-2";
        Assert.Throws<SpoConcurrencyException>(() => space.CommitChanges());
        Assert.Equal(1, ((SpoObjectSpace)space).RowConnection!.LastSaveCommandCount);

        // Tracking state and in-memory changes stay intact after the rolled-back save.
        Assert.True(loaded1.SpoHasChanges);
        Assert.True(loaded2.SpoHasChanges);
        Assert.Equal(1L, loaded1.Version);
        Assert.Equal(1L, loaded2.Version);

        // Neither row's batch update committed.
        using var verify = Open(model);
        Assert.Equal("first", verify.GetObjectByKey<TrItem>(item1.Id)!.Name);
        Assert.Equal("concurrent", verify.GetObjectByKey<TrItem>(item2.Id)!.Name);
    }
}
