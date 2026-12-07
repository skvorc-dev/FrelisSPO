using System.Globalization;

namespace Frelis.SPO.Abstractions.Providers;

/// <summary>A savepoint inside a provider transaction, named by its place: <c>spo_&lt;depth&gt;_&lt;sequence&gt;</c> (D-86).</summary>
/// <remarks>
/// The name is built from two numbers and nothing else, so it never carries input text into SQL. FrankenSPO creates the values; a
/// provider only renders <see cref="Name"/>. Experimental (D-64).
/// </remarks>
public readonly record struct SpoSavepoint
{
    /// <summary>Creates a savepoint value.</summary>
    /// <param name="depth">How many savepoints are open once this one is, counted from 1; 0 is the provider's own savepoint on an application-owned transaction.</param>
    /// <param name="sequence">The running number of the savepoint in its transaction, counted from 1.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="depth"/> is negative or <paramref name="sequence"/> is less than 1.</exception>
    public SpoSavepoint(int depth, int sequence)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(depth);
        ArgumentOutOfRangeException.ThrowIfLessThan(sequence, 1);
        Depth = depth;
        Sequence = sequence;
    }

    /// <summary>How many savepoints are open once this one is.</summary>
    public int Depth { get; }

    /// <summary>The running number of the savepoint in its transaction.</summary>
    public int Sequence { get; }

    /// <summary>The name to render: <c>spo_&lt;depth&gt;_&lt;sequence&gt;</c>, digits in the invariant culture; at most 25 characters.</summary>
    /// <remarks>A value made with <c>default</c> has no valid name and throws here.</remarks>
    /// <exception cref="InvalidOperationException">The value was not created through the constructor.</exception>
    public string Name => Sequence < 1
        ? throw new InvalidOperationException()
        : string.Create(CultureInfo.InvariantCulture, $"spo_{Depth}_{Sequence}");
}
