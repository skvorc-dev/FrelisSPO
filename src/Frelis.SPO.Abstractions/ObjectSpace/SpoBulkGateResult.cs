namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>The answer of <see cref="ISpoBulkWriteGate.CheckBulk"/>: allow, allow only the rows an extra filter keeps, or deny with a reason code (D-137; experimental, D-64).</summary>
public readonly record struct SpoBulkGateResult
{
    private readonly string? reason;

    private SpoBulkGateResult(bool allowed, string? reason, Query.SpoFilter? extra)
    {
        IsAllowed = allowed;
        this.reason = reason;
        ExtraFilter = extra;
    }

    /// <summary>The call may run on every row the statement selects.</summary>
    public static SpoBulkGateResult Allow { get; } = new(true, null, null);

    /// <summary>The call may run, but only on the rows <paramref name="filter"/> keeps: it is added to the statement's <c>WHERE</c>.</summary>
    /// <param name="filter">A filter over the changed class; its fields pass the field-access read check like any filter.</param>
    /// <returns>The answer.</returns>
    public static SpoBulkGateResult AllowWith(Query.SpoFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        return new(true, null, filter);
    }

    /// <summary>The call is refused with <see cref="Exceptions.SpoAccessDeniedException"/>.</summary>
    /// <param name="reasonCode">A short stable code for the application.</param>
    /// <returns>The answer.</returns>
    public static SpoBulkGateResult Deny(string reasonCode)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reasonCode);
        return new(false, reasonCode, null);
    }

    /// <summary>Whether the call may run.</summary>
    public bool IsAllowed { get; }

    /// <summary>The reason code of a denial; null when allowed.</summary>
    public string? ReasonCode => IsAllowed ? null : reason ?? SpoGateResult.UnspecifiedReason;

    /// <summary>The filter that narrows the rows, or null.</summary>
    public Query.SpoFilter? ExtraFilter { get; }
}
