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
        host.Run(async context =>
        {
            // Exercise a normal bounded response and a chunked response whose final EOF has yet to arrive.
            if (probe)
                await context.Response.Body.WriteAsync(new byte[3], context.RequestAborted);
            else
                context.Response.ContentLength = 1;
            await context.Response.Body.FlushAsync(context.RequestAborted);
            headersSent.SetResult();
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(5), context.RequestAborted);
                if (!probe)
                    await context.Response.Body.WriteAsync(new byte[1], context.RequestAborted);
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
            {
                // The client has closed the response during its deadline.
            }
        });
        await host.StartAsync();
        using var transport = new HttpTransport(new SpoMiddleTierClientOptions
        {
            BaseAddress = new Uri(host.Urls.Single()),
            Timeout = TimeSpan.FromSeconds(1),
            MaxResponseBytes = 3,
        }, "test");
        var request = new TransportRequest(SpoWireProtocol.ScalarRoute, Guid.NewGuid(), [], null, []);
        var stopwatch = Stopwatch.StartNew();
        var failure = await Assert.ThrowsAsync<TransportException>(async () => await transport.PostAsync(false, request, default));
        Assert.IsAssignableFrom<OperationCanceledException>(failure.InnerException);
        Assert.True(headersSent.Task.IsCompletedSuccessfully);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(3), $"The body was held for {stopwatch.Elapsed} despite a one-second deadline.");
    }
}
