namespace Frelis.SPO.MiddleTier.Client;

/// <summary>What the middle-tier client needs to reach a server (D-164, card P1.F26.10).</summary>
/// <remarks>
/// <para>Experimental (D-64). The client holds no credential: the token callbacks are called for every request and nothing they return is stored
/// beyond the request (the session cache keeps a hash of it, not the token).</para>
/// <para>The callbacks take the <see cref="IServiceProvider"/> of the scope the ObjectSpace factory was resolved from, so in Blazor Server each circuit
/// reads its own token. Register the client where its scope is the circuit's.</para>
/// </remarks>
public sealed class SpoMiddleTierClientOptions
{
    /// <summary>The address of the server's middle-tier route, for example <c>https://erp.example.com/spo/</c>. Required, absolute, <c>https</c>.</summary>
    public Uri? BaseAddress { get; set; }

    /// <summary>Gives the bearer token of the signed-in user for one request, asynchronously; null sends no <c>Authorization</c> header.</summary>
    public Func<IServiceProvider, CancellationToken, ValueTask<string?>>? AccessToken { get; set; }

    /// <summary>Gives the bearer token for a synchronous call (desktop). Without it a synchronous call is <c>SPO1241</c>, never sync-over-async.</summary>
    public Func<IServiceProvider, string?>? AccessTokenSync { get; set; }

    /// <summary>
    /// The handler that sends the requests; null (the default) uses a handler that follows no redirect and decompresses answers. A handler you pass must
    /// implement both <c>Send</c> and <c>SendAsync</c> (the synchronous forms of the ObjectSpace use <c>Send</c>) and must not follow redirects itself: an <c>HttpClientHandler</c> or <c>SocketsHttpHandler</c> (also inside a <c>DelegatingHandler</c> chain) with <c>AllowAutoRedirect</c> true is refused (<c>SPO1240</c>); the client cannot see inside any other handler, so any other handler must not follow redirects.
    /// A synchronous response stream it returns must interrupt a pending read when disposed, so the request deadline can end it.
    /// A custom <c>SocketsHttpHandler</c> should use <c>MaxResponseDrainSize = 0</c> to close incomplete responses promptly.
    /// It is not disposed by the client.
    /// </summary>
    public HttpMessageHandler? Handler { get; set; }

    /// <summary>Allows an <c>http</c> base address, for development against a local server only. Default false: it is a startup error otherwise.</summary>
    public bool AllowInsecureHttp { get; set; }

    /// <summary>The most bytes the client reads from one answer, after decompression, for success and error statuses. Default 16 MiB; must be positive.</summary>
    public long MaxResponseBytes { get; set; } = 16L * 1024 * 1024;

    /// <summary>How long one ObjectSpace factory reuses the server's answer to <c>session</c> for the same token and companies. Default 2 minutes; zero turns it off.</summary>
    public TimeSpan SessionCacheDuration { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>The longest one request may take before it is cancelled. Default 100 seconds; must be positive.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(100);

    /// <summary>The longest the transfer of one file's content may take, from the request to its last byte; 10 minutes by default.</summary>
    /// <remarks>It runs while the caller holds the stream, so a stream read slowly or kept open ends with it.</remarks>
    public TimeSpan FileTimeout { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>
    /// How the client watches the server's availability (D-185, card P1.F26.44): the check interval, the retry delays, the check timeout and the clock. Default: every
    /// 120 seconds, retries after 10, 20 and 30 seconds. The monitor is <c>ISpoObjectSpaceFactory.Availability()</c>; it starts only when the application starts it.
    /// </summary>
    public Frelis.SPO.Abstractions.Availability.SpoAvailabilityOptions Availability { get; set; } = new();
}
