using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Filters;
using BenchmarkDotNet.Running;
using Frelis.SPO.Benchmarks.LargeModel;

namespace Frelis.SPO.Benchmarks;

public static class Program
{
    public static void Main(string[] args)
    {
        // The PostgreSQL benchmarks are skipped unless FRANKENSPO_PG names a server (PERF-01).
        var postgreSqlAvailable = Environment.GetEnvironmentVariable("FRANKENSPO_PG") is { Length: > 0 };
        // Likewise the SQL Server cases without FRANKENSPO_MSSQL (card P1.F12.14).
        var sqlServerAvailable = Environment.GetEnvironmentVariable("FRANKENSPO_MSSQL") is { Length: > 0 };
        var config = ManualConfig.Create(DefaultConfig.Instance)
            // BenchmarkDotNet rebuilds the whole project graph for each benchmark class and kills the build after 120 s by default.
            // A shared CI runner can exceed that, which crashed a class (no results) while the build itself was healthy.
            .WithBuildTimeout(TimeSpan.FromMinutes(10))
            .AddFilter(new SimpleFilter(benchmark => postgreSqlAvailable || !typeof(IRequiresPostgreSql).IsAssignableFrom(benchmark.Descriptor.Type)))
            // The line-of-business scenarios (card P1.F6.1) run on a server only when one is named, and there only FrankenSPO's method:
            // the report mode of D-144 has no other library on a server (the comparison suite, step F13, measures them).
            .AddFilter(new SimpleFilter(benchmark => ServerOf(benchmark) switch
            {
                LobProvider.PostgreSql => postgreSqlAvailable && benchmark.Descriptor.WorkloadMethod.Name == "FrankenSPO",
                LobProvider.SqlServer => sqlServerAvailable && benchmark.Descriptor.WorkloadMethod.Name == "FrankenSPO",
                _ => true,
            }));
        BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args, config);
    }

    // The provider a line-of-business case runs on; SQLite for every other benchmark.
    private static LobProvider ServerOf(BenchmarkCase benchmark) =>
        benchmark.Parameters.Items.FirstOrDefault(p => p.Name == "Provider")?.Value as LobProvider? ?? LobProvider.Sqlite;
}
