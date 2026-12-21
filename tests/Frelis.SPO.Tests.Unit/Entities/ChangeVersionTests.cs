using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Entities;

[SpoEntity("5e0f7c21-9d3a-4b8e-a4c6-2f1b7d9e0a31")]
public partial class CvOrder : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoField(2)] public int Total { get => field; set => SetPropertyValue(nameof(Total), ref field, value); }
}

#pragma warning disable SPO0047 // These tests exercise the object on its own, without an ObjectSpace: every 'new' on an entity class here is on purpose.

/// <summary>
/// The change versions a child ObjectSpace compares its copies with (D-82, card P1.F5b.2a): every write of a slot of a counted object, by a
/// setter or by the system, raises the object's version and stamps the slot; an object never written to, and every object of an
/// ObjectSpace without a child, has no version structure.
/// </summary>
public sealed class ChangeVersionTests
{
    private static readonly int TitleSlot = TrackedNote.Slot(nameof(TrackedNote.Title));
    private static readonly int AmountSlot = TrackedNote.Slot(nameof(TrackedNote.Amount));
    private static readonly int MemoSlot = TrackedNote.Slot(nameof(TrackedNote.Memo));

    private static TrackedNote Loaded()
    {
        var note = new TrackedNote();
        note.SpoBeginLoading();
        note.OwnId = Guid.CreateVersion7();
        note.Title = "a";
        note.Amount = 1m;
        note.SpoEndLoading();
        return note;
    }

    private static TrackedNote Counted()
    {
        var note = Loaded();
        note.SpoStartVersions();
        return note;
    }

    [Fact]
    public void AnObjectThatIsNotCountedHasNoVersionWhateverIsWritten()
    {
        var note = Loaded();
        note.Title = "b";
        note.OwnVersion = 7;
        note.SystemVersion = 9;
        note.SpoNoteWrite(TitleSlot);

        Assert.False(note.SpoHasChangeVersions);
        Assert.Equal((0u, 0u), (note.SpoChangeVersion, note.SpoSlotVersion(TitleSlot)));
    }

    [Fact]
    public void AUserWriteRaisesTheVersionAndStampsItsSlotOnly()
    {
        var note = Counted();

        note.Title = "b";
        Assert.Equal((1u, 1u, 0u), (note.SpoChangeVersion, note.SpoSlotVersion(TitleSlot), note.SpoSlotVersion(AmountSlot)));

        note.Amount = 2m; // the [CallerMemberName] setter
        note.Memo = "m"; // the setter without a backing field
        Assert.Equal((3u, 1u, 2u, 3u), (note.SpoChangeVersion, note.SpoSlotVersion(TitleSlot), note.SpoSlotVersion(AmountSlot), note.SpoSlotVersion(MemoSlot)));

        note.Title = "a"; // set back to the old value: still a write
        Assert.Equal((4u, 4u), (note.SpoChangeVersion, note.SpoSlotVersion(TitleSlot)));
    }

    [Fact]
    public void AnEqualValueWritesNothing()
    {
        var note = Counted();

        note.Title = "a";
        note.Amount = 1m;

        Assert.Equal(0u, note.SpoChangeVersion);
        Assert.False(note.SpoHasChangeVersions);
    }

    [Fact]
    public void ASystemFieldThatTakesAnotherValueIsStampedAndTheSameValueIsNot()
    {
        var note = Counted();
        var slot = note.SpoSlotOf(nameof(TrackedNote.Version));
        var modified = note.SpoSlotOf(nameof(TrackedNote.ModifiedAt));

        note.SystemVersion = 2;
        note.SystemVersion = 2;
        note.SystemModifiedAt = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);

        Assert.Equal((2u, 1u, 2u, 0u), (note.SpoChangeVersion, note.SpoSlotVersion(slot), note.SpoSlotVersion(modified), note.SpoSlotVersion(TitleSlot)));
    }

    [Fact]
    public void EverySystemFieldSetterStampsItsOwnSlot()
    {
        var note = Counted();
        var at = new DateTime(2026, 11, 2, 0, 0, 0, DateTimeKind.Utc);
        var id = Guid.CreateVersion7();
        (string Name, Action Write)[] writes =
        [
            (nameof(TrackedNote.CreatedAt), () => note.SystemCreatedAt = at),
            (nameof(TrackedNote.ModifiedAt), () => note.SystemModifiedAt = at),
            (nameof(TrackedNote.IsDeleted), () => note.SystemIsDeleted = true),
            (nameof(TrackedNote.DeletedAt), () => note.SystemDeletedAt = at),
            (nameof(TrackedNote.Version), () => note.SystemVersion = 3),
            (nameof(TrackedNote.CreatedBy), () => note.SystemCreatedBy = "u"),
            (nameof(TrackedNote.ModifiedBy), () => note.SystemModifiedBy = "u"),
            (nameof(TrackedNote.DeletedBy), () => note.SystemDeletedBy = "u"),
            (nameof(TrackedNote.CreatedById), () => note.SystemCreatedById = id),
            (nameof(TrackedNote.ModifiedById), () => note.SystemModifiedById = id),
            (nameof(TrackedNote.DeletedById), () => note.SystemDeletedById = id),
        ];

        var expected = 0u;
        foreach (var (name, write) in writes)
        {
            write();
            expected++;
            Assert.Equal((name, expected, expected), (name, note.SpoChangeVersion, note.SpoSlotVersion(note.SpoSlotOf(name))));
        }
    }

    [Fact]
    public void AWriteAboveTheInlineSlotsIsStampedAndTheArrayGrows()
    {
        var wide = new WideThing();
        wide.SpoBeginLoading();
        wide.SpoEndLoading();
        wide.SpoStartVersions();

        wide.Low = 1;
        wide.P130 = 13;
        wide.P70 = 7;

        Assert.Equal((3u, 1u, 3u, 2u), (wide.SpoChangeVersion, wide.SpoSlotVersion(1), wide.SpoSlotVersion(70), wide.SpoSlotVersion(130)));
        Assert.Equal(0u, wide.SpoSlotVersion(500));
    }

    [Fact]
    public void ASlotMarkedWrittenIsStampedOnce()
    {
        var note = Counted();

        note.SpoMarkWritten(TitleSlot, note.Title);
        note.SpoMarkWritten(TitleSlot, note.Title);

        Assert.Equal((1u, 1u), (note.SpoChangeVersion, note.SpoSlotVersion(TitleSlot)));
    }

    [Fact]
    public void GivingTheChangeBitsOfARolledBackBlockBackWritesNoValue()
    {
        var note = Counted();
        note.Title = "b";
        var taken = note.SpoTakeChanges()!; // Safe: the title changed.

        note.SpoPutBackChanges(taken);

        Assert.True(note.SpoIsChanged(TitleSlot));
        Assert.Equal((1u, 1u), (note.SpoChangeVersion, note.SpoSlotVersion(TitleSlot)));
    }

    [Fact]
    public void ACommitNeverResetsTheVersions()
    {
        var note = Counted();
        note.Title = "b";

        note.SpoAcceptChanges();
        note.SpoTakeChanges();
        Assert.Equal((1u, 1u), (note.SpoChangeVersion, note.SpoSlotVersion(TitleSlot)));
        note.Title = "c";
        Assert.Equal((2u, 2u), (note.SpoChangeVersion, note.SpoSlotVersion(TitleSlot)));
    }

    [Fact]
    public void PausedCountingIgnoresWritesAndResumesAsItWas()
    {
        var note = Counted();
        var counting = note.SpoPauseVersions();
        note.SystemModifiedBy = "gate";
        note.SystemModifiedBy = null;
        note.SpoResumeVersions(counting);
        Assert.Equal(0u, note.SpoChangeVersion);
        note.SystemModifiedBy = "u";
        Assert.Equal(1u, note.SpoChangeVersion);

        var plain = Loaded();
        plain.SpoResumeVersions(plain.SpoPauseVersions());
        plain.Title = "b";
        Assert.False(plain.SpoHasChangeVersions); // resuming does not start what was not counted
    }

    [Fact]
    public void StartingToCountAndReadingAnUntouchedObjectAllocatesNothing()
    {
        var notes = Enumerable.Range(0, AllocationMeasurement.Rounds)
            .Select(round => Enumerable.Range(0, 100).Select(_ => Loaded()).ToArray()).ToArray();
        var warm = Counted();
        _ = warm.SpoChangeVersion + warm.SpoSlotVersion(TitleSlot);

        var sum = 0u;
        var bytes = AllocationMeasurement.Least(round =>
        {
            foreach (var note in notes[round])
            {
                note.SpoStartVersions();
                sum += note.SpoChangeVersion + note.SpoSlotVersion(TitleSlot);
            }
        });

        Assert.Equal((0u, 0L), (sum, bytes));
        Assert.All(notes.SelectMany(static round => round), note => Assert.False(note.SpoHasChangeVersions));
    }

    // ---- The system writes of an ObjectSpace, over a connection that keeps nothing ----

    private sealed class Module : ISpoModule
    {
        public IEnumerable<EntityMetadata> Entities => [CvOrder.SpoMetadata];
    }

    private sealed class NoTransaction : ISpoTransaction
    {
        public void Commit() { }
        public Task CommitAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public void Rollback() { }
        public Task RollbackAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    // Answers a query with Count rows and a read by key with the row of that key; an update succeeds.
    private sealed class Rows : ISpoProvider, ISpoConnection
    {
        private readonly NoTransaction transaction = new();
        private readonly Guid[] keys = [.. Enumerable.Range(0, 50).Select(_ => Guid.CreateVersion7())];

        public int Count { get; init; } = 1;

        public string Name => "Rows";
        public bool HasConnectionSource => true;
        public IReadOnlySet<SpoCapability> Capabilities { get; } = new HashSet<SpoCapability> { SpoCapability.AtomicSaveChanges };
        public int MaxIdentifierLength => 63;
        public int MaxParameters => 32766;
        public ISpoConnection Open() => this;
        public ISpoConnection Open(string connectionString) => this;

        private static readonly DateTime Stored = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        private static IReadOnlyList<object?> Row(SchemaTable table, Guid key) =>
        [
            .. table.Columns.Select(c => c.Name switch
            {
                "Id" => (object?)key,
                "CreatedAt" or "ModifiedAt" => Stored,
                "IsDeleted" => false,
                "Version" => 1L,
                "Name" => "stored",
                "Total" => 5,
                _ => null,
            }),
        ];

        public IReadOnlyList<IReadOnlyList<object?>> Query(SpoQuery query) => [.. keys.Take(Count).Select(key => Row(query.Table, key))];

        public IReadOnlyList<object?>? ReadRow(SchemaTable table, SpoKeyValue key) => Row(table, (Guid)key.ValueAt(0));

        public ISpoTransaction BeginTransaction() => transaction;

        public int Update(ISpoTransaction transaction, SchemaTable table, SpoKeyValue key, IReadOnlyList<SpoColumnValue> changes, string? versionColumn, long? expectedVersion) => 1;

        public void EnsureSchema(SchemaModel model, SpoSchemaMode mode) { }
        public Task EnsureSchemaAsync(SchemaModel model, SpoSchemaMode mode, CancellationToken cancellationToken) => Task.CompletedTask;
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        public Task<ISpoTransaction> BeginTransactionAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<IReadOnlyList<object?>>> QueryAsync(SpoQuery query, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<object?>?> ReadRowAsync(SchemaTable table, SpoKeyValue key, CancellationToken cancellationToken) => throw new NotSupportedException();
        public IReadOnlyList<object?> Insert(ISpoTransaction transaction, SchemaTable table, IReadOnlyList<object?> values) => throw new NotSupportedException();
        public Task<IReadOnlyList<object?>> InsertAsync(ISpoTransaction transaction, SchemaTable table, IReadOnlyList<object?> values, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<int> UpdateAsync(ISpoTransaction transaction, SchemaTable table, SpoKeyValue key, IReadOnlyList<SpoColumnValue> changes, string? versionColumn, long? expectedVersion, CancellationToken cancellationToken) => throw new NotSupportedException();
        public int Delete(ISpoTransaction transaction, SchemaTable table, SpoKeyValue key, string? versionColumn = null, long? expectedVersion = null) => throw new NotSupportedException();
        public Task<int> DeleteAsync(ISpoTransaction transaction, SchemaTable table, SpoKeyValue key, string? versionColumn, long? expectedVersion, CancellationToken cancellationToken) => throw new NotSupportedException();
        long ISpoConnection.Count(SpoQuery query) => throw new NotSupportedException();
        public Task<long> CountAsync(SpoQuery query, CancellationToken cancellationToken) => throw new NotSupportedException();
        public object? Aggregate(SpoQuery query, SpoAggregate aggregate, string column) => throw new NotSupportedException();
        public Task<object?> AggregateAsync(SpoQuery query, SpoAggregate aggregate, string column, CancellationToken cancellationToken) => throw new NotSupportedException();
        public bool Any(SpoQuery query) => throw new NotSupportedException();
        public Task<bool> AnyAsync(SpoQuery query, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private static ISpoObjectSpace Open(int rows = 1) =>
        new SpoModelBuilder().AddModule<Module>().Build(new Rows { Count = rows }).OpenObjectSpace();

    private static uint Of(SPOLiteObject entity, string property) => entity.SpoSlotVersion(entity.SpoSlotOf(property));

    [Fact]
    public void TheFirstChildStartsCountingTheObjectsTrackedThenAndLater()
    {
        using var space = Open(rows: 2);
        var before = space.Query<CvOrder>().ToList();
        before[0].Total = 6; // written before there is a child: not counted
        using var child = space.CreateNestedObjectSpace();
        var created = space.CreateObject<CvOrder>();

        before[0].Total = 7;
        created.Total = 8;

        Assert.Equal((1u, 1u), (before[0].SpoChangeVersion, Of(before[0], nameof(CvOrder.Total))));
        Assert.Equal((1u, 1u), (created.SpoChangeVersion, Of(created, nameof(CvOrder.Total))));
        Assert.False(before[1].SpoHasChangeVersions); // untouched: nothing allocated
    }

    [Fact]
    public void AnObjectLoadedAfterTheFirstChildStartsAtVersionZeroAndIsCounted()
    {
        using var space = Open();
        using var child = space.CreateNestedObjectSpace();

        var order = Assert.Single(space.Query<CvOrder>().ToList());
        Assert.False(order.SpoHasChangeVersions);
        order.Name = "changed";

        Assert.Equal((1u, 1u), (order.SpoChangeVersion, Of(order, nameof(CvOrder.Name))));
    }

    [Fact]
    public void ARollbackStampsTheSlotsItPutsBack()
    {
        using var space = Open();
        var order = Assert.Single(space.Query<CvOrder>().ToList());
        using var child = space.CreateNestedObjectSpace();
        order.Total = 6;

        space.Rollback();

        Assert.Equal(5, order.Total);
        Assert.Equal((2u, 2u, 0u), (order.SpoChangeVersion, Of(order, nameof(CvOrder.Total)), Of(order, nameof(CvOrder.Name))));
    }

    [Fact]
    public void AReloadStampsEverySlotOfTheRow()
    {
        using var space = Open();
        var order = Assert.Single(space.Query<CvOrder>().ToList());
        using var child = space.CreateNestedObjectSpace();

        space.ReloadObject(order);

        string[] properties =
        [
            nameof(CvOrder.Id), nameof(CvOrder.CreatedAt), nameof(CvOrder.ModifiedAt), nameof(CvOrder.IsDeleted), nameof(CvOrder.DeletedAt),
            nameof(CvOrder.Version), nameof(CvOrder.CreatedBy), nameof(CvOrder.ModifiedBy), nameof(CvOrder.DeletedBy), nameof(CvOrder.Name),
            nameof(CvOrder.Total),
        ];
        Assert.All(properties, property => Assert.NotEqual(0u, Of(order, property)));
        Assert.Equal((uint)properties.Length, order.SpoChangeVersion);
    }

    [Fact]
    public void ARootCommitStampsWhatItWritesAndLeavesTheOtherFieldsAlone()
    {
        using var space = Open();
        var order = Assert.Single(space.Query<CvOrder>().ToList());
        using var child = space.CreateNestedObjectSpace();
        order.Name = "changed";
        var before = order.SpoChangeVersion;

        space.CommitChanges();

        Assert.True(Of(order, nameof(CvOrder.ModifiedAt)) > before);
        Assert.True(Of(order, nameof(CvOrder.Version)) > before);
        Assert.Equal(before, Of(order, nameof(CvOrder.Name))); // the commit writes the row, not the property
        Assert.Equal(0u, Of(order, nameof(CvOrder.Total)));
        Assert.Equal(2L, order.Version);
    }

    [Fact]
    public void AppliedServerChangesStampTheFieldsTheServerSetAndTheVersion()
    {
        using var space = Open();
        var order = Assert.Single(space.Query<CvOrder>().ToList());
        using var child = space.CreateNestedObjectSpace();
        var total = CvOrder.SpoMetadata.Properties.Single(p => p.ClrName == nameof(CvOrder.Total)).Number;
        var entry = new SpoServerChangeEntry(SpoServerChangeOperation.Updated, CvOrder.SpoMetadata.Id.Value, SpoKeyValue.FromGuid(order.Id), 4,
            [new SpoServerFieldValue(total, 9)], -1);

        ((SpoObjectSpace)space).ApplyServerChanges(new SpoServerChanges([entry]));

        Assert.Equal((9, 4L), (order.Total, order.Version));
        Assert.NotEqual(0u, Of(order, nameof(CvOrder.Total)));
        Assert.NotEqual(0u, Of(order, nameof(CvOrder.Version)));
        Assert.Equal(0u, Of(order, nameof(CvOrder.Name)));
    }

    [Fact]
    public void AnObjectSpaceThatNeverHadAChildHasNoVersionStructureAndNoSystemWriteMakesOne()
    {
        using var space = Open(rows: 3);
        var orders = space.Query<CvOrder>().ToList();

        orders[0].Total = 6;
        space.Rollback();
        space.ReloadObject(orders[1]);
        orders[2].Total = 7;
        space.CommitChanges();

        Assert.All(orders, order => Assert.False(order.SpoHasChangeVersions));
    }

    // The first write of every loaded object of one ObjectSpace; with a child it also makes the version structure.
    private static long FirstWrites(bool withChild)
    {
        using var space = Open(rows: 50);
        var orders = space.Query<CvOrder>().ToList();
        using var child = withChild ? space.CreateNestedObjectSpace() : null;
        var before = GC.GetAllocatedBytesForCurrentThread();
        foreach (var order in orders)
            order.Total = 6;
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    [Fact]
    public void WithoutAChildAWriteAllocatesNoVersionStructure()
    {
        long Least(bool withChild)
        {
            FirstWrites(withChild); // warm-up
            var least = long.MaxValue;
            for (var i = 0; i < 5; i++)
                least = Math.Min(least, FirstWrites(withChild));
            return least;
        }

        var (plain, counted) = (Least(withChild: false), Least(withChild: true));

        // A version array of the 14 and more slots of this class is above 64 bytes on its own: 50 objects without it allocate far less.
        Assert.True(counted - plain >= 50 * 64, $"50 first writes: {plain} bytes without a child, {counted} with one");
    }
}
