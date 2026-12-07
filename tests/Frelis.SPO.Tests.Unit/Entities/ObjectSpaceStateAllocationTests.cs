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

[SpoEntity("8b4a5d23-6eaf-4a81-9c93-9e5f6a7b8d01")]
public partial class OsaNote : SPOLiteObject<Guid>
{
    [SpoField(1)] public partial int Number { get; set; }
}

/// <summary>
/// What an ObjectSpace allocates for itself (D-96, card P1.F6.A10): a new ObjectSpace per call is the web and middle-tier pattern, so
/// the identity map, the retired keys, the new-object list, the company table and the cancellation gate are created on first use.
/// The cost is measured per thread with a connection double, so it does not depend on a database.
/// </summary>
public sealed class ObjectSpaceStateAllocationTests(ITestOutputHelper output)
{
    private const int Rounds = 50;

    // Recorded on 64-bit .NET 10 with this very test at the commit before the state became lazy (card P1.F6.A10).
    private const long OpenGetDisposeBefore = 4888;
    private const long OpenQueryDisposeBefore = 8464;
    private const long OpenDisposeBefore = 1288;

    private const long OpenGetDisposeBudget = OpenGetDisposeBefore - 400;
    // Card P1.F6.A11: ten rows of boxed rows cost 8024 bytes at the commit before it and 7368 after (no key object per row).
    // Later features (protected fields, read audit hooks) added a few bytes; it measures 7624 bytes (card P1.F26.48, 2026-12-05).
    private const long OpenQueryDisposeBudget = 8024 - 350;

    // The ObjectSpace's own state: at least 25 % less than before (it measured 768 bytes after). The nested ObjectSpace (card P1.F5b)
    // and the protected-field fields (card P1.F16.4) added instance fields. It measures 936 bytes (card P1.F26.48, 2026-12-05): state only
    // some ObjectSpaces use goes behind one reference (SpoObjectSpace.RareState), not into fields of its own.
    private const long OpenDisposeBudget = OpenDisposeBefore * 3 / 4;

    private sealed class Module : ISpoModule
    {
        public IEnumerable<EntityMetadata> Entities => [OsaNote.SpoMetadata];
    }

    // Answers a query with Count prepared rows and a read by key with one row; everything else is not called by these tests.
    private sealed class Rows : ISpoProvider, ISpoConnection
    {
        private static readonly Guid RowKey = Guid.CreateVersion7();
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
                prepared[query.Table.Name] = rows = [.. Enumerable.Range(0, 50).Select(n => (IReadOnlyList<object?>)[.. query.Table.Columns.Select(c => Value(c.Name, n, unique: true))])];
            return new ArraySegment<IReadOnlyList<object?>>(rows, 0, Count);
        }

        private static object? Value(string column, int row, bool unique) => column switch
        {
            "Id" => unique ? Guid.CreateVersion7() : RowKey,
            "Number" => row,
            _ => throw new NotSupportedException(column),
        };

        public IReadOnlyList<object?>? ReadRow(SchemaTable table, SpoKeyValue key) => [.. table.Columns.Select(c => Value(c.Name, 0, unique: false))];

        public void EnsureSchema(SchemaModel model, SpoSchemaMode mode) { }
        public Task EnsureSchemaAsync(SchemaModel model, SpoSchemaMode mode, CancellationToken cancellationToken) => Task.CompletedTask;
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        public Task<IReadOnlyList<IReadOnlyList<object?>>> QueryAsync(SpoQuery query, CancellationToken cancellationToken) => throw new NotSupportedException();
        public ISpoTransaction BeginTransaction() => throw new NotSupportedException();
        public Task<ISpoTransaction> BeginTransactionAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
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

    // The smallest of the rounds: the cost once nothing is created for the first time any more.
    private static long Least(Action run)
    {
        run();
        var least = long.MaxValue;
        for (var i = 0; i < Rounds; i++)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            run();
            least = Math.Min(least, GC.GetAllocatedBytesForCurrentThread() - before);
        }
        return least;
    }

    [Fact]
    public void TheSharedEmptyInstancesStayEmpty()
    {
        var model = new SpoModelBuilder().AddModule<Module>().Build(new Rows { Count = 10 });
        using (var space = model.OpenObjectSpace())
        {
            _ = space.Query<OsaNote>().ToList();
            _ = space.CreateObject<OsaNote>();
        }
        Assert.True(Frelis.SPO.Core.ObjectSpace.SpoObjectSpace.SharedEmptiesAreEmpty);
    }

    [Fact]
    public void AnObjectSpaceCreatesItsStateOnFirstUse()
    {
        if (IntPtr.Size != 8)
            return; // the recorded numbers are those of a 64-bit process

        var rows = new Rows { Count = 10 };
        var model = new SpoModelBuilder().AddModule<Module>().Build(rows);
        var key = new SpoKeyValue(Guid.Empty);

        var empty = Least(() => model.OpenObjectSpace().Dispose());
        var get = Least(() =>
        {
            using var space = model.OpenObjectSpace();
            _ = space.GetObjectByKey<OsaNote>(key) ?? throw new InvalidOperationException("The row was not found.");
        });
        var query = Least(() =>
        {
            using var space = model.OpenObjectSpace();
            if (space.Query<OsaNote>().ToList().Count != 10)
                throw new InvalidOperationException("The query did not return its rows.");
        });
        output.WriteLine($"Open and dispose: {empty} bytes (before: {OpenDisposeBefore}). Open, get by key, dispose: {get} (before: {OpenGetDisposeBefore}). Open, query 10, dispose: {query} (before: {OpenQueryDisposeBefore}).");

        Assert.InRange(empty, 1, OpenDisposeBudget);
        Assert.InRange(get, 1, OpenGetDisposeBudget);
        Assert.InRange(query, 1, OpenQueryDisposeBudget);
    }
}
