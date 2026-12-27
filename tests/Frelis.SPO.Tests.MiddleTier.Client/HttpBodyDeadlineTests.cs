using System.Diagnostics;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Frelis.SPO.Core.Remote;
using Frelis.SPO.MiddleTier.Client;
using Xunit;

namespace Frelis.SPO.Tests.MiddleTier.Client;

public sealed class HttpBodyDeadlineTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheRealSynchronousTransportHonorsTheBodyDeadline(bool probe)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        await using var host = builder.Build();
        var headersSent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finishBody = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        host.Run(async context =>
        {
            if (context.Request.Path == "/warm")
                return;
            // Exercise a normal bounded response and a chunked response whose final EOF has yet to arrive.
            if (probe)
                await context.Response.Body.WriteAsync(new byte[3], context.RequestAborted);
            else
                context.Response.ContentLength = 1;
            await context.Response.Body.FlushAsync(context.RequestAborted);
            headersSent.SetResult();
            try
            {
                await finishBody.Task.WaitAsync(context.RequestAborted);
                if (!probe)
                    await context.Response.Body.WriteAsync(new byte[1], context.RequestAborted);
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
            {
                // The client has closed the response during its deadline.
            }
        });
        await host.StartAsync();
        // The first request of a process can take longer than the deadline on a slow machine; the headers must arrive before it.
        using (var warm = new HttpClient())
            (await warm.GetAsync(new Uri(host.Urls.Single() + "/warm"))).EnsureSuccessStatusCode().Dispose();
        using var transport = new HttpTransport(new SpoMiddleTierClientOptions
        {
            BaseAddress = new Uri(host.Urls.Single()),
            Timeout = TimeSpan.FromSeconds(2),
            MaxResponseBytes = 3,
        }, "test");
        var request = new TransportRequest(SpoWireProtocol.ScalarRoute, Guid.NewGuid(), [], null, []);
        var stopwatch = Stopwatch.StartNew();
        var post = Task.Run(async () => await transport.PostAsync(false, request, default));
        try
        {
            var failure = await Assert.ThrowsAsync<TransportException>(() => post.WaitAsync(TimeSpan.FromSeconds(8)));
            Assert.IsAssignableFrom<OperationCanceledException>(failure.InnerException);
            Assert.True(headersSent.Task.IsCompletedSuccessfully);
            Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(8), $"The body was held for {stopwatch.Elapsed} despite a two-second deadline.");
        }
        finally
        {
            finishBody.TrySetResult();
        }
    }
}
