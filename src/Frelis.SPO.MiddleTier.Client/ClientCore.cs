using Frelis.SPO.Abstractions.Availability;
using Frelis.SPO.Core.Availability;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Remote;

namespace Frelis.SPO.MiddleTier.Client;

/// <summary>What every ObjectSpace of one client shares: the options, the model bound without a provider, and the transport.</summary>
internal sealed class ClientCore : IDisposable
{
    public ClientCore(SpoModelDefinition definition, SpoMiddleTierClientOptions options, ISpoRemoteTransport? transport = null, TimeProvider? clock = null)
    {
        Options = options;
        Model = definition.BindRemote();
        Clock = clock ?? TimeProvider.System;
        Transport = transport ?? new HttpTransport(options, SpoModelFingerprint.Of(definition));
        var availability = options.Availability ?? new SpoAvailabilityOptions();
        // The monitor belongs to the client, not to the scoped factory: every scope shares what one server's state is. Its options are copied, with the
        // client's clock where the application gave none, so a test clock reaches the retries.
        Monitor = new SpoAvailabilityMonitor(PingAsync, new SpoAvailabilityOptions
        {
            CheckInterval = availability.CheckInterval,
            CheckTimeout = availability.CheckTimeout,
            RetryDelays = availability.RetryDelays,
            Enabled = availability.Enabled,
            TimeProvider = availability.TimeProvider ?? Clock,
        }, SpoMiddleTierClientException.Unreachable);
    }

    /// <summary>The availability monitor of the server (D-185, card P1.F26.44).</summary>
    public SpoAvailabilityMonitor Monitor { get; }

    // The check of the monitor: the anonymous ping. 200 is available; 503 is the server up and its database down; no answer, or anything else (a
    // gateway page), is unreachable. Only the code leaves: no message, no address.
    private async ValueTask<SpoAvailabilityResult> PingAsync(CancellationToken cancellationToken)
    {
        var begun = Clock.GetTimestamp();
        string? code;
        try
        {
            code = await Transport.PingAsync(cancellationToken).ConfigureAwait(false) switch
            {
                200 => null,
                503 => SpoMiddleTierClientException.ServerDatabaseUnavailable,
                _ => SpoMiddleTierClientException.Unreachable,
            };
        }
        catch (Exception e) when (e is TransportException or SpoMiddleTierClientException)
        {
            code = SpoMiddleTierClientException.Unreachable;
        }
        return new SpoAvailabilityResult(code is null, code, Clock.GetElapsedTime(begun));
    }

    public SpoMiddleTierClientOptions Options { get; }

    public SpoModel Model { get; }

    public ISpoRemoteTransport Transport { get; }

    public TimeProvider Clock { get; }

    /// <summary>Sync calls are refused on a browser or mobile host (SPO1091), as in Core.</summary>
    public bool AsyncOnlyHost { get; } = OperatingSystem.IsBrowser() || OperatingSystem.IsAndroid() || OperatingSystem.IsIOS();

    public static void Validate(SpoMiddleTierClientOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.BaseAddress is not { IsAbsoluteUri: true } address)
            throw SpoMiddleTierClientException.Setup(Resources.ClientMessages.BaseAddressInvalid);
        if (address.Scheme == Uri.UriSchemeHttp && !options.AllowInsecureHttp)
            throw SpoMiddleTierClientException.Setup(Resources.ClientMessages.HttpNotAllowed);
        if (address.Scheme != Uri.UriSchemeHttp && address.Scheme != Uri.UriSchemeHttps)
            throw SpoMiddleTierClientException.Setup(Resources.ClientMessages.BaseAddressInvalid);
        for (var handler = options.Handler; handler is not null; handler = (handler as DelegatingHandler)?.InnerHandler)
            if (handler is HttpClientHandler { AllowAutoRedirect: true } or SocketsHttpHandler { AllowAutoRedirect: true })
                throw SpoMiddleTierClientException.Setup(Resources.ClientMessages.HandlerRedirects);
        if (options.MaxResponseBytes <= 0 || options.Timeout <= TimeSpan.Zero || options.FileTimeout <= TimeSpan.Zero || options.FileTimeout > TimeSpan.FromDays(1)
            || options.SessionCacheDuration < TimeSpan.Zero)
            throw SpoMiddleTierClientException.Setup(Resources.ClientMessages.LimitInvalid);
    }

    public void Dispose()
    {
        Monitor.Dispose();
        (Transport as IDisposable)?.Dispose();
    }
}
