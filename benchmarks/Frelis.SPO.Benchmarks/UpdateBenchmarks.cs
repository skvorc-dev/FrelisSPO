using BenchmarkDotNet.Attributes;
using Dapper;
using Microsoft.Data.Sqlite;

namespace Frelis.SPO.Benchmarks;

[MemoryDiagnoser]
public class UpdateBenchmarks : BenchmarkBase
{
    [GlobalSetup]
    public void Setup()
    {
        InitializeEnvironment();
        SeedDatabase(1000);
    }

    [IterationSetup]
    public void IterationSetup()
    {
        using var connection = new SqliteConnection(ConnectionString);
        connection.Open();
        connection.Execute("UPDATE benchmark_items SET description = 'Original Description' WHERE value >= 100 AND value < 200;");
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
        var items = space.Query<BenchmarkItem>().Where(x => x.Value >= 100 && x.Value < 200).ToList();
        foreach (var item in items)
            item.Description = "Updated by FrankenSPO";
        space.CommitChanges();
    }

    [Benchmark]
    public void Dapper()
    {
        using var connection = new SqliteConnection(ConnectionString);
        connection.Open();
        using var transaction = connection.BeginTransaction();
        var items = connection.Query<BenchmarkRow>(
            $"SELECT {LobSql.For(LobMode.Plain).ItemColumns} FROM benchmark_items WHERE value >= 100 AND value < 200",
            transaction: transaction).AsList();

        var now = DateTime.UtcNow;
        foreach (var item in items)
        {
            item.Description = "Updated by Dapper";
            item.ModifiedAt = now;
        }

        connection.Execute(
            "UPDATE benchmark_items SET description = @Description, ModifiedAt = @ModifiedAt WHERE id = @Id",
            items.Select(x => new { Id = x.Id.ToString("D"), x.Description, ModifiedAt = x.ModifiedAt.Ticks }),
            transaction);
        transaction.Commit();
    }

    [Benchmark]
    public void EFCore()
    {
        using var context = new BenchmarkDbContext(EfOptions);
        var items = context.Items.Where(x => x.Value >= 100 && x.Value < 200).ToList();
        var now = DateTime.UtcNow;
        foreach (var item in items)
        {
            item.Description = "Updated by EFCore";
            item.OwnModifiedAt = now;
        }
        context.SaveChanges();
    }
}
