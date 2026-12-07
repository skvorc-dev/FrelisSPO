using System.Linq.Expressions;

namespace Frelis.SPO.Core.Query;

/// <summary>
/// The values of one query that the shape scan read, by expression node (card P1.F6.5, D-118 (2)): the one helper through which a captured
/// variable or a folded part of the query is read, in the scan and in the translator.
/// </summary>
/// <remarks>
/// <para>The scan records a value, and the translator that follows takes it from the tape instead of evaluating it again. So a captured value is read
/// once per call (a getter with a side effect runs once, as without the cache), and a plan is made from the very values its key was built from.
/// A value the translator reads that the scan did not (<see cref="Unscanned"/>), or a value the scan read that the translator did not
/// (<see cref="Unread"/>), means the scan and the translator disagree about what the shape depends on: the query is translated and never cached.</para>
/// <para>This is also the only place that evaluates an expression for the translator and the scan; a test pins it. Not thread-safe: one tape per call.</para>
/// </remarks>
internal sealed class ValueTape
{
    // A query reads a handful of values; one that reads more is still read correctly, but never cached.
    private const int MaxTracked = 63;

    private readonly List<(Expression Node, object? Value)> entries = new(0);
    private ulong used;
    private bool unscanned;
    private bool poisoned;
    private (Expression Node, Exception Failure)? failed;

    /// <summary>Evaluates <paramref name="e"/>, from <paramref name="tape"/> when the scan already read it; without a tape it just evaluates.</summary>
    public static object? Read(ValueTape? tape, Expression e) => tape is null ? QueryTranslator.Evaluate(e) : tape.ReadFrom(e);

    /// <summary>Whether a read missed the tape: the translator evaluated something the scan never saw.</summary>
    public bool Unscanned => unscanned;

    /// <summary>Whether a recorded value was never read by the translator, or the scan recorded more values than a tape tracks.</summary>
    public bool Unread => entries.Count > MaxTracked || used != (1UL << entries.Count) - 1;

    /// <summary>Whether the scan's evaluation threw: the plan is then not cached. The translator still reads through the tape and meets the same exception, without evaluating the operand again.</summary>
    public bool Poisoned => poisoned;

    /// <summary>The tape for a translator: always this one, so an operand is evaluated once per call, also when the scan's evaluation failed.</summary>
    public ValueTape ForTranslator => this;

    /// <summary>The scan's read: the value of <paramref name="e"/>, recorded. False when evaluating threw (the tape is then poisoned and not used).</summary>
    public bool TryScan(Expression e, out object? value)
    {
        for (var i = 0; i < entries.Count; i++)
        {
            if (ReferenceEquals(entries[i].Node, e))
            {
                value = entries[i].Value;
                return true;
            }
        }

        try
        {
            value = QueryTranslator.Evaluate(e);
        }
#pragma warning disable CA1031 // Any exception of the captured code: the translator meets it again in its own order and reports it as a cold translation does.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            poisoned = true;
            failed ??= (e, ex);
            value = null;
            return false;
        }

        entries.Add((e, value));
        return true;
    }

    private object? ReadFrom(Expression e)
    {
        for (var i = 0; i < entries.Count; i++)
        {
            if (ReferenceEquals(entries[i].Node, e))
            {
                if (i < MaxTracked)
                    used |= 1UL << i;
                return entries[i].Value;
            }
        }

        // The scan's evaluation of this operand threw: the translator meets that exception, never a second evaluation (a getter ran once).
        if (failed is { } failure && ReferenceEquals(failure.Node, e))
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure.Failure).Throw();

        unscanned = true;
        return QueryTranslator.Evaluate(e);
    }
}
