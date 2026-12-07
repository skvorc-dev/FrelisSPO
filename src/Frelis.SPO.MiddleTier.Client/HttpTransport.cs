using System.Buffers;
using System.Net;
using System.Net.Http.Headers;
using Frelis.SPO.Core.Remote;

namespace Frelis.SPO.MiddleTier.Client;

/// <summary>Posts middle-tier requests over HTTP: no redirect is followed, and an answer is read only up to <c>MaxResponseBytes</c>.</summary>
internal sealed class HttpTransport : ISpoRemoteTransport, IDisposable
{
    // The key the browser handler reads its fetch settings from (a documented name of Microsoft's WebAssembly HTTP support).
    private static readonly HttpRequestOptionsKey<IDictionary<string, object>> FetchOptions = new("WebAssemblyFetchOptions");

    /// <summary>
    /// The fetch settings of a browser request. <c>credentials: "omit"</c>: the bearer token is the only credential, so the browser sends no cookie, no
    /// HTTP authentication and no client certificate to the middle tier (a cookie would turn a cross-site request into an authenticated one);
    /// <c>redirect: "error"</c>: fetch refuses a redirect, so the token never follows one to another address.
    /// </summary>
    internal static IDictionary<string, object> BrowserFetchOptions => new Dictionary<string, object> { ["credentials"] = "omit", ["redirect"] = "error" };

    private readonly HttpClient client;
    private readonly string fingerprint;
    private readonly Uri baseAddress;
    private readonly long maxResponseBytes;
    private readonly TimeSpan timeout;
    private readonly TimeSpan fileTimeout;

    public HttpTransport(SpoMiddleTierClientOptions options, string fingerprint)
    {
        this.fingerprint = fingerprint;
        baseAddress = Normalize(options.BaseAddress!);
        maxResponseBytes = options.MaxResponseBytes;
        timeout = options.Timeout;
        fileTimeout = options.FileTimeout;
        // The handler decides redirects and decompression; the default one follows none, so a token never goes to another address.
        // In a browser the handler is the browser's fetch: it throws PlatformNotSupportedException for these socket properties,
        // decompresses itself, sends no cookies from here, and its redirect rule is set per request below.
        client = options.Handler is { } handler
            ? new HttpClient(handler, disposeHandler: false)
            : OperatingSystem.IsBrowser()
                ? new HttpClient()
                : new HttpClient(new SocketsHttpHandler
                {
                    AllowAutoRedirect = false,
                    AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
                    UseCookies = false,
                });
        client.Timeout = System.Threading.Timeout.InfiniteTimeSpan; // per request, below, so that a sync call has the same bound
    }

    public void Dispose() => client.Dispose();

    public async ValueTask<TransportAnswer> PostAsync(bool async, TransportRequest request, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        try
        {
            using var message = Message(request);

            using var response = async
                ? await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false)
                : client.Send(message, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            var status = (int)response.StatusCode;
            if (status is >= 300 and < 400)
                throw SpoMiddleTierClientException.Redirect(status);
            if (response.Content.Headers.ContentLength > maxResponseBytes)
                throw SpoMiddleTierClientException.TooLarge(maxResponseBytes);
            var body = await ReadBoundedAsync(async, response.Content, deadline.Token).ConfigureAwait(false);
            long? securityVersion = response.Headers.TryGetValues(SpoWireProtocol.SecurityVersionHeader, out var values)
                && long.TryParse(values.FirstOrDefault(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var parsed)
                ? parsed
                : null;
            return new TransportAnswer(status, body, securityVersion);
        }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException)
        {
            // The caller's own cancellation is theirs, whatever the stack made of it while the request was being sent (an IOException, an
            // HttpRequestException): it surfaces as the cancellation it is (card P1.F26.43). A timeout (our own deadline) is a lost answer
            // like a dropped connection.
            if (cancellationToken.IsCancellationRequested)
                throw new OperationCanceledException(cancellationToken);
            throw new TransportException(e);
        }
    }

    public async ValueTask<TransportDownload> DownloadAsync(bool async, TransportRequest request, CancellationToken cancellationToken)
    {
        // One bound for the whole transfer: it ends with the stream, which the caller reads at its own pace.
        var deadline = new CancellationTokenSource(fileTimeout);
        HttpResponseMessage? response = null;
        var handedOut = false;
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
            using var message = Message(request);
            response = async
                ? await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, linked.Token).ConfigureAwait(false)
                : client.Send(message, HttpCompletionOption.ResponseHeadersRead, linked.Token);
            var status = (int)response.StatusCode;
            if (status is >= 300 and < 400)
                throw SpoMiddleTierClientException.Redirect(status);
            if (status != 200)
                return new TransportDownload(status, null, await ReadBoundedAsync(async, response.Content, linked.Token).ConfigureAwait(false));
            var body = async
                ? await response.Content.ReadAsStreamAsync(linked.Token).ConfigureAwait(false)
                : response.Content.ReadAsStream(linked.Token);
            var content = new DownloadStream(body, response, deadline);
            handedOut = true;
            return new TransportDownload(status, content, []);
        }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException)
        {
            if (cancellationToken.IsCancellationRequested)
                throw new OperationCanceledException(cancellationToken);
            throw new TransportException(e);
        }
        finally
        {
            if (!handedOut)
            {
                response?.Dispose();
                deadline.Dispose();
            }
        }
    }

    public async ValueTask<TransportAnswer> UploadAsync(bool async, TransportRequest request, Stream content, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(fileTimeout);
        try
        {
            using var message = Message(request);
            message.Content = new UploadContent(request.Body, content);
            using var response = async
                ? await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false)
                : client.Send(message, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            var status = (int)response.StatusCode;
            return status is >= 300 and < 400
                ? throw SpoMiddleTierClientException.Redirect(status)
                : new TransportAnswer(status, await ReadBoundedAsync(async, response.Content, deadline.Token).ConfigureAwait(false));
        }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException)
        {
            if (cancellationToken.IsCancellationRequested)
                throw new OperationCanceledException(cancellationToken);
            throw new TransportException(e);
        }
    }

    private HttpRequestMessage Message(TransportRequest request)
    {
        var message = new HttpRequestMessage(HttpMethod.Post, new Uri(baseAddress, SpoWireProtocol.Route(request.Route)));
        message.Headers.Add(SpoWireProtocol.ModelHeader, fingerprint);
        message.Headers.Add(SpoWireProtocol.RequestHeader, request.RequestId.ToString("D"));
        message.Headers.Add(SpoWireProtocol.CompaniesHeader, SpoWireProtocol.FormatCompanies(request.Companies));
        if (request.Token is { Length: > 0 } token)
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (OperatingSystem.IsBrowser())
            message.Options.Set(FetchOptions, BrowserFetchOptions);
        message.Content = new ByteArrayContent(request.Body);
        message.Content.Headers.ContentType = new MediaTypeHeaderValue(SpoWireProtocol.MediaType) { CharSet = "utf-8" };
        return message;
    }

    public async ValueTask<int> PingAsync(CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        try
        {
            // No token, no model fingerprint, no request id: the ping is anonymous and a credential never goes to it.
            using var message = new HttpRequestMessage(HttpMethod.Get, new Uri(baseAddress, SpoWireProtocol.Route(SpoWireProtocol.PingRoute)));
            if (OperatingSystem.IsBrowser())
                message.Options.Set(FetchOptions, BrowserFetchOptions);
            using var response = await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
            var status = (int)response.StatusCode;
            return status is >= 300 and < 400 ? throw SpoMiddleTierClientException.Redirect(status) : status;
        }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException)
        {
            if (cancellationToken.IsCancellationRequested)
                throw new OperationCanceledException(cancellationToken);
            throw new TransportException(e);
        }
    }

    private async ValueTask<byte[]> ReadBoundedAsync(bool async, HttpContent content, CancellationToken cancellationToken)
    {
        var stream = async
            ? await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false)
            : content.ReadAsStream(cancellationToken);
        await using (stream.ConfigureAwait(false))
        {
            var buffer = new ArrayBufferWriter<byte>();
            while (true)
            {
                var memory = buffer.GetMemory(16 * 1024);
                var read = async
                    ? await stream.ReadAsync(memory, cancellationToken).ConfigureAwait(false)
                    : stream.Read(memory.Span);
                if (read == 0)
                    return buffer.WrittenSpan.ToArray();
                buffer.Advance(read);
                if (buffer.WrittenCount > maxResponseBytes)
                    throw SpoMiddleTierClientException.TooLarge(maxResponseBytes);
            }
        }
    }

    private static Uri Normalize(Uri address)
    {
        var text = address.AbsoluteUri;
        return text.EndsWith('/') ? address : new Uri(text + "/");
    }
}
