using BenchmarkDotNet.Attributes;
using Dapper;
using Microsoft.Data.Sqlite;

namespace Frelis.SPO.Benchmarks;

[MemoryDiagnoser]
public class ProjectionBenchmarks : BenchmarkBase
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
    public List<BenchmarkDto> FrankenSPO()
    {
        using var space = SpoModel.OpenObjectSpace(ConnectionString);
        return space.Query<BenchmarkItem>()
            .Where(x => x.Value >= 100 && x.Value < 200)
            .Select(x => new BenchmarkDto(x.Name, x.Value))
            .ToList();
    }

    [Benchmark]
    public List<BenchmarkDto> Dapper()
    {
        using var connection = new SqliteConnection(ConnectionString);
        return connection.Query<BenchmarkDto>(
            "SELECT name AS Name, value AS Value FROM benchmark_items WHERE value >= 100 AND value < 200")
            .AsList();
    }

    [Benchmark]
    public List<BenchmarkDto> EFCore()
    {
        using var context = new BenchmarkDbContext(EfOptions);
        return context.Items
            .Where(x => x.Value >= 100 && x.Value < 200)
            .Select(x => new BenchmarkDto(x.Name, x.Value))
            .ToList();
    }
}
