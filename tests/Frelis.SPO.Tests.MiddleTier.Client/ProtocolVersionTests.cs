using Frelis.SPO.MiddleTier.Client;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Frelis.SPO.Tests.MiddleTier.Client;

public sealed class ProtocolVersionTests
{
    [Theory]
    [InlineData("v0", false)]
    [InlineData("v1", true)]
    [InlineData("v2", false)]
    public async Task TheFirstSessionRequestRequiresASupportedProtocolVersion(string version, bool supported)
    {
        await using var host = await ClientHost.StartAsync();
        var handler = new ScriptedHandler(host.Server)
        {
            Before = (route, request, _) =>
            {
                Assert.Equal("session", route);
                var uri = Assert.IsType<Uri>(request.RequestUri);
                Assert.Equal("/spo/v1/session", uri.AbsolutePath);
                request.RequestUri = new UriBuilder(uri) { Path = $"/spo/{version}/session" }.Uri;
                return ValueTask.FromResult<HttpResponseMessage?>(null);
            },
        };
        await using var services = ClientHost.Client(handler);
        var factory = services.GetRequiredService<SpoMiddleTierObjectSpaceFactory>();

        if (supported)
        {
            await using var space = await factory.CreateObjectSpaceAsync();
            Assert.False(space.IsDisposed);
        }
        else
        {
            var error = await Assert.ThrowsAsync<SpoMiddleTierClientException>(() => factory.CreateObjectSpaceAsync().AsTask());
            Assert.Equal(404, error.StatusCode);
            Assert.Equal("SPO1208", error.Code);
            Assert.Contains(version, error.Message, StringComparison.Ordinal);
            Assert.Contains("v1", error.Message, StringComparison.Ordinal);
        }

        Assert.Equal(1, handler.Count("session"));
    }
}
