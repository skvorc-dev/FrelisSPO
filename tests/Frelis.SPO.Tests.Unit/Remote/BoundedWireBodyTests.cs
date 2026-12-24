using Frelis.SPO.Core.Remote;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Remote;

public sealed class BoundedWireBodyTests
{
    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 0)]
    [InlineData(false, 256)]
    [InlineData(true, 256)]
    [InlineData(false, 65_537)]
    [InlineData(true, 65_537)]
    public async Task ExactlyTheLimitIsAcceptedAndAnExtraByteIsRefused(bool async, int length)
    {
        var payload = new byte[length + 1];
        Random.Shared.NextBytes(payload);
        using var exact = new MemoryStream(payload, 0, length);
        Assert.Equal(payload[..length], await BoundedWireBody.ReadAsync(exact, async, length, default));
        using var tooLong = new MemoryStream(payload);
        Assert.Null(await BoundedWireBody.ReadAsync(tooLong, async, length, default));
        using var smaller = new MemoryStream(payload, 0, length);
        Assert.Equal(payload[..length], await BoundedWireBody.ReadAsync(smaller, async, length + 1L, default));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public async Task TheDeadlineInterruptsASynchronousMainReadOrEndProbe(int prefixLength)
    {
        using var source = new CancellationTokenSource();
        using var stopped = new ManualResetEventSlim();
        using var body = new WaitingBody(prefixLength, source, stopped);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await BoundedWireBody.ReadAsync(body, false, 3, source.Token));
        Assert.True(stopped.IsSet);
    }

    private sealed class WaitingBody(int prefixLength, CancellationTokenSource source, ManualResetEventSlim stopped)
        : MemoryStream(new byte[prefixLength])
    {
        public override int Read(Span<byte> buffer)
        {
            var read = base.Read(buffer);
            if (read != 0)
                return read;
            // A thread of its own: a timer of the source needs the thread pool, which other tests may keep busy for seconds.
            new Thread(() =>
            {
                Thread.Sleep(20);
                source.Cancel();
            }) { IsBackground = true }.Start();
            if (!stopped.Wait(TimeSpan.FromSeconds(30)))
                throw new TimeoutException("The body read was not interrupted by the deadline.");
            return 0;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                stopped.Set();
            base.Dispose(disposing);
        }
    }

    [Fact]
    public async Task ACancelledReadStillReleasesItsBufferAndASecondReadWorks()
    {
        using var source = new CancellationTokenSource();
        await source.CancelAsync();
        using var body = new MemoryStream([1, 2, 3]);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await BoundedWireBody.ReadAsync(body, true, 3, source.Token));
        Assert.Equal(new byte[] { 1, 2, 3 }, await BoundedWireBody.ReadAsync(body, true, 3, default));
    }
}
