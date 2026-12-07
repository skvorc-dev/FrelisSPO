using System.Threading.Channels;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;

namespace Frelis.SPO.Core.Audit;

/// <summary>
/// In-process buffered channel and flusher for <see cref="Frelis.SPO.Abstractions.Audit.SpoAuditFailure.Log"/> mode
/// (D-92, card P1.F15.9). Flushes every 500 ms or 200 entries on its own connection, preserves per-entry tenant ids,
/// counts and traces failed flushes without failing reads, and flushes remaining entries on dispose.
/// </summary>
internal sealed class ReadAuditChannel : IDisposable
{
    internal const int BatchSize = 200;
    internal static readonly TimeSpan FlushInterval = TimeSpan.FromMilliseconds(500);

    private readonly SpoModel model;
    private readonly Func<ISpoConnection> openConnection;
    private readonly Channel<ReadAuditRecord> channel = Channel.CreateUnbounded<ReadAuditRecord>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
    private readonly CancellationTokenSource cts = new();
    private readonly Task worker;
    private long failedFlushes;
    private int disposed;

    internal ReadAuditChannel(SpoModel model, Func<ISpoConnection> openConnection)
    {
        this.model = model;
        this.openConnection = openConnection;
        worker = Task.Run(RunAsync);
    }

    internal long FailedFlushCount => Interlocked.Read(ref failedFlushes);

    internal void Enqueue(in ReadAuditRecord record)
    {
        if (Volatile.Read(ref disposed) != 0)
            return;
        channel.Writer.TryWrite(record);
    }

    /// <summary>Flushes all currently queued entries synchronously (used on Dispose and in tests).</summary>
    internal void Flush()
    {
        var batch = DrainAvailable();
        if (batch.Count > 0)
            WriteBatch(batch);
    }

    private async Task RunAsync()
    {
        var batch = new List<ReadAuditRecord>(BatchSize);
        var reader = channel.Reader;
        try
        {
            while (await reader.WaitToReadAsync(cts.Token).ConfigureAwait(false))
            {
                batch.Clear();
                while (batch.Count < BatchSize && reader.TryRead(out var item))
                    batch.Add(item);

                if (batch.Count > 0)
                    WriteBatch(batch);

                if (batch.Count < BatchSize)
                {
                    try
                    {
                        await Task.Delay(FlushInterval, model.TimeProvider, cts.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            var remaining = DrainAvailable();
            if (remaining.Count > 0)
                WriteBatch(remaining);
        }
    }

    private List<ReadAuditRecord> DrainAvailable()
    {
        var list = new List<ReadAuditRecord>();
        while (channel.Reader.TryRead(out var item))
            list.Add(item);
        return list;
    }

    private void WriteBatch(List<ReadAuditRecord> batch)
    {
        try
        {
            using var connection = openConnection();
            ReadAuditRecorder.WriteBatchSync(model, connection, batch);
        }
        catch (Exception ex)
        {
            Interlocked.Increment(ref failedFlushes);
            model.Trace?.Error(SpoTraceEvent.CommandFailed, null, ex.GetType());
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
            return;
        channel.Writer.TryComplete();
        cts.Cancel();
        try
        {
            worker.GetAwaiter().GetResult();
        }
        catch
        {
            // Never throw from Dispose on failed background flush.
        }
        cts.Dispose();
    }
}
