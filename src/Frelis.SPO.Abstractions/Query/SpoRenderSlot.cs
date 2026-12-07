namespace Frelis.SPO.Abstractions.Query;

/// <summary>Where a cached query plan keeps the SQL template its first rendering made (card P1.F6.15); the renderer fills and reads it.</summary>
/// <remarks>
/// Internal: the plan owns one slot per shape and attaches it to every query it builds; the renderer checks the template against the query
/// it is asked to render, so a slot on a query it does not fit is harmless. The template itself is opaque here (Core defines it).
/// </remarks>
/// <param name="verify">Whether every warm rendering is compared with a cold one (the cache's verify mode).</param>
/// <param name="note">Told after each rendering through the slot: true when the template served it, false when the SQL was rendered; null for none.</param>
internal sealed class SpoRenderSlot(bool verify, Action<bool>? note)
{
    // A plan is shared by every ObjectSpace of the layer, and each ObjectSpace's row scope (query filters, companies, field access) shapes the statement
    // differently, so the slot keeps a few templates; the renderer binds the first that fits the query.
    private const int MaxTemplates = 4;
    private const int MaxFailures = 4;
    private object[] templates = [];
    private int failures;

    /// <summary>Whether every rendering from a template is checked against a cold rendering.</summary>
    public bool Verify => verify;

    /// <summary>The templates made so far (immutable; a new array on every addition).</summary>
    public object[] Templates => Volatile.Read(ref templates);

    /// <summary>Whether another rendering should try to make a template: there is room, and the shape has not failed to make one too often.</summary>
    public bool CanLearn => Volatile.Read(ref templates).Length < MaxTemplates && Volatile.Read(ref failures) < MaxFailures;

    /// <summary>Keeps <paramref name="value"/> as another template, unless the slot is full.</summary>
    public void Add(object value)
    {
        while (true)
        {
            var current = Volatile.Read(ref templates);
            if (current.Length >= MaxTemplates)
                return;
            if (ReferenceEquals(Interlocked.CompareExchange(ref templates, [.. current, value], current), current))
                return;
        }
    }

    /// <summary>Counts a rendering that could not be made a template.</summary>
    public void NoteFailed() => Interlocked.Increment(ref failures);

    /// <summary>Counts one rendering: from the template (<paramref name="warm"/>) or cold.</summary>
    public void Note(bool warm) => note?.Invoke(warm);
}
