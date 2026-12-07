using Frelis.SPO.Core.Model;
using SpoExample.Module;
using Microsoft.AspNetCore.Hosting;
using System.Net.Http.Json;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.MiddleTier.Client;
using SpoExample.MiddleTier;
using SpoExample.MiddleTier.Server;

namespace Frelis.SPO.Benchmarks.MiddleTier;

/// <summary>
/// The same operations through a remote ObjectSpace (HTTP/JSON over loopback, the sample's server) and through a local one on the server's own
/// SQLite file. Each pair is one category; the local call is the baseline, so the ratio column is the price of the round trip.
/// </summary>
[MemoryDiagnoser]
[GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
[CategoriesColumn]
public class RoundTripBenchmarks
{
    private const int Rows = 1000;

    private WebApplication app = null!;
    private string path = null!;
    private ServiceProvider clientServices = null!;
    private SpoMiddleTierObjectSpaceFactory remote = null!;
    private ISpoObjectSpaceFactory local = null!;
    private SocketsHttpHandler handler = null!;
    private Guid key;

    [GlobalSetup]
    public async Task SetupAsync()
    {
        path = Path.Combine(Path.GetTempPath(), $"spo-bench-{Guid.CreateVersion7():N}.db");
        app = SampleServer.Build([], builder =>
        {
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Spo:ConnectionString"] = $"Data Source={path};Pooling=True",
                ["Jwt:Key"] = "benchmark-only-key-not-a-secret-0123456789",
            });
            builder.WebHost.UseUrls("http://127.0.0.1:0");
        });
        await app.StartAsync();
        var address = new Uri(app.Urls.First());
        local = app.Services.GetRequiredService<ISpoObjectSpaceFactory>();

        await using (var space = local.CreateObjectSpace())
        {
            for (var i = 0; i < Rows; i++)
            {
                var order = space.CreateObject<SalesOrder>();
                order.Customer = "Customer " + (i % 10);
                order.Total = i;
                order.Status = i % 2 == 0 ? "Open" : "Paid";
            }
            await space.CommitChangesAsync();
            key = (await space.Query<SalesOrder>().FirstAsync()).Id;
        }

        handler = new SocketsHttpHandler { AllowAutoRedirect = false };
        using var http = new HttpClient(handler, disposeHandler: false) { BaseAddress = address };
        using var response = await http.PostAsJsonAsync("/auth/login", new LoginRequest("alice", "alice-demo"), SampleJson.Default.LoginRequest);
        var token = (await response.Content.ReadFromJsonAsync(SampleJson.Default.LoginResponse))!.Token;
        var services = new ServiceCollection();
        services.AddSpoMiddleTierClient(new SpoModelBuilder().AddModule<SampleModule>().Define(), o =>
        {
            o.BaseAddress = new Uri(address, "/spo/");
            o.Handler = handler;
            o.AllowInsecureHttp = true;
            o.AccessToken = (_, _) => ValueTask.FromResult<string?>(token);
        });
        clientServices = services.BuildServiceProvider();
        remote = clientServices.GetRequiredService<SpoMiddleTierObjectSpaceFactory>();
    }

    [GlobalCleanup]
    public async Task CleanupAsync()
    {
        await clientServices.DisposeAsync();
        await app.StopAsync();
        await app.DisposeAsync();
        handler.Dispose();
        foreach (var file in new[] { path, path + "-wal", path + "-shm", path + "-journal" })
            File.Delete(file);
    }

    [Benchmark(Baseline = true), BenchmarkCategory("GetByKey")]
    public async Task<SalesOrder?> GetByKeyLocal()
    {
        await using var space = local.CreateObjectSpace();
        return await space.GetObjectByKeyAsync<SalesOrder>(key);
    }

    [Benchmark, BenchmarkCategory("GetByKey")]
    public async Task<SalesOrder?> GetByKeyRemote()
    {
        await using var space = await remote.CreateObjectSpaceAsync();
        return await space.GetObjectByKeyAsync<SalesOrder>(key);
    }

    [Benchmark(Baseline = true), BenchmarkCategory("List100")]
    public async Task<int> FilteredListOf100Local()
    {
        await using var space = local.CreateObjectSpace();
        return (await space.Query<SalesOrder>().Where(o => o.Status == "Open").OrderBy(o => o.Number).Take(100).ToListAsync()).Count;
    }

    [Benchmark, BenchmarkCategory("List100")]
    public async Task<int> FilteredListOf100Remote()
    {
        await using var space = await remote.CreateObjectSpaceAsync();
        return (await space.Query<SalesOrder>().Where(o => o.Status == "Open").OrderBy(o => o.Number).Take(100).ToListAsync()).Count;
    }

    [Benchmark(Baseline = true), BenchmarkCategory("Commit1")]
    public async Task<long> CommitOneWithSequentialNumberLocal()
    {
        await using var space = local.CreateObjectSpace();
        return await CommitAsync(space, 1);
    }

    [Benchmark, BenchmarkCategory("Commit1")]
    public async Task<long> CommitOneWithSequentialNumberRemote()
    {
        await using var space = await remote.CreateObjectSpaceAsync();
        return await CommitAsync(space, 1);
    }

    [Benchmark(Baseline = true), BenchmarkCategory("Commit100")]
    public async Task<long> CommitHundredLocal()
    {
        await using var space = local.CreateObjectSpace();
        return await CommitAsync(space, 100);
    }

    [Benchmark, BenchmarkCategory("Commit100")]
    public async Task<long> CommitHundredRemote()
    {
        await using var space = await remote.CreateObjectSpaceAsync();
        return await CommitAsync(space, 100);
    }

    private static async Task<long> CommitAsync(ISpoObjectSpace space, int count)
    {
        SalesOrder? last = null;
        for (var i = 0; i < count; i++)
        {
            last = space.CreateObject<SalesOrder>();
            last.Customer = "Benchmark";
            last.Total = i;
        }
        await space.CommitChangesAsync();
        return last!.Number;
    }
}
