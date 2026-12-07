using System.Buffers.Binary;
using System.Runtime.CompilerServices;

namespace Frelis.SPO.Abstractions.Entities;

/// <summary>
/// The one place FrankenSPO makes a Guid: a version-7 Guid (RFC 9562) that is larger than every one made before it from the same clock in this
/// process, also within one millisecond (§6.2, a counter in <c>rand_a</c>), so rows ordered by such a key keep the order they were made in.
/// </summary>
/// <remarks>
/// <para>The 12 bits behind the version hold the counter: it starts at a random value of its lower half in a new millisecond and goes up by one for
/// each further Guid of it; when it runs out, the next millisecond is borrowed. The other 62 bits stay random. A clock that steps back by up to ten
/// seconds does not take the order with it; a larger step is followed, as a clock that was set.</para>
/// <para>Every clock (<see cref="TimeProvider"/>) has a sequence of its own, so a model with a clock of its own, as a test's, keeps its times. The
/// order is promised within one process only.</para>
/// </remarks>
internal static class SpoGuid
{
    private const long ToleratedStepBack = 10_000; // milliseconds

    private static readonly Sequence OfSystemClock = new();
    private static readonly ConditionalWeakTable<TimeProvider, Sequence> OfOtherClocks = new();

    /// <summary>A new Guid of the system clock.</summary>
    public static Guid NewVersion7() => NewVersion7(TimeProvider.System);

    /// <summary>A new Guid of <paramref name="clock"/>.</summary>
    public static Guid NewVersion7(TimeProvider clock) => NewVersion7(clock, clock.GetUtcNow());

    /// <summary>A new Guid of <paramref name="clock"/> for a time already read from it.</summary>
    public static Guid NewVersion7(TimeProvider clock, DateTimeOffset now)
    {
        var sequence = ReferenceEquals(clock, TimeProvider.System) ? OfSystemClock : OfOtherClocks.GetValue(clock, static _ => new Sequence());
        // The runtime's Guid gives the time, the version, the variant and the random bits; only the 12 bits of the counter are set here.
        Span<byte> bytes = stackalloc byte[16];
        Guid.CreateVersion7(now).TryWriteBytes(bytes, bigEndian: true, out _);
        var millisecond = (long)(BinaryPrimitives.ReadUInt64BigEndian(bytes) >> 16);
        var start = ((bytes[6] & 0x07) << 8) | bytes[7];
        var taken = sequence.Take((millisecond << 12) | (long)start);
        BinaryPrimitives.WriteUInt64BigEndian(bytes, ((ulong)(taken >> 12) << 16) | 0x7000UL | (ulong)(taken & 0xFFF));
        return new Guid(bytes, bigEndian: true);
    }

    // The millisecond and the counter of the last Guid in one number, taken without a lock.
    private sealed class Sequence
    {
        private long last;

        public long Take(long fresh)
        {
            var seen = Volatile.Read(ref last);
            while (true)
            {
                var next = fresh > seen || (seen >> 12) - (fresh >> 12) > ToleratedStepBack ? fresh : seen + 1;
                var found = Interlocked.CompareExchange(ref last, next, seen);
                if (found == seen)
                    return next;
                seen = found;
            }
        }
    }
}
