namespace Frelis.SPO.Core.Remote;

/// <summary>The error envelope of every route: a stable <c>SPO</c> code and safe fields only (D-164).</summary>
/// <remarks>
/// Never SQL, values, table, column or index names, stack traces or connection details. <see cref="Key"/> only where the caller may read the
/// row. The client rethrows the exception type a local ObjectSpace throws for <see cref="Code"/> (card P1.F26.10).
/// </remarks>
internal sealed record SpoWireError
{
    public required string Code { get; init; }

    public Guid? Entity { get; init; }

    public int? Field { get; init; }

    public IReadOnlyList<int>? Fields { get; init; }

    public SpoWireValue? Key { get; init; }

    public string? Association { get; init; }

    /// <summary>The name of the server limit a request exceeded, for example <c>MaxPageSize</c>.</summary>
    public string? Limit { get; init; }

    /// <summary>The index of the change-set entry the error belongs to.</summary>
    public int? Index { get; init; }

    /// <summary>
    /// The data-subject class of a restricted or erased person's row (<c>SPO1482</c>, <c>SPO1481</c>), sent only when the caller's allowlist exposes
    /// it; never the subject's key.
    /// </summary>
    public Guid? SubjectEntity { get; init; }

    /// <summary>The write a denial (<c>SPO1168</c>) or a restriction (<c>SPO1482</c>) refused, as the value of <c>SpoWriteOperation</c> (card P1.F26.24b).</summary>
    public int? Operation { get; init; }

    /// <summary>
    /// The reason code of a denial (<c>SPO1168</c>): a built-in <c>spo.</c> code or the write gate's own stable code, never a value (card P1.F26.24b).
    /// Of a rejected commit (<c>SPO1081</c>), the first rejection's code when it is one the server sends.
    /// Of an unsupported protocol version (<c>SPO1208</c>), the requested and supported numeric version labels.
    /// </summary>
    public string? Reason { get; init; }

    /// <summary>The exposed classes whose rows block a delete (<c>SPO1110</c>, card P1.F26.24b), with the keys the caller may read; never a count of hidden rows.</summary>
    public IReadOnlyList<SpoWireReferrer>? Referrers { get; init; }

    public Guid? RequestId { get; init; }
}

/// <summary>A class whose rows block a delete (<c>SPO1110</c>): its entity id and the keys of up to five referring rows, empty unless it is exposed for read.</summary>
internal sealed record SpoWireReferrer
{
    public required Guid Entity { get; init; }

    public required IReadOnlyList<SpoWireValue> Keys { get; init; }
}
