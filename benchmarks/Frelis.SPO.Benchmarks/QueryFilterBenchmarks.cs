using BenchmarkDotNet.Attributes;
using Dapper;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Frelis.SPO.Benchmarks;

[MemoryDiagnoser]
public class QueryFilterBenchmarks : BenchmarkBase
{
    [GlobalSetup]
    public void Setup()
    {
        InitializeEnvironment();
        SeedDatabase(1000);
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        CleanupEnvironment();
    }

    [Benchmark(Baseline = true)]
    public List<BenchmarkItem> FrankenSPO()
    {
        using var space = SpoModel.OpenObjectSpace(ConnectionString);
        return space.Query<BenchmarkItem>().Where(x => x.Value >= 100 && x.Value < 200).ToList();
    }

    [Benchmark]
    public List<BenchmarkRow> Dapper()
    {
        using var connection = new SqliteConnection(ConnectionString);
        return connection.Query<BenchmarkRow>(
            $"SELECT {LobSql.For(LobMode.Plain).ItemColumns} FROM benchmark_items WHERE value >= 100 AND value < 200")
            .AsList();
    }

    [Benchmark]
    public List<BenchmarkItem> EFCore()
    {
        using var context = new BenchmarkDbContext(EfOptions);
        return context.Items.AsNoTracking().Where(x => x.Value >= 100 && x.Value < 200).ToList();
    }
}
