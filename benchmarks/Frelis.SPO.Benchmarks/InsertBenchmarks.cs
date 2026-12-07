using BenchmarkDotNet.Attributes;
using Dapper;
using Microsoft.Data.Sqlite;

namespace Frelis.SPO.Benchmarks;

[MemoryDiagnoser]
public class InsertBenchmarks : BenchmarkBase
{
    [Params(1, 1000)]
    public int Count { get; set; }

    private BenchmarkItem[] itemsToInsert = [];

    [GlobalSetup]
    public void Setup()
    {
        InitializeEnvironment();
    }

    [IterationSetup]
    public void IterationSetup()
    {
        using var connection = new SqliteConnection(ConnectionString);
        connection.Open();
        connection.Execute("DELETE FROM benchmark_items;");

        itemsToInsert = new BenchmarkItem[Count];
        var now = DateTime.UtcNow;
        for (var i = 0; i < Count; i++)
        {
#pragma warning disable SPO0047 // on purpose: plain data for the hand-written SQL and the other libraries, never given to an ObjectSpace
            itemsToInsert[i] = new BenchmarkItem
            {
                OwnId = Guid.CreateVersion7(),
                OwnCreatedAt = now,
                OwnModifiedAt = now,
                Name = $"Item {i:D4}",
                Description = $"Description for benchmark item {i:D4}",
                Value = i
            };
#pragma warning restore SPO0047
        }
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        CleanupEnvironment();
    }

    [Benchmark(Baseline = true)]
    public void FrankenSPO()
    {
        using var space = SpoModel.OpenObjectSpace(ConnectionString);
        for (var i = 0; i < Count; i++)
        {
            var item = itemsToInsert[i];
            var benchmarkItem = space.CreateObject<BenchmarkItem>(item.Id);
            benchmarkItem.Name = item.Name;
            benchmarkItem.Description = item.Description;
            benchmarkItem.Value = item.Value;
        }
        space.CommitChanges();
    }

    [Benchmark]
    public void Dapper()
    {
        using var connection = new SqliteConnection(ConnectionString);
        connection.Open();
        using var transaction = connection.BeginTransaction();
        connection.Execute(
            "INSERT INTO benchmark_items (id, CreatedAt, ModifiedAt, name, description, value) VALUES (@Id, @CreatedAt, @ModifiedAt, @Name, @Description, @Value)",
            itemsToInsert.Select(x => new { Id = x.Id.ToString("D"), CreatedAt = x.CreatedAt.Ticks, ModifiedAt = x.ModifiedAt.Ticks, x.Name, x.Description, x.Value }),
            transaction);
        transaction.Commit();
    }

    [Benchmark]
    public void EFCore()
    {
        using var context = new BenchmarkDbContext(EfOptions);
        for (var i = 0; i < Count; i++)
        {
            var item = itemsToInsert[i];
#pragma warning disable SPO0047 // on purpose: plain data for the hand-written SQL and the other libraries, never given to an ObjectSpace
            context.Items.Add(new BenchmarkItem
            {
                OwnId = item.Id,
                OwnCreatedAt = item.CreatedAt,
                OwnModifiedAt = item.ModifiedAt,
                Name = item.Name,
                Description = item.Description,
                Value = item.Value
            });
#pragma warning restore SPO0047
        }
        context.SaveChanges();
    }
}
