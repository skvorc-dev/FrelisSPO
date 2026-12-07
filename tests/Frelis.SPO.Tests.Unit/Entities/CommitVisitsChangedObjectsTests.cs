using System.Diagnostics;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Xunit;
using Xunit.Abstractions;

namespace Frelis.SPO.Tests.Unit.Entities;

/// <summary>
/// A commit visits the objects that changed, not every tracked one (D-96, card P1.F6.A13). A long-lived ObjectSpace of a desktop screen holds
/// thousands of loaded objects and changes a few; the cost of its commit follows the few. Allocation is measured per thread, never process-wide.
/// </summary>
public sealed class CommitVisitsChangedObjectsTests(ITestOutputHelper output)
{
    private const int Rounds = 40;

    private sealed class Module : ISpoModule
    {
        public IEnumerable<EntityMetadata> Entities => [OsaNote.SpoMetadata];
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

    // A connection that returns Count rows in a fixed order and records what a commit writes: no database, so only the commit's own work is timed.
    private sealed class Writes : ISpoProvider, ISpoConnection
    {
        private IReadOnlyList<object?>[]? rows;
        private readonly NoTransaction transaction = new();

        public int Count { get; set; }
        public List<SpoKeyValue> Updated { get; } = [];
        public List<SpoKeyValue> Deleted { get; } = [];
        public bool FailUpdates { get; set; }

        public string Name => "Writes";
        public bool HasConnectionSource => true;
        public IReadOnlySet<SpoCapability> Capabilities { get; } = new HashSet<SpoCapability> { SpoCapability.AtomicSaveChanges };
        public int MaxIdentifierLength => 63;
        public int MaxParameters => 32766;
        public ISpoConnection Open() => this;
        public ISpoConnection Open(string connectionString) => this;

        public IReadOnlyList<IReadOnlyList<object?>> Query(SpoQuery query)
        {
            rows ??= [.. Enumerable.Range(0, Count).Select(n => (IReadOnlyList<object?>)[.. query.Table.Columns.Select(c => c.Name == "Id" ? Guid.CreateVersion7() : (object)n)])];
            return new ArraySegment<IReadOnlyList<object?>>(rows, 0, Count);
        }

        public ISpoTransaction BeginTransaction() => transaction;

        public int Update(ISpoTransaction transaction, SchemaTable table, SpoKeyValue key, IReadOnlyList<SpoColumnValue> changes, string? versionColumn, long? expectedVersion)
        {
            if (FailUpdates)
                throw new InvalidOperationException("The write failed.");
            Updated.Add(key);
            return 1;
        }

        public int Delete(ISpoTransaction transaction, SchemaTable table, SpoKeyValue key, string? versionColumn = null, long? expectedVersion = null)
        {
            Deleted.Add(key);
            return 1;
        }

        public void EnsureSchema(SchemaModel model, SpoSchemaMode mode) { }
        public Task EnsureSchemaAsync(SchemaModel model, SpoSchemaMode mode, CancellationToken cancellationToken) => Task.CompletedTask;
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        public Task<ISpoTransaction> BeginTransactionAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<IReadOnlyList<object?>>> QueryAsync(SpoQuery query, CancellationToken cancellationToken) => throw new NotSupportedException();
        public IReadOnlyList<object?>? ReadRow(SchemaTable table, SpoKeyValue key) => throw new NotSupportedException();
        public Task<IReadOnlyList<object?>?> ReadRowAsync(SchemaTable table, SpoKeyValue key, CancellationToken cancellationToken) => throw new NotSupportedException();
        public IReadOnlyList<object?> Insert(ISpoTransaction transaction, SchemaTable table, IReadOnlyList<object?> values) => throw new NotSupportedException();
        public Task<IReadOnlyList<object?>> InsertAsync(ISpoTransaction transaction, SchemaTable table, IReadOnlyList<object?> values, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<int> UpdateAsync(ISpoTransaction transaction, SchemaTable table, SpoKeyValue key, IReadOnlyList<SpoColumnValue> changes, string? versionColumn, long? expectedVersion, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<int> DeleteAsync(ISpoTransaction transaction, SchemaTable table, SpoKeyValue key, string? versionColumn, long? expectedVersion, CancellationToken cancellationToken) => throw new NotSupportedException();
        long ISpoConnection.Count(SpoQuery query) => throw new NotSupportedException();
        public Task<long> CountAsync(SpoQuery query, CancellationToken cancellationToken) => throw new NotSupportedException();
        public object? Aggregate(SpoQuery query, SpoAggregate aggregate, string column) => throw new NotSupportedException();
        public Task<object?> AggregateAsync(SpoQuery query, SpoAggregate aggregate, string column, CancellationToken cancellationToken) => throw new NotSupportedException();
        public bool Any(SpoQuery query) => throw new NotSupportedException();
        public Task<bool> AnyAsync(SpoQuery query, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private static (Writes Connection, ISpoObjectSpace Space, List<OsaNote> Notes) Open(int loaded)
    {
        var connection = new Writes { Count = loaded };
        var space = new SpoModelBuilder().AddModule<Module>().Build(connection).OpenObjectSpace();
        return (connection, space, [.. space.Query<OsaNote>()]);
    }

    // The cost of one commit of one changed object, once nothing is created for the first time any more: the least allocation and the least time of the rounds.
    private static (long Bytes, long Ticks) Measure(int loaded)
    {
        var (_, space, notes) = Open(loaded);
        using (space)
        {
            var changed = notes[0];
            changed.Number++;
            space.CommitChanges();
            var (bytes, ticks) = (long.MaxValue, long.MaxValue);
            for (var i = 0; i < Rounds; i++)
            {
                changed.Number++;
                var (roundBytes, roundTicks) = TimedCommit(space);
                bytes = Math.Min(bytes, roundBytes);
                ticks = Math.Min(ticks, roundTicks);
            }
            return (bytes, ticks);
        }
    }

    // Each round is a commit of its own on purpose: a commit in the body of a loop is what the analyzer SPO0090 warns about for application code.
    private static (long Bytes, long Ticks) TimedCommit(ISpoObjectSpace space)
    {
        var (memory, start) = (GC.GetAllocatedBytesForCurrentThread(), Stopwatch.GetTimestamp());
        space.CommitChanges();
        return (GC.GetAllocatedBytesForCurrentThread() - memory, Stopwatch.GetTimestamp() - start);
    }

    [Fact]
    public void ACommitOfOneChangedObjectDoesNotGrowWithTheLoadedCount()
    {
        var (smallBytes, smallTicks) = Measure(100);
        var (largeBytes, largeTicks) = Measure(10_000);
        output.WriteLine($"100 loaded: {smallBytes} bytes, {smallTicks * 1_000_000 / Stopwatch.Frequency} µs; 10 000 loaded: {largeBytes} bytes, {largeTicks * 1_000_000 / Stopwatch.Frequency} µs");

        Assert.True(largeBytes <= smallBytes + 64, $"allocation grew with the loaded count: {smallBytes} -> {largeBytes} bytes");
        // Walking 10 000 objects in each phase of a commit costs far more than the commit of one; the allowance is for timer noise.
        Assert.True(largeTicks <= smallTicks * 3 + Stopwatch.Frequency / 5_000, $"time grew with the loaded count: {smallTicks} -> {largeTicks} ticks");
    }

    [Fact]
    public void ACommitWritesTheChangedObjectsInLoadOrder()
    {
        var (connection, space, notes) = Open(50);
        using (space)
        {
            // Changed in the reverse of the order they were loaded in.
            foreach (var index in new[] { 40, 7, 23 })
                notes[index].Number += 1000;
            space.CommitChanges();

            Assert.Equal([notes[7].Id, notes[23].Id, notes[40].Id], connection.Updated.Select(key => (Guid)key.ValueAt(0)));
        }
    }

    [Fact]
    public void ACommitThatChangedNothingWritesNothingAndTheNextOneWritesOnlyWhatChangedSince()
    {
        var (connection, space, notes) = Open(20);
        using (space)
        {
            notes[3].Number += 1;
            space.CommitChanges();
            Assert.Single(connection.Updated);

            space.CommitChanges();
            Assert.Single(connection.Updated);
            Assert.False(space.IsModified);

            notes[3].Number += 1;
            notes[9].Number += 1;
            space.CommitChanges();
            Assert.Equal([notes[3].Id, notes[3].Id, notes[9].Id], connection.Updated.Select(key => (Guid)key.ValueAt(0)));
        }
    }

    [Fact]
    public void ARolledBackChangeIsNotWrittenByTheNextCommitAndAChangeAfterTheRollbackIs()
    {
        var (connection, space, notes) = Open(20);
        using (space)
        {
            notes[5].Number += 1;
            Assert.True(space.IsModified);
            space.Rollback();
            Assert.False(space.IsModified);
            Assert.Empty(space.ModifiedObjects);
            space.CommitChanges();
            Assert.Empty(connection.Updated);

            notes[5].Number += 1;
            Assert.Same(notes[5], Assert.Single(space.ModifiedObjects));
            space.CommitChanges();
            Assert.Equal(notes[5].Id, (Guid)Assert.Single(connection.Updated).ValueAt(0));
        }
    }

    [Fact]
    public void AFailedCommitKeepsTheChangeForTheNextOne()
    {
        var (connection, space, notes) = Open(20);
        using (space)
        {
            notes[2].Number += 1;
            connection.FailUpdates = true;
            Assert.ThrowsAny<Exception>(() => space.CommitChanges());
            Assert.True(space.IsModified);
            Assert.Same(notes[2], Assert.Single(space.ModifiedObjects));

            connection.FailUpdates = false;
            space.CommitChanges();
            Assert.Equal(notes[2].Id, (Guid)Assert.Single(connection.Updated).ValueAt(0));
            Assert.False(space.IsModified);
        }
    }

    [Fact]
    public void ADeleteMarkIsPendingUntilTheCommitAndTheDeletedObjectIsNotWrittenAgain()
    {
        var (connection, space, notes) = Open(20);
        using (space)
        {
            space.Delete(notes[11]);
            Assert.True(space.IsModified);
            space.CommitChanges();
            Assert.Equal(notes[11].Id, (Guid)Assert.Single(connection.Deleted).ValueAt(0));
            Assert.False(space.IsModified);

            space.CommitChanges();
            Assert.Single(connection.Deleted);
            Assert.Empty(connection.Updated);
        }
    }

    [Fact]
    public void AnObjectExcludedByCommittingStaysPendingForTheNextCommit()
    {
        var (connection, space, notes) = Open(20);
        using (space)
        {
            notes[4].Number += 1;
            notes[6].Number += 1;
            void Exclude(object? sender, SpoCommittingEventArgs args) => args.Exclude(notes[4]);
            space.Committing += Exclude;
            space.CommitChanges();
            space.Committing -= Exclude;
            Assert.Equal(notes[6].Id, (Guid)Assert.Single(connection.Updated).ValueAt(0));
            Assert.True(space.IsModified);

            space.CommitChanges();
            Assert.Equal([notes[6].Id, notes[4].Id], connection.Updated.Select(key => (Guid)key.ValueAt(0)));
        }
    }

    [Fact]
    public void AnObjectChangedBackToItsOriginalValueIsStillWritten()
    {
        var (connection, space, notes) = Open(20);
        using (space)
        {
            var original = notes[8].Number;
            notes[8].Number = original + 1;
            notes[8].Number = original;
            space.CommitChanges();
            Assert.Equal(notes[8].Id, (Guid)Assert.Single(connection.Updated).ValueAt(0)); // D-106: the change bit stays
        }
    }
}
