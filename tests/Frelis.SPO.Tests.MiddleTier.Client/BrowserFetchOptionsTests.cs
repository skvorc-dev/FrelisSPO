using Frelis.SPO.MiddleTier.Client;
using Xunit;

namespace Frelis.SPO.Tests.MiddleTier.Client;

/// <summary>The browser transport's fetch settings (card P1.F26.27): the bearer token is the only credential, and a redirect is an error.</summary>
public sealed class BrowserFetchOptionsTests
{
    [Fact]
    public void ABrowserRequestSendsNoCookiesAndRefusesRedirects()
    {
        var options = HttpTransport.BrowserFetchOptions;

        Assert.Equal("omit", options["credentials"]);
        Assert.Equal("error", options["redirect"]);
    }
}
