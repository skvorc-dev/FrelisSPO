using System.Net;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Remote;
using Frelis.SPO.MiddleTier;
using Xunit;

namespace Frelis.SPO.Tests.MiddleTier;

public sealed class ServerShutdownTests
{
    [Fact]
    public async Task GracefulShutdownLetsAnInFlightSaveFinishAndPersist()
    {
        var (app, path) = TestServerHost.Build(useLoopback: true);
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var name = $"shutdown-{Guid.NewGuid():N}";
        Assert.True(MtOrder.Gates.TryAdd(name, (entered, release)));
        try
        {
            await using var host = app;
            host.MapSpoMiddleTier("/spo");
            await host.StartAsync();
            using var client = new HttpClient { BaseAddress = new Uri(host.Urls.Single()) };
            var set = CommitWire.Insert(name);
            using var request = new HttpRequestMessage(HttpMethod.Post, "/spo/v1/commit")
            {
                Content = new StringContent(CommitWire.Body(set), Encoding.UTF8, "application/json")
            };
            request.Headers.Add(SpoWireProtocol.ModelHeader, SpoModelFingerprint.Of(MiddleTierModel.Definition()));
            request.Headers.Add(SpoWireProtocol.RequestHeader, set.RequestId.ToString());
            request.Headers.Add("Test-User", "u1");

            var startedStopping = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var registration = host.Lifetime.ApplicationStopping.Register(() => startedStopping.TrySetResult());
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var response = client.SendAsync(request, timeout.Token);
            Task stop;
            try
            {
                Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));
                stop = host.StopAsync(timeout.Token);
                await startedStopping.Task.WaitAsync(timeout.Token);
                Assert.False(response.IsCompleted);
            }
            finally
            {
                release.Set();
            }

            using var answer = await response;
            Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
            var body = await answer.Content.ReadAsByteArrayAsync(timeout.Token);
            var committed = Assert.Single(SpoWireJson.Read(body, SpoWireJsonContext.Default.SpoRemoteCommitAnswer).Entries);
            Assert.Equal(SpoRemoteEntryStatus.Saved, committed.Status);
            await stop;

            await using var scope = host.Services.CreateAsyncScope();
            var space = scope.ServiceProvider.GetRequiredService<ISpoObjectSpace>();
            var persisted = Assert.Single(space.Query<MtOrder>().ToList());
            var key = new SpoKeyValue(CommitWire.KeyOf(committed.Row!));
            Assert.Same(persisted, await space.GetObjectByKeyAsync<MtOrder>(key));
            Assert.Equal(name, persisted.Name);
        }
        finally
        {
            MtOrder.Gates.TryRemove(name, out _);
            foreach (var file in new[] { path, path + "-wal", path + "-shm", path + "-journal" })
                File.Delete(file);
        }
    }
}
