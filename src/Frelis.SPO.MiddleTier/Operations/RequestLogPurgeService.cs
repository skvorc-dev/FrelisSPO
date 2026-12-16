using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Frelis.SPO.MiddleTier.Operations;

/// <summary>Purges the request log on <see cref="SpoMiddleTierOptions.RequestLogPurgeInterval"/>, on the model's clock (card P1.F26.9).</summary>
/// <remarks>A failed purge is logged at Warning and tried again at the next tick; markers past their retention only take space until then.</remarks>
internal sealed class RequestLogPurgeService(RequestLog log, SpoMiddleTierOptions options, ILoggerFactory? loggers = null) : BackgroundService
{
    private static readonly Action<ILogger, string, string, Exception?> PurgeFailed = LoggerMessage.Define<string, string>(
        LogLevel.Warning, new EventId(1, "RequestLogPurgeFailed"),
        "The middle tier's request log purge failed; it runs again at the next interval. Exception {ExceptionType}, code {ErrorCode}.");

    private readonly ILogger logger = (loggers ?? NullLoggerFactory.Instance).CreateLogger("Frelis.SPO.MiddleTier");

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (log.Clock is not { } clock)
            return;
        using var timer = new PeriodicTimer(options.RequestLogPurgeInterval, clock);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                try
                {
                    await log.PurgeAsync(clock.GetUtcNow(), stoppingToken).ConfigureAwait(false);
                }
                catch (Exception failure) when (failure is not OperationCanceledException)
                {
                    PurgeFailed(logger, Pipeline.FailureLog.Types(failure), Pipeline.FailureLog.Code(failure), null); // never its message (card P1.INNER)
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The host is stopping.
        }
    }
}
