using System.Runtime.CompilerServices;

namespace Frelis.SPO.Core.Diagnostics;

/// <summary>
/// What a value that is on its way to the driver is, when its stored form does not say it (card P1.F23.4): a <c>Guid</c> that SQLite takes as a
/// blob, a date or an enum stored as text, and a value of a raw statement. Providers and the raw renderer mark the object they hand over; only
/// <see cref="ValueRedaction"/> reads the mark.
/// </summary>
/// <remarks>
/// A mark is bound to that one object instance, never to its content, so no other binary or string value can inherit it. Nothing is marked unless a
/// living data layer of the process switched parameter values on, and a value without a mark is judged by its stored form alone (fail closed).
/// </remarks>
internal static class ValueMarks
{
    private static readonly ConditionalWeakTable<object, Mark> Marks = [];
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
        Marks.AddOrUpdate(own, new Mark(shown, false, false));
        return own;
    }

    /// <summary>Gives a text of a raw statement an instance of its own, before the provider converts it.</summary>
    public static object? Own(object? value, bool raw) => Enabled && raw && value is string text ? new string(text.AsSpan()) : value;

    /// <summary>Marks the stored object of a value of a raw statement: shown only when the caller wrapped it in <c>SpoSql.Loggable</c>.</summary>
    public static void Raw(object stored, bool loggable)
    {
        var value = stored is Sql.IBoundValue bound ? bound.Value : stored;
        if (!Enabled || value is DBNull)
            return;
        var shown = Marks.TryGetValue(value, out var mark) ? mark.Shown : null;
        Marks.AddOrUpdate(value, new Mark(shown, true, loggable));
    }

    public static Mark? Of(object value) => Enabled && Marks.TryGetValue(value, out var mark) ? mark : null;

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

    internal sealed record Mark(object? Shown, bool IsRaw, bool IsLoggable);
}
