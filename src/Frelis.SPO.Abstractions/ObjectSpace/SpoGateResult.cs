using Frelis.SPO.Abstractions.Exceptions;

namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>The answer of a write gate to one change: allowed, or denied with a reason code (D-88, card P1.F10.8; experimental, D-64).</summary>
/// <remarks>
/// The default value is a denial without a reason of its own (<see cref="UnspecifiedReason"/>), so an answer nobody set fails closed.
/// A reason code is the gate's own stable text, such as a rule name; it is reported in <c>SpoAccessDeniedException</c> and must never
/// hold a value of the object.
/// </remarks>
public readonly record struct SpoGateResult
{
    /// <summary>The reason code of a denial that gave none: the default value of this type.</summary>
    public const string UnspecifiedReason = "spo.unspecified";

    private readonly string? reason;

    private SpoGateResult(bool allowed, string? reason, SpoDenialExplanation? explanation = null)
    {
        IsAllowed = allowed;
        this.reason = reason;
        Explanation = explanation;
    }

    /// <summary>The change is allowed.</summary>
    public static SpoGateResult Allow { get; } = new(true, null);

    /// <summary>The change is denied; the whole commit fails and writes nothing.</summary>
    /// <param name="reasonCode">The gate's stable code for the denial; never a value of the object.</param>
    /// <returns>The denial.</returns>
    /// <exception cref="ArgumentException"><paramref name="reasonCode"/> is null, empty or white space.</exception>
    public static SpoGateResult Deny(string reasonCode)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reasonCode);
        return new(false, reasonCode);
    }

    /// <summary>The change is denied with a structured explanation; the whole commit fails and writes nothing (card P1.F14.7).</summary>
    /// <param name="reasonCode">The gate's stable code for the denial; never a value of the object.</param>
    /// <param name="explanation">The structured explanation attached to <see cref="SpoAccessDeniedException.Explanation"/>.</param>
    /// <returns>The denial.</returns>
    /// <exception cref="ArgumentException"><paramref name="reasonCode"/> is null, empty or white space.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="explanation"/> is null.</exception>
    public static SpoGateResult Deny(string reasonCode, SpoDenialExplanation explanation)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reasonCode);
        ArgumentNullException.ThrowIfNull(explanation);
        return new(false, reasonCode, explanation);
    }

    /// <summary>Whether the change is allowed.</summary>
    public bool IsAllowed { get; }

    /// <summary>The reason code of a denial; null when the change is allowed.</summary>
    public string? ReasonCode => IsAllowed ? null : reason ?? UnspecifiedReason;

    /// <summary>Structured explanation of the denial, or null when allowed or when the gate gave none.</summary>
    public SpoDenialExplanation? Explanation { get; }
}
