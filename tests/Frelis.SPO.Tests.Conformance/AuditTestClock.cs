namespace Frelis.SPO.Tests.Conformance;

internal sealed class AuditTestClock : TimeProvider
{
    private DateTimeOffset now = new(2026, 12, 12, 10, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => now;

    internal DateTime Advance()
    {
        now = now.AddSeconds(1);
        return now.UtcDateTime;
    }
}
