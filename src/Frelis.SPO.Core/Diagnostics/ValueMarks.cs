using System.Runtime.CompilerServices;

namespace Frelis.SPO.Core.Diagnostics;

/// <summary>
/// What a value that is on its way to the driver is, when its stored form does not say it (card P1.F23.4): a <c>Guid</c> that SQLite takes as a
/// blob, or a date or an enum stored as text. Providers mark the object they hand over; only
/// <see cref="ValueRedaction"/> reads the mark.
/// </summary>
/// <remarks>
/// A mark is bound to that one object instance, never to its content, so no other binary or string value can inherit it. Nothing is marked unless a
/// living data layer of the process switched parameter values on, and a value without a mark is judged by its stored form alone (fail closed).
/// </remarks>
internal static class ValueMarks
{
    private static readonly ConditionalWeakTable<object, object> Marks = [];
    private static int layers;

    /// <summary>Whether a living data layer asked for parameter values; while false, marking costs the caller one field read.</summary>
    public static bool Enabled => Volatile.Read(ref layers) > 0;

    /// <summary>Marks values until the returned lease is disposed; a data layer that shows values holds one for its life.</summary>
    public static IDisposable Lease()
    {
        Interlocked.Increment(ref layers);
        return new Held();
    }

    /// <summary>Marks <paramref name="stored"/> as the stored form of a number, <c>Guid</c>, date or enum; <paramref name="shown"/> is what it stands for.</summary>
    /// <returns>The object to hand to the driver in place of <paramref name="stored"/> (a string is copied, so a shared instance is never marked).</returns>
    public static object Typed(object stored, object shown)
    {
        if (!Enabled)
            return stored;
        var own = Own(stored);
        Marks.AddOrUpdate(own, shown);
        return own;
    }

    public static object? Of(object value) => Enabled && Marks.TryGetValue(value, out var shown) ? shown : null;

    private static object Own(object stored) => stored is string text ? new string(text.AsSpan()) : stored;

    private sealed class Held : IDisposable
    {
        private int released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref released, 1) == 0)
                Interlocked.Decrement(ref layers);
        }
    }

}
