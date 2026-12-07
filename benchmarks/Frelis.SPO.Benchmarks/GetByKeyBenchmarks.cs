using BenchmarkDotNet.Attributes;
using Dapper;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Frelis.SPO.Benchmarks;

[MemoryDiagnoser]
public class GetByKeyBenchmarks : BenchmarkBase
{
    private Guid targetKey;
    private HandWrittenBaseline handWritten = null!;

    [GlobalSetup]
    public void Setup()
    {
        InitializeEnvironment();
        SeedDatabase(1000);

        using var connection = new SqliteConnection(ConnectionString);
        connection.Open();
        var keyStr = connection.QuerySingle<string>("SELECT id FROM benchmark_items WHERE value = 500");
        targetKey = Guid.Parse(keyStr);
        handWritten = new HandWrittenBaseline(ConnectionString, LobMode.Plain);
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        CleanupEnvironment();
    }

    [Benchmark(Baseline = true)]
    public BenchmarkItem? FrankenSPO()
    {
        using var space = SpoModel.OpenObjectSpace(ConnectionString);
        return space.GetObjectByKey<BenchmarkItem>(targetKey);
    }

    [Benchmark]
    public BenchmarkRow? Dapper()
    {
        using var connection = new SqliteConnection(ConnectionString);
        return connection.QuerySingleOrDefault<BenchmarkRow>(
            $"SELECT {LobSql.For(LobMode.Plain).ItemColumns} FROM benchmark_items WHERE id = @Id",
            new { Id = targetKey.ToString("D") });
    }

    [Benchmark]
    public BenchmarkItem? EFCore()
    {
        using var context = new BenchmarkDbContext(EfOptions);
        return context.Items.AsNoTracking().FirstOrDefault(x => x.Id == targetKey);
    }

    // The hand-written ADO.NET floor of the 2x ratio (D-105 (7)).
    [Benchmark]
    public BenchmarkRow? HandWritten() => handWritten.GetByKey(targetKey);
}
