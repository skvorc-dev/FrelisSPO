using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Xunit;
using Xunit.Abstractions;

namespace Frelis.SPO.Tests.Unit.Entities;

[SpoEntity("8b4a5d23-6eaf-4a81-9c93-9e5f6a7b8c01")]
public partial class LgaOwner : SPOLiteObject<Guid>
{
    [SpoField(1)] public int Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }

    [SpoAssociation("LgaItem-Owner")] public partial SpoCollection<LgaItem> Items { get; }
}

[SpoEntity("8b4a5d23-6eaf-4a81-9c93-9e5f6a7b8c02")]
public partial class LgaItem : SPOLiteObject<Guid>
{
    [SpoField(1)] public int Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }

    [SpoField(2), SpoAssociation("LgaItem-Owner")] public partial LgaOwner? Owner { get; set; }
}

/// <summary>The same row as <see cref="LgaItem"/>, with a plain key column where the item has a reference: nothing to load lazily.</summary>
[SpoEntity("8b4a5d23-6eaf-4a81-9c93-9e5f6a7b8c03")]
public partial class LgaPlain : SPOLiteObject<Guid>
{
    [SpoField(1)] public int Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }

    [SpoField(2)] public Guid? Owner { get => field; set => SetPropertyValue(nameof(Owner), ref field, value); }
}

/// <summary>
/// What a load group costs (D-83, card P1.F5c.4b): for every tracked object a reference to its group and its place in it, in the
/// tracking record; for an object of a class with a reference or a collection also one place in the list of the group. The test
/// measures what one more loaded object allocates in a query and holds it against the number recorded before load groups existed.
/// </summary>
/// <remarks>
/// The measurement is the difference between a query of 200 rows and one of 100 rows, per row: the fixed cost of a query drops
/// out, and what stays is the object, its tracking record, its places in the identity map, in the result list and in the group.
/// The rows come from a connection double with boxed rows, so the numbers do not depend on a database.
/// </remarks>
public sealed class LoadGroupAllocationTests(ITestOutputHelper output)
{
    private const int Rounds = 20;

    // Recorded on 64-bit .NET 10 with this very test at the commit before load groups (card P1.F5c.4a): bytes per further loaded
    // object of each class. With load groups the test measures 372.24 and 348.24. A later change that makes a loaded object bigger
    // on purpose records its own numbers here.
    private const double ItemBefore = 356.24;
    private const double PlainBefore = 340.24;

    // Card P1.F6.A11 (the identity map holds a struct key and a set of records, no key object per row): the same test measured 348.24 and
    // 324.24 at the commit before it and measures 279.12 and 255.12 after. A change that makes a loaded object bigger records its numbers here.
    private const double ItemA11Budget = 348.24 - 50;
    private const double PlainA11Budget = 324.24 - 50;

    // What load groups may add per loaded object: the reference to the group and the place in it, in the tracking record (8 bytes
    // for every tracked object, since the record's flags share one byte now), and one place in the list of the group (8 bytes,
    // only for a class that has a reference or a collection).
    private const double TrackingBudget = 8;
    private const double GroupBudget = 8;

    private sealed class Module : ISpoModule
    {
        public IEnumerable<EntityMetadata> Entities => [LgaOwner.SpoMetadata, LgaItem.SpoMetadata, LgaPlain.SpoMetadata];
    }

    // Answers every query with the first Rows of 200 prepared rows; everything else is not called by these tests.
    private sealed class Rows : ISpoProvider, ISpoConnection
    {
        private static readonly Guid OwnerKey = Guid.CreateVersion7();
        private readonly Dictionary<string, IReadOnlyList<object?>[]> prepared = [];

        public int Count { get; set; }

        public string Name => "Rows";
        public bool HasConnectionSource => true;
        public IReadOnlySet<SpoCapability> Capabilities { get; } = new HashSet<SpoCapability> { SpoCapability.AtomicSaveChanges };
        public int MaxIdentifierLength => 63;
        public int MaxParameters => 32766;
        public ISpoConnection Open() => this;
        public ISpoConnection Open(string connectionString) => this;

        public IReadOnlyList<IReadOnlyList<object?>> Query(SpoQuery query)
        {
            if (!prepared.TryGetValue(query.Table.Name, out var rows))
                prepared[query.Table.Name] = rows = [.. Enumerable.Range(0, 200).Select(n => (IReadOnlyList<object?>)[.. query.Table.Columns.Select(c => Value(c.Name, n))])];
            return new ArraySegment<IReadOnlyList<object?>>(rows, 0, Count);
        }

        private static object? Value(string column, int row) => column switch
        {
            "Id" => Guid.CreateVersion7(),
            "Number" => row,
            "Owner" => OwnerKey,
            _ => throw new NotSupportedException(column),
        };

        public void EnsureSchema(SchemaModel model, SpoSchemaMode mode) { }
        public Task EnsureSchemaAsync(SchemaModel model, SpoSchemaMode mode, CancellationToken cancellationToken) => Task.CompletedTask;
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        public Task<IReadOnlyList<IReadOnlyList<object?>>> QueryAsync(SpoQuery query, CancellationToken cancellationToken) => throw new NotSupportedException();
        public ISpoTransaction BeginTransaction() => throw new NotSupportedException();
        public Task<ISpoTransaction> BeginTransactionAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
        public IReadOnlyList<object?>? ReadRow(SchemaTable table, SpoKeyValue key) => throw new NotSupportedException();
        public Task<IReadOnlyList<object?>?> ReadRowAsync(SchemaTable table, SpoKeyValue key, CancellationToken cancellationToken) => throw new NotSupportedException();
        public IReadOnlyList<object?> Insert(ISpoTransaction transaction, SchemaTable table, IReadOnlyList<object?> values) => throw new NotSupportedException();
        public Task<IReadOnlyList<object?>> InsertAsync(ISpoTransaction transaction, SchemaTable table, IReadOnlyList<object?> values, CancellationToken cancellationToken) => throw new NotSupportedException();
        public int Update(ISpoTransaction transaction, SchemaTable table, SpoKeyValue key, IReadOnlyList<SpoColumnValue> changes, string? versionColumn, long? expectedVersion) => throw new NotSupportedException();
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

    // Bytes one query of the given size allocates, in a fresh ObjectSpace each time: the smallest of the rounds, which is the cost
    // once nothing is created for the first time any more.
    private static long QueryCost<T>(SpoModel model, Rows rows, int count) where T : SPOLiteObject
    {
        rows.Count = count;
        var least = long.MaxValue;
        for (var i = 0; i < Rounds; i++)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            Run();
            least = Math.Min(least, GC.GetAllocatedBytesForCurrentThread() - before);
        }
        return least;

        void Run()
        {
            using var space = model.OpenObjectSpace();
            if (space.Query<T>().ToList().Count != count)
                throw new InvalidOperationException("The query did not return its rows.");
        }
    }

    private static double PerObject<T>(SpoModel model, Rows rows) where T : SPOLiteObject =>
        (QueryCost<T>(model, rows, 200) - QueryCost<T>(model, rows, 100)) / 100.0;

    [Fact]
    public void ALoadedObjectCostsAtMostTheRecordedBudgetMore()
    {
        if (IntPtr.Size != 8)
            return; // the recorded numbers are those of a 64-bit process

        var rows = new Rows();
        var model = new SpoModelBuilder().AddModule<Module>().Build(rows);

        var item = PerObject<LgaItem>(model, rows);
        var plain = PerObject<LgaPlain>(model, rows);
        output.WriteLine($"Per further loaded object: {item} bytes with a reference (before: {ItemBefore}), {plain} bytes without (before: {PlainBefore}).");

        // A class with nothing to load lazily is in no group: it pays for the two fields of the tracking record only.
        Assert.InRange(plain, 1, Math.Min(PlainBefore + TrackingBudget, PlainA11Budget));
        Assert.InRange(item, 1, Math.Min(ItemBefore + TrackingBudget + GroupBudget, ItemA11Budget));
    }
}
